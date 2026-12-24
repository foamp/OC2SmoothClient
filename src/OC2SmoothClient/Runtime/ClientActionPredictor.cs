using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using OC2SmoothClient.Core;
using OC2SmoothClient.Net;
using Team17.Online.Multiplayer.Messaging;
using UnityEngine;

namespace OC2SmoothClient.Runtime
{
    internal enum VisualPredictionPhase : byte
    {
        Active = 0,
        WaitingParentHandoff = 1,
        WaitingContainerHandoff = 2
    }

    internal sealed class VisualProxyState
    {
        public PredictionTicket Ticket;
        public VisualPredictionPhase Phase;
        public double HandoffDeadline;
        public GameObject ChefGo;
        public GameObject ItemGo;
        public PhysicalAttachment PhysicalAttachment;
        public MeshLerper MeshLerper;
        public bool WasMeshLerpActive;
        public Transform TargetAttachPoint;
        public Vector3 SimPosition;
        public Quaternion SimRotation;
        public Vector3 SimVelocity;
        public float LinearDrag;
        public bool SimLanded;
    }

    /// <summary>
    /// v4.0 Zero-Hitch MeshLerper Visual Prediction Engine (PickUp / Place / Drop / Throw + Bidirectional Combo Buffer):
    /// - NEVER mutates item.transform.parent, m_carriedObjects, or ClientAttachStation.m_item!
    /// - Drives the item's built-in purely visual child (PhysicalAttachment.m_meshLerper) in LateUpdate.
    /// - On host confirmation, hands off SimPosition directly into MeshLerper.SetPosition + SetTargets(CurrentPosition -> ServerPosition, 0.09s)
    ///   so thrown/dropped items glide seamlessly along one continuous arc with ZERO backward snap or hitch!
    /// - Immediately clears m_aimingThrow and m_movementInputSuppressed on Throw so the chef can move/dash at 0ms.
    /// - Drives 0ms local hand animation (PlayerAnimationDecisions.IsHoldingSomething) and 0ms deduped audio.
    /// </summary>
    internal static class ClientActionPredictor
    {
        private static readonly MethodInfo DoThrowMethod =
            AccessTools.Method(typeof(ClientPlayerControlsImpl_Default), "DoThrow");

        private static readonly MethodInfo ClientMessengerChefEventMethod =
            AccessTools.Method(
                AccessTools.TypeByName("ClientMessenger"),
                "ChefEventMessage",
                new[] { typeof(ChefEventMessage.ChefEventType), typeof(GameObject), typeof(GameObject) });

        private static readonly FieldInfo ClientControlsCarrierField =
            AccessTools.Field(typeof(ClientPlayerControlsImpl_Default), "m_iCarrier");

        private static readonly FieldInfo ClientControlsThrowerField =
            AccessTools.Field(typeof(ClientPlayerControlsImpl_Default), "m_iThrower");

        private static readonly FieldInfo ClientControlsCompField =
            AccessTools.Field(typeof(ClientPlayerControlsImpl_Default), "m_controls");

        private static readonly FieldInfo ClientControlsAimingThrowField =
            AccessTools.Field(typeof(ClientPlayerControlsImpl_Default), "m_aimingThrow");

        private static readonly FieldInfo PhysSyncServerLocalPosField =
            AccessTools.Field(typeof(ClientPhysicsObjectSynchroniser), "m_ServerLocalPosition");

        private static readonly FieldInfo PhysSyncServerLocalRotField =
            AccessTools.Field(typeof(ClientPhysicsObjectSynchroniser), "m_ServerLocalRotation");

        private static readonly FieldInfo PhysSyncServerVelField =
            AccessTools.Field(typeof(ClientPhysicsObjectSynchroniser), "m_ServerVelocity");

        private static readonly FieldInfo PhysSyncLastMsgTimeField =
            AccessTools.Field(typeof(ClientPhysicsObjectSynchroniser), "m_TimeLastMessageReceived");

        private struct IgnoredCollisionPair
        {
            public Collider A;
            public Collider B;
            public double RestoreAt;
        }

        private static readonly ActionPredictionLedger Ledger = new ActionPredictionLedger();
        private static readonly Dictionary<int, VisualProxyState> States = new Dictionary<int, VisualProxyState>();
        private static readonly Dictionary<uint, VisualProxyState> HandoffByItemId = new Dictionary<uint, VisualProxyState>();
        private static readonly List<IgnoredCollisionPair> IgnoredCollisions = new List<IgnoredCollisionPair>(16);

        private static int _collisionMask = -1;
        private static int _groundMask = -1;
        private static bool _invokingLocalDoThrow;

        internal static bool IsActive
        {
            get
            {
                return SmoothSessionManager.IsClientSmoothActive
                    && (Plugin.ConfigLocalActionPrediction == null || Plugin.ConfigLocalActionPrediction.Value);
            }
        }

        internal static bool IsComboBufferEnabled
        {
            get
            {
                return IsActive && Plugin.ConfigComboInputBuffer != null && Plugin.ConfigComboInputBuffer.Value;
            }
        }

        internal static int ActivePredictionCount
        {
            get { return Ledger.ActiveCount; }
        }

        internal static bool HasTrackedItem(GameObject itemGo)
        {
            if (itemGo == null) return false;
            uint itemId = EntitySerialisationRegistry.GetId(itemGo);
            return itemId != 0 && (Ledger.HasPendingForItem(itemId) || HandoffByItemId.ContainsKey(itemId));
        }

        internal static void IgnoreChefItemCollisionBriefly(GameObject chefGo, GameObject itemGo, double durationSeconds)
        {
            if (chefGo == null || itemGo == null) return;
            Collider[] chefCols = chefGo.GetComponents<Collider>();
            Collider[] itemCols = itemGo.GetComponentsInChildren<Collider>(true);
            if (chefCols == null || chefCols.Length == 0 || itemCols == null || itemCols.Length == 0)
            {
                return;
            }

            double restoreAt = Time.realtimeSinceStartup + durationSeconds;
            for (int i = 0; i < chefCols.Length; i++)
            {
                Collider cc = chefCols[i];
                if (cc == null || cc.isTrigger) continue;
                for (int j = 0; j < itemCols.Length; j++)
                {
                    Collider ic = itemCols[j];
                    if (ic == null || ic.isTrigger) continue;
                    Physics.IgnoreCollision(cc, ic, true);
                    IgnoredCollisions.Add(new IgnoredCollisionPair { A = cc, B = ic, RestoreAt = restoreAt });
                }
            }
        }

        private static void DrainExpiredIgnoredCollisions(double now)
        {
            for (int i = IgnoredCollisions.Count - 1; i >= 0; i--)
            {
                IgnoredCollisionPair pair = IgnoredCollisions[i];
                if (now >= pair.RestoreAt || pair.A == null || pair.B == null)
                {
                    if (pair.A != null && pair.B != null)
                    {
                        Physics.IgnoreCollision(pair.A, pair.B, false);
                    }
                    IgnoredCollisions.RemoveAt(i);
                }
            }
        }

        internal static PredictedHandState GetPredictedHandState(GameObject chefGo)
        {
            if (!IsActive || chefGo == null || Ledger.ActiveCount == 0)
            {
                return PredictedHandState.NoOverride;
            }
            uint chefId = EntitySerialisationRegistry.GetId(chefGo);
            return chefId != 0 ? Ledger.GetPredictedHandState(chefId) : PredictedHandState.NoOverride;
        }

        internal static void BeginPredictionForChefEvent(ChefEventMessage chefEvt)
        {
            if (!IsActive || chefEvt == null || chefEvt.ChefEntityID == 0)
            {
                return;
            }

            EntitySerialisationEntry chefEntry = EntitySerialisationRegistry.GetEntry(chefEvt.ChefEntityID);
            if (chefEntry == null || chefEntry.m_GameObject == null)
            {
                return;
            }

            GameObject chefGo = chefEntry.m_GameObject;
            ClientChefSynchroniser chefSync = chefGo.GetComponent<ClientChefSynchroniser>();
            if (chefSync == null || !SmoothSessionManager.IsLocallyControlled(chefSync))
            {
                return;
            }

            ClientChefRuntime rt = SmoothSessionManager.TryGetClientChefByObject(chefGo);
            if (rt != null && (!rt.InitialSpawnAligned || rt.StateMachine.IsHostAuthoritative(Time.realtimeSinceStartup)))
            {
                return;
            }

            switch (chefEvt.EventType)
            {
                case ChefEventMessage.ChefEventType.PickUp:
                    BeginPredictedPickup(chefEvt.ChefEntityID, chefGo, chefEvt.EntityID);
                    break;

                case ChefEventMessage.ChefEventType.Place:
                    BeginPredictedPlace(chefEvt.ChefEntityID, chefGo, chefEvt.EntityID);
                    break;

                case ChefEventMessage.ChefEventType.Take:
                    BeginPredictedDrop(chefEvt.ChefEntityID, chefGo);
                    break;

                case ChefEventMessage.ChefEventType.Throw:
                    BeginPredictedThrow(chefEvt.ChefEntityID, chefGo, chefEvt.EntityID);
                    break;
            }
        }

        private static void BeginPredictedPickup(uint chefEntityId, GameObject chefGo, uint targetEntityId)
        {
            if (targetEntityId == 0) return;

            EntitySerialisationEntry targetEntry = EntitySerialisationRegistry.GetEntry(targetEntityId);
            if (targetEntry == null || targetEntry.m_GameObject == null) return;

            GameObject targetGo = targetEntry.m_GameObject;

            // Do not fabricate unspawned objects from infinite ingredient crates or plate stacks
            if (targetGo.GetComponent<ClientPickupItemSpawner>() != null ||
                targetGo.GetComponent<ClientPlateStackBase>() != null)
            {
                return;
            }

            GameObject itemGo = null;
            uint stationEntityId = 0;

            ClientAttachStation station = targetGo.GetComponent<ClientAttachStation>();
            if (station != null)
            {
                if (!station.HasItem()) return;
                itemGo = station.InspectItem();
                stationEntityId = targetEntityId;
            }
            else if (targetGo.GetComponent<PhysicalAttachment>() != null)
            {
                itemGo = targetGo;
            }

            if (itemGo == null) return;

            PlayerAttachmentCarrier carrierComp = chefGo.GetComponent<PlayerAttachmentCarrier>();
            if (carrierComp == null) return;

            Transform attachPoint = carrierComp.GetAttachPoint(itemGo);
            if (attachPoint == null) return;

            uint itemEntityId = EntitySerialisationRegistry.GetId(itemGo);
            if (itemEntityId == 0) return;

            VisualProxyState state = CreateAndRegisterState(chefEntityId, chefGo, itemEntityId, itemGo, stationEntityId, PredictedActionKind.PickUp);
            if (state == null) return;

            state.TargetAttachPoint = attachPoint;
            state.SimPosition = attachPoint.position;
            state.SimRotation = attachPoint.rotation;

            if (state.MeshLerper != null)
            {
                state.MeshLerper.SetLerpActive(false);
                state.MeshLerper.transform.position = state.SimPosition;
                state.MeshLerper.transform.rotation = state.SimRotation;
            }

            // Prevent chef from snagging on the floor item's still-present collider during 1-RTT flight!
            IgnoreChefItemCollisionBriefly(chefGo, itemGo, 0.22);

            // 0ms pickup audio feedback (host OnCarriedItemChanged audio is deduped)
            GameUtils.TriggerAudio(GameOneShotAudioTag.Pickup, chefGo.layer);
            SmoothTelemetry.RecordClientPredictionStarted();
        }

        private static void BeginPredictedPlace(uint chefEntityId, GameObject chefGo, uint targetEntityId)
        {
            if (targetEntityId == 0) return;

            ClientPlayerAttachmentCarrier carrier = chefGo.GetComponent<ClientPlayerAttachmentCarrier>();
            if (carrier == null) return;
            GameObject carriedItem = carrier.InspectCarriedItem();
            if (carriedItem == null) return;

            EntitySerialisationEntry targetEntry = EntitySerialisationRegistry.GetEntry(targetEntityId);
            if (targetEntry == null || targetEntry.m_GameObject == null) return;

            // Only visually predict clean placement onto an empty ClientAttachStation (never break multi-ingredient pot/plate mixing)
            ClientAttachStation station = targetEntry.m_GameObject.GetComponent<ClientAttachStation>();
            if (station == null || station.HasItem())
            {
                return;
            }

            Transform stationAttach = station.GetAttachPoint(carriedItem);
            if (stationAttach == null) return;

            uint itemEntityId = EntitySerialisationRegistry.GetId(carriedItem);
            if (itemEntityId == 0) return;

            VisualProxyState state = CreateAndRegisterState(chefEntityId, chefGo, itemEntityId, carriedItem, targetEntityId, PredictedActionKind.PlaceOnStation);
            if (state == null) return;

            state.TargetAttachPoint = stationAttach;
            state.SimPosition = stationAttach.position;
            state.SimRotation = stationAttach.rotation;

            if (state.MeshLerper != null)
            {
                state.MeshLerper.SetLerpActive(false);
                state.MeshLerper.transform.position = state.SimPosition;
                state.MeshLerper.transform.rotation = state.SimRotation;
            }

            ClearAimAndMovementLock(chefGo);
            IgnoreChefItemCollisionBriefly(chefGo, carriedItem, 0.18);
            GameUtils.TriggerAudio(GameOneShotAudioTag.PutDown, chefGo.layer);
            SmoothTelemetry.RecordClientPredictionStarted();
        }

        private static void BeginPredictedDrop(uint chefEntityId, GameObject chefGo)
        {
            ClientPlayerAttachmentCarrier carrier = chefGo.GetComponent<ClientPlayerAttachmentCarrier>();
            if (carrier == null) return;
            GameObject carriedItem = carrier.InspectCarriedItem();
            if (carriedItem == null) return;

            uint itemEntityId = EntitySerialisationRegistry.GetId(carriedItem);
            if (itemEntityId == 0) return;

            VisualProxyState state = CreateAndRegisterState(chefEntityId, chefGo, itemEntityId, carriedItem, 0, PredictedActionKind.DropOnFloor);
            if (state == null) return;

            Vector3 startPos = state.MeshLerper != null ? state.MeshLerper.transform.position : carriedItem.transform.position;
            Quaternion startRot = state.MeshLerper != null ? state.MeshLerper.transform.rotation : carriedItem.transform.rotation;

            state.SimPosition = startPos;
            state.SimRotation = startRot;
            state.SimVelocity = Vector3.zero;
            state.SimLanded = false;

            if (state.MeshLerper != null)
            {
                state.MeshLerper.SetLerpActive(false);
            }

            ClearAimAndMovementLock(chefGo);
            IgnoreChefItemCollisionBriefly(chefGo, carriedItem, 0.18);
            GameUtils.TriggerAudio(GameOneShotAudioTag.PutDown, chefGo.layer);
            SmoothTelemetry.RecordClientPredictionStarted();
        }

        private static void BeginPredictedThrow(uint chefEntityId, GameObject chefGo, uint targetItemEntityId)
        {
            ClientPlayerAttachmentCarrier carrier = chefGo.GetComponent<ClientPlayerAttachmentCarrier>();
            GameObject carriedItem = carrier != null ? carrier.InspectCarriedItem() : null;
            if (carriedItem == null && targetItemEntityId != 0)
            {
                EntitySerialisationEntry entry = EntitySerialisationRegistry.GetEntry(targetItemEntityId);
                if (entry != null) carriedItem = entry.m_GameObject;
            }
            if (carriedItem == null) return;

            // Match Host validation (client-safe: never call server-only PlayerControlsHelper.IsHeldItemInsideStaticCollision
            // which calls RequestInterface<IAttachment>() and NREs on clients!).
            if (IsItemInsideStaticCollisionClient(carriedItem))
            {
                return;
            }

            uint itemEntityId = EntitySerialisationRegistry.GetId(carriedItem);
            if (itemEntityId == 0) return;

            AttachmentThrower thrower = chefGo.GetComponent<AttachmentThrower>();
            float throwForce = thrower != null ? thrower.m_throwForce : 10f;
            float inclination = thrower != null ? thrower.m_throwInclination : 15f;

            Vector3 fwd = chefGo.transform.forward;
            Vec3 launchVel = ThrowBallistics.ComputeLaunchVelocity(fwd.x, fwd.z, throwForce, inclination);

            VisualProxyState state = CreateAndRegisterState(chefEntityId, chefGo, itemEntityId, carriedItem, 0, PredictedActionKind.Throw);
            if (state == null) return;

            Vector3 startPos = state.MeshLerper != null ? state.MeshLerper.transform.position : carriedItem.transform.position;
            Quaternion startRot = state.MeshLerper != null ? state.MeshLerper.transform.rotation : carriedItem.transform.rotation;

            state.SimPosition = startPos;
            state.SimRotation = startRot;
            state.SimVelocity = new Vector3(launchVel.X, launchVel.Y, launchVel.Z);
            state.SimLanded = false;

            if (state.MeshLerper != null)
            {
                state.MeshLerper.SetLerpActive(false);
            }

            // CRITICAL: Release throw aiming immediately at 0ms (without breaking vanilla movement suppression),
            // AND ignore chef<->item collision briefly so detaching ObjectContainer never shoves the chef backwards!
            ClearAimAndMovementLock(chefGo);
            IgnoreChefItemCollisionBriefly(chefGo, carriedItem, 0.25);

            // Play throw animation & SFX at 0ms (host's delayed InputEventMessage.EndThrow will be deduped)
            ClientPlayerControlsImpl_Default controlsImpl = chefGo.GetComponent<ClientPlayerControlsImpl_Default>();
            if (controlsImpl != null && DoThrowMethod != null)
            {
                _invokingLocalDoThrow = true;
                try
                {
                    DoThrowMethod.Invoke(controlsImpl, new object[] { carriedItem });
                }
                catch
                {
                    // Non-fatal cosmetic error
                }
                finally
                {
                    _invokingLocalDoThrow = false;
                }
            }

            SmoothTelemetry.RecordClientPredictionStarted();
        }

        /// <summary>
        /// Runs in LateUpdate (strictly AFTER MeshLerper.Update) to advance visual proxies and complete seamless handoffs.
        /// </summary>
        internal static void LateTick(float dt)
        {
            double now = Time.realtimeSinceStartup;
            if (IgnoredCollisions.Count > 0)
            {
                DrainExpiredIgnoredCollisions(now);
            }

            if (States.Count == 0 && HandoffByItemId.Count == 0)
            {
                return;
            }

            // 1. Expire unconfirmed active tickets atomically
            List<PredictionTicket> expired = Ledger.CollectExpired(now);
            if (expired != null)
            {
                for (int i = 0; i < expired.Count; i++)
                {
                    RollbackStateById(expired[i].TicketId, "Timeout");
                }
            }

            EnsureLayerMasks();

            // 2. Step active predictions & drive MeshLerper visual proxies
            if (States.Count > 0)
            {
                List<int> deadIds = null;
                foreach (KeyValuePair<int, VisualProxyState> kv in States)
                {
                    VisualProxyState s = kv.Value;
                    if (s.ItemGo == null)
                    {
                        if (deadIds == null) deadIds = new List<int>();
                        deadIds.Add(kv.Key);
                        continue;
                    }
                    StepVisualProxy(s, dt);
                }

                if (deadIds != null)
                {
                    for (int i = 0; i < deadIds.Count; i++)
                    {
                        States.Remove(deadIds[i]);
                    }
                }
            }

            // 3. Step confirmed items currently waiting 1-2 frames for WorldObjectMessage reparent / container activation
            if (HandoffByItemId.Count > 0)
            {
                List<uint> finishedHandoffs = null;
                foreach (KeyValuePair<uint, VisualProxyState> kv in HandoffByItemId)
                {
                    VisualProxyState s = kv.Value;
                    if (s.ItemGo == null || now >= s.HandoffDeadline)
                    {
                        CompleteHandoffImmediate(s);
                        if (finishedHandoffs == null) finishedHandoffs = new List<uint>();
                        finishedHandoffs.Add(kv.Key);
                        continue;
                    }

                    if (s.Phase == VisualPredictionPhase.WaitingParentHandoff)
                    {
                        if (s.TargetAttachPoint != null && s.ItemGo.transform.parent == s.TargetAttachPoint)
                        {
                            CompleteHandoffImmediate(s);
                            if (finishedHandoffs == null) finishedHandoffs = new List<uint>();
                            finishedHandoffs.Add(kv.Key);
                            continue;
                        }
                        StepVisualProxy(s, dt);
                    }
                    else if (s.Phase == VisualPredictionPhase.WaitingContainerHandoff)
                    {
                        // Check if already attached to ObjectContainer
                        if (s.PhysicalAttachment != null && s.PhysicalAttachment.m_container != null &&
                            s.ItemGo.transform.parent == s.PhysicalAttachment.m_container.transform)
                        {
                            CompleteContainerBlendHandoff(s);
                            if (finishedHandoffs == null) finishedHandoffs = new List<uint>();
                            finishedHandoffs.Add(kv.Key);
                            continue;
                        }
                        StepVisualProxy(s, dt);
                    }
                }

                if (finishedHandoffs != null)
                {
                    for (int i = 0; i < finishedHandoffs.Count; i++)
                    {
                        HandoffByItemId.Remove(finishedHandoffs[i]);
                    }
                }
            }
        }

        private static void StepVisualProxy(VisualProxyState s, float dt)
        {
            if (s.Ticket.Kind == PredictedActionKind.PickUp || s.Ticket.Kind == PredictedActionKind.PlaceOnStation)
            {
                if (s.TargetAttachPoint != null)
                {
                    s.SimPosition = s.TargetAttachPoint.position;
                    s.SimRotation = s.TargetAttachPoint.rotation;
                }
            }
            else if (s.Ticket.Kind == PredictedActionKind.Throw)
            {
                StepPredictedThrow(s, dt);
            }
            else if (s.Ticket.Kind == PredictedActionKind.DropOnFloor)
            {
                StepPredictedDrop(s, dt);
            }

            if (s.MeshLerper != null)
            {
                s.MeshLerper.transform.position = s.SimPosition;
                s.MeshLerper.transform.rotation = s.SimRotation;
            }
        }

        private static void StepPredictedThrow(VisualProxyState s, float dt)
        {
            if (s.SimLanded) return;

            Vec3 curPos = new Vec3(s.SimPosition.x, s.SimPosition.y, s.SimPosition.z);
            Vec3 curVel = new Vec3(s.SimVelocity.x, s.SimVelocity.y, s.SimVelocity.z);
            ThrowBallistics.StepWithDrag(curPos, curVel, Physics.gravity.y, s.LinearDrag, dt, out Vec3 nextPosV, out Vec3 nextVelV);

            Vector3 nextPos = new Vector3(nextPosV.X, nextPosV.Y, nextPosV.Z);
            Vector3 nextVel = new Vector3(nextVelV.X, nextVelV.Y, nextVelV.Z);
            Vector3 step = nextPos - s.SimPosition;
            float dist = step.magnitude;

            if (dist > 0.001f)
            {
                RaycastHit hit;
                if (Physics.SphereCast(s.SimPosition, 0.16f, step / dist, out hit, dist, _collisionMask, QueryTriggerInteraction.Ignore))
                {
                    nextPos = hit.point + hit.normal * 0.16f;
                    if (hit.normal.y > 0.65f)
                    {
                        nextVel = new Vector3(nextVel.x * 0.35f, 0f, nextVel.z * 0.35f);
                        if (nextVel.sqrMagnitude < 0.09f)
                        {
                            s.SimLanded = true;
                        }
                    }
                    else
                    {
                        nextVel = Vector3.Reflect(nextVel, hit.normal) * 0.35f;
                    }
                }
            }

            s.SimPosition = nextPos;
            s.SimVelocity = nextVel;
        }

        private static void StepPredictedDrop(VisualProxyState s, float dt)
        {
            if (s.SimLanded) return;

            Vec3 curPos = new Vec3(s.SimPosition.x, s.SimPosition.y, s.SimPosition.z);
            Vec3 curVel = new Vec3(s.SimVelocity.x, s.SimVelocity.y, s.SimVelocity.z);
            ThrowBallistics.StepWithDrag(curPos, curVel, Physics.gravity.y, s.LinearDrag, dt, out Vec3 nextPosV, out Vec3 nextVelV);

            Vector3 nextPos = new Vector3(nextPosV.X, nextPosV.Y, nextPosV.Z);
            Vector3 nextVel = new Vector3(nextVelV.X, nextVelV.Y, nextVelV.Z);
            float dropDist = s.SimPosition.y - nextPos.y;
            if (dropDist > 0.0005f)
            {
                RaycastHit hit;
                if (Physics.SphereCast(s.SimPosition + Vector3.up * 0.08f, 0.16f, Vector3.down, out hit, dropDist + 0.16f, _groundMask, QueryTriggerInteraction.Ignore))
                {
                    nextPos.y = hit.point.y + 0.12f;
                    nextVel = Vector3.zero;
                    s.SimLanded = true;
                }
            }

            s.SimPosition = nextPos;
            s.SimVelocity = nextVel;
        }

        /// <summary>
        /// Called right after ClientWorldObjectSynchroniser.DoReparenting completes on Client.
        /// Seamlessly transfers any active/handoff visual prediction into OC2's native MeshLerper
        /// with ZERO snap-back!
        /// </summary>
        internal static void OnClientWorldObjectReparented(ClientWorldObjectSynchroniser sync, IParentable newParent)
        {
            if (sync == null || sync.gameObject == null) return;
            uint itemId = EntitySerialisationRegistry.GetId(sync.gameObject);
            if (itemId == 0) return;

            VisualProxyState state = null;
            if (HandoffByItemId.TryGetValue(itemId, out VisualProxyState hs))
            {
                state = hs;
                HandoffByItemId.Remove(itemId);
            }
            else if (Ledger.TryGetPendingForItem(itemId, out PredictionTicket activeTicket))
            {
                // WorldObjectMessage arrived slightly before ChefCarryMessage!
                bool matchesContainer = (newParent is ObjectContainer) &&
                    (activeTicket.Kind == PredictedActionKind.Throw || activeTicket.Kind == PredictedActionKind.DropOnFloor);
                bool matchesAttach = !(newParent is ObjectContainer) && newParent != null &&
                    (activeTicket.Kind == PredictedActionKind.PickUp || activeTicket.Kind == PredictedActionKind.PlaceOnStation);

                if (matchesContainer || matchesAttach)
                {
                    PredictionTicket confirmed = Ledger.ConfirmByItem(itemId);
                    if (confirmed != null && States.TryGetValue(confirmed.TicketId, out VisualProxyState activeState))
                    {
                        States.Remove(confirmed.TicketId);
                        SmoothTelemetry.RecordClientPredictionConfirmed();
                        state = activeState;
                    }
                }
            }

            if (state == null) return;

            if (newParent is ObjectContainer)
            {
                CompleteContainerBlendHandoff(state);
            }
            else
            {
                CompleteHandoffImmediate(state);
            }
        }

        internal static void OnHostCarryConfirmed(GameObject chefGo, GameObject nowCarriedItem)
        {
            if (chefGo == null) return;
            uint chefEntityId = EntitySerialisationRegistry.GetId(chefGo);
            if (chefEntityId == 0) return;

            if (Ledger.TryGetPendingForChef(chefEntityId, out PredictionTicket ticket))
            {
                bool matches = (ticket.Kind == PredictedActionKind.PickUp)
                    ? (nowCarriedItem != null)
                    : (nowCarriedItem == null);

                if (matches)
                {
                    ConfirmTicketIntoHandoff(Ledger.ConfirmByChef(chefEntityId));
                }
                else
                {
                    PredictionTicket rolled = Ledger.RollbackByChef(chefEntityId);
                    if (rolled != null) RollbackStateById(rolled.TicketId, "HostCarryMismatch");
                }
            }

            // Drain any buffered bidirectional combo intent ONLY when opt-in ComboInputBuffer is enabled
            if (IsComboBufferEnabled && Ledger.ConsumeBufferedCombo(chefEntityId, Time.realtimeSinceStartup, out BufferedComboIntent combo))
            {
                TryExecuteBufferedCombo(chefGo, nowCarriedItem, combo);
            }
        }

        internal static void OnHostStationEvent(ClientAttachStation station)
        {
            if (station == null) return;
            GameObject item = station.InspectItem();
            if (item == null) return;
            uint itemId = EntitySerialisationRegistry.GetId(item);
            PredictionTicket confirmed = Ledger.ConfirmByItem(itemId);
            if (confirmed != null)
            {
                ConfirmTicketIntoHandoff(confirmed);
            }
        }

        internal static void OnHostThrowableStartFlight(ClientThrowableItem throwable)
        {
            if (throwable == null) return;
            uint itemId = EntitySerialisationRegistry.GetId(throwable.gameObject);
            PredictionTicket confirmed = Ledger.ConfirmByItem(itemId);
            if (confirmed != null)
            {
                ConfirmTicketIntoHandoff(confirmed);
            }
        }

        internal static bool ShouldSuppressHostDoThrow(GameObject chefGo)
        {
            if (_invokingLocalDoThrow || chefGo == null) return false;
            uint chefId = EntitySerialisationRegistry.GetId(chefGo);
            return chefId != 0 && Ledger.ConsumeDoThrowSuppression(chefId, Time.realtimeSinceStartup);
        }

        internal static bool ShouldSuppressCarryAudio(GameObject chefGo, GameObject beforeItem, GameObject afterItem)
        {
            if (chefGo == null) return false;
            uint chefId = EntitySerialisationRegistry.GetId(chefGo);
            if (chefId == 0) return false;

            if (beforeItem == null && afterItem != null)
            {
                return Ledger.ConsumePickupAudioSuppression(chefId, Time.realtimeSinceStartup);
            }
            if (beforeItem != null && afterItem == null)
            {
                return Ledger.ConsumePutDownAudioSuppression(chefId, Time.realtimeSinceStartup);
            }
            return false;
        }

        internal static void TryBufferThrowIfPickupPending(ClientPlayerControlsImpl_Default controlsImpl, bool justReleased, bool isSuppressed)
        {
            if (!IsComboBufferEnabled || !justReleased || isSuppressed || controlsImpl == null)
            {
                return;
            }

            ICarrier carrier = ClientControlsCarrierField != null
                ? ClientControlsCarrierField.GetValue(controlsImpl) as ICarrier
                : null;
            if (carrier != null && carrier.InspectCarriedItem() != null)
            {
                return;
            }

            uint chefId = EntitySerialisationRegistry.GetId(controlsImpl.gameObject);
            if (chefId != 0 && Ledger.TryGetPendingForChef(chefId, out PredictionTicket ticket) && ticket.Kind == PredictedActionKind.PickUp)
            {
                Ledger.BufferComboIntent(chefId, BufferedComboKind.Throw, 0u, Time.realtimeSinceStartup, 0.26);
                SmoothTelemetry.RecordClientBufferedCombo();
            }
        }

        /// <summary>
        /// Buffers Space (Carry) presses ONLY when a prediction ticket is actively in flight for this chef!
        /// CRITICAL: Never call ILogicalButton.JustPressed() before checking Ledger, because OC2's
        /// LogicalButtonBase.JustPressed() is stateful and calls ClaimPressEvent() (eating the keypress!).
        /// Always peek with HasUnclaimedPressEvent() and only ClaimPressEvent() when actually buffering.
        /// </summary>
        internal static bool TryBufferCarryCombo(ClientPlayerControlsImpl_Default controlsImpl)
        {
            if (!IsComboBufferEnabled || Ledger.ActiveCount == 0 || controlsImpl == null || ClientControlsCompField == null)
            {
                return false;
            }

            uint chefId = EntitySerialisationRegistry.GetId(controlsImpl.gameObject);
            if (chefId == 0 || !Ledger.TryGetPendingForChef(chefId, out PredictionTicket ticket))
            {
                return false;
            }

            PlayerControls pc = ClientControlsCompField.GetValue(controlsImpl) as PlayerControls;
            if (pc == null || pc.ControlScheme == null || pc.ControlScheme.m_pickupButton == null)
            {
                return false;
            }

            // Non-consuming peek first!
            if (!pc.ControlScheme.m_pickupButton.HasUnclaimedPressEvent())
            {
                return false;
            }

            // Consume the press ONLY because we are genuinely buffering an opposite-direction combo
            pc.ControlScheme.m_pickupButton.ClaimPressEvent();

            double now = Time.realtimeSinceStartup;
            if (ticket.Kind == PredictedActionKind.PickUp)
            {
                // Player grabbed item and immediately pressed Space again to place/drop it
                Ledger.BufferComboIntent(chefId, BufferedComboKind.PlaceOrDrop, 0u, now, 0.26);
                SmoothTelemetry.RecordClientBufferedCombo();
                return true;
            }

            // Player just threw/placed/dropped item and immediately pressed Space to pick up the NEXT item!
            GameObject nearbyPickup = pc.CurrentInteractionObjects != null
                ? pc.CurrentInteractionObjects.m_TheOriginalHandlePickup
                : null;
            uint targetId = nearbyPickup != null ? EntitySerialisationRegistry.GetId(nearbyPickup) : 0u;
            Ledger.BufferComboIntent(chefId, BufferedComboKind.PickUp, targetId, now, 0.26);
            SmoothTelemetry.RecordClientBufferedCombo();
            return true;
        }

        internal static void ClearAimIfPredictedEmpty(ClientPlayerControlsImpl_Default controlsImpl)
        {
            if (!IsActive || controlsImpl == null || Ledger.ActiveCount == 0)
            {
                return;
            }
            if (GetPredictedHandState(controlsImpl.gameObject) == PredictedHandState.PredictedEmpty)
            {
                // Clear ONLY m_aimingThrow so Update_MovementSuppression naturally transitions to its
                // vanilla release/angle-change check at 0ms — NEVER clear m_movementInputSuppressed directly,
                // otherwise releasing Throw while still holding the aim direction makes the chef lurch forward!
                if (ClientControlsAimingThrowField != null)
                {
                    ClientControlsAimingThrowField.SetValue(controlsImpl, false);
                }
            }
        }

        internal static void RollbackChef(GameObject chefGo, string reason)
        {
            if (chefGo == null) return;
            uint chefId = EntitySerialisationRegistry.GetId(chefGo);
            if (chefId == 0) return;
            PredictionTicket ticket = Ledger.RollbackByChef(chefId);
            if (ticket != null)
            {
                RollbackStateById(ticket.TicketId, reason);
            }
        }

        internal static void RollbackAll(string reason)
        {
            List<int> ids = new List<int>(States.Keys);
            Ledger.ClearAll();
            for (int i = 0; i < ids.Count; i++)
            {
                RollbackStateById(ids[i], reason);
            }
            States.Clear();

            foreach (KeyValuePair<uint, VisualProxyState> kv in HandoffByItemId)
            {
                CompleteHandoffImmediate(kv.Value);
            }
            HandoffByItemId.Clear();

            for (int i = 0; i < IgnoredCollisions.Count; i++)
            {
                IgnoredCollisionPair pair = IgnoredCollisions[i];
                if (pair.A != null && pair.B != null)
                {
                    Physics.IgnoreCollision(pair.A, pair.B, false);
                }
            }
            IgnoredCollisions.Clear();
        }

        private static void TryExecuteBufferedCombo(GameObject chefGo, GameObject nowCarriedItem, BufferedComboIntent combo)
        {
            ClientPlayerControlsImpl_Default controlsImpl = chefGo.GetComponent<ClientPlayerControlsImpl_Default>();
            if (controlsImpl == null) return;

            if (combo.Kind == BufferedComboKind.Throw && nowCarriedItem != null)
            {
                IClientThrowable throwable = nowCarriedItem.RequestInterface<IClientThrowable>();
                IClientThrower thrower = ClientControlsThrowerField != null
                    ? ClientControlsThrowerField.GetValue(controlsImpl) as IClientThrower
                    : null;
                if (throwable == null || thrower == null) return;

                Vector3 fwd = chefGo.transform.forward;
                Vector2 fwdXZ = new Vector2(fwd.x, fwd.z).normalized;
                if (!throwable.CanHandleThrow(thrower, fwdXZ)) return;

                SendChefEvent(ChefEventMessage.ChefEventType.Throw, chefGo, nowCarriedItem);
            }
            else if (combo.Kind == BufferedComboKind.PlaceOrDrop && nowCarriedItem != null)
            {
                PlayerControls pc = chefGo.GetComponent<PlayerControls>();
                if (pc != null)
                {
                    pc.UpdateNearbyObjects();
                    PlayerControlsHelper.PlaceHeldItem_Client(pc);
                }
            }
            else if (combo.Kind == BufferedComboKind.PickUp && nowCarriedItem == null)
            {
                PlayerControls pc = chefGo.GetComponent<PlayerControls>();
                if (pc == null) return;
                pc.UpdateNearbyObjects();

                GameObject targetGo = pc.CurrentInteractionObjects != null
                    ? pc.CurrentInteractionObjects.m_TheOriginalHandlePickup
                    : null;
                IClientHandlePickup pickup = pc.CurrentInteractionObjects != null
                    ? pc.CurrentInteractionObjects.m_iHandlePickup
                    : null;
                ICarrier carrier = ClientControlsCarrierField != null
                    ? ClientControlsCarrierField.GetValue(controlsImpl) as ICarrier
                    : null;

                if (targetGo != null && pickup != null && carrier != null && pickup.CanHandlePickup(carrier))
                {
                    SendChefEvent(ChefEventMessage.ChefEventType.PickUp, chefGo, targetGo);
                }
            }
        }

        private static void SendChefEvent(ChefEventMessage.ChefEventType evtType, GameObject chefGo, GameObject targetGo)
        {
            if (ClientMessengerChefEventMethod != null)
            {
                ClientMessengerChefEventMethod.Invoke(null, new object[] { evtType, chefGo, targetGo });
            }
        }

        private static void ClearAimAndMovementLock(GameObject chefGo)
        {
            ClientPlayerControlsImpl_Default controlsImpl = chefGo.GetComponent<ClientPlayerControlsImpl_Default>();
            if (controlsImpl == null) return;
            // Clear ONLY m_aimingThrow (and hide throw indicator). Keep m_movementInputSuppressed intact
            // so vanilla Update_MovementSuppression prevents forward lurch while still holding aim direction!
            if (ClientControlsAimingThrowField != null)
            {
                ClientControlsAimingThrowField.SetValue(controlsImpl, false);
            }
            PlayerControls pc = chefGo.GetComponent<PlayerControls>();
            if (pc != null && pc.ThrowIndicator != null)
            {
                pc.ThrowIndicator.Show(false);
            }
        }

        private static VisualProxyState CreateAndRegisterState(
            uint chefEntityId,
            GameObject chefGo,
            uint itemEntityId,
            GameObject itemGo,
            uint stationEntityId,
            PredictedActionKind kind)
        {
            // Clean up any stale handoff on this item before starting a new prediction
            if (HandoffByItemId.TryGetValue(itemEntityId, out VisualProxyState oldHandoff))
            {
                HandoffByItemId.Remove(itemEntityId);
                CompleteHandoffImmediate(oldHandoff);
            }

            double now = Time.realtimeSinceStartup;
            double rtt = SmoothTransport.GetClientOneWayLatencySeconds() * 2.0;

            PredictionTicket ticket = Ledger.Begin(
                chefEntityId,
                itemEntityId,
                stationEntityId,
                kind,
                now,
                rtt,
                out PredictionTicket replacedChef,
                out PredictionTicket replacedItem);

            if (replacedChef != null) RollbackStateById(replacedChef.TicketId, "ReplacedByNewChefAction");
            if (replacedItem != null && (replacedChef == null || replacedItem.TicketId != replacedChef.TicketId))
            {
                RollbackStateById(replacedItem.TicketId, "ReplacedByNewItemAction");
            }

            PhysicalAttachment pa = itemGo.GetComponent<PhysicalAttachment>();
            MeshLerper lerper = pa != null ? pa.m_meshLerper : null;
            float drag = (pa != null && pa.m_rigidBodyParams != null) ? pa.m_rigidBodyParams.m_drag : 0f;

            VisualProxyState state = new VisualProxyState
            {
                Ticket = ticket,
                Phase = VisualPredictionPhase.Active,
                ChefGo = chefGo,
                ItemGo = itemGo,
                PhysicalAttachment = pa,
                MeshLerper = lerper,
                WasMeshLerpActive = pa != null && pa.GetFakeMeshActive(),
                LinearDrag = drag
            };

            States[ticket.TicketId] = state;
            return state;
        }

        private static void ConfirmTicketIntoHandoff(PredictionTicket ticket)
        {
            if (ticket == null) return;
            VisualProxyState state;
            if (!States.TryGetValue(ticket.TicketId, out state))
            {
                return;
            }
            States.Remove(ticket.TicketId);
            SmoothTelemetry.RecordClientPredictionConfirmed();

            if (state.ItemGo == null || state.MeshLerper == null)
            {
                return;
            }

            double now = Time.realtimeSinceStartup;
            if (ticket.Kind == PredictedActionKind.Throw || ticket.Kind == PredictedActionKind.DropOnFloor)
            {
                // If already attached to ObjectContainer, blend immediately; otherwise wait up to 0.16s for DoReparenting
                if (state.PhysicalAttachment != null && state.PhysicalAttachment.m_container != null &&
                    state.ItemGo.transform.parent == state.PhysicalAttachment.m_container.transform)
                {
                    CompleteContainerBlendHandoff(state);
                }
                else
                {
                    state.Phase = VisualPredictionPhase.WaitingContainerHandoff;
                    state.HandoffDeadline = now + 0.16;
                    HandoffByItemId[ticket.ItemEntityId] = state;
                }
            }
            else
            {
                // PickUp / PlaceOnStation: if already reparented to target attach, release immediately; otherwise hold up to 0.12s
                if (state.TargetAttachPoint != null && state.ItemGo.transform.parent == state.TargetAttachPoint)
                {
                    CompleteHandoffImmediate(state);
                }
                else
                {
                    state.Phase = VisualPredictionPhase.WaitingParentHandoff;
                    state.HandoffDeadline = now + 0.12;
                    HandoffByItemId[ticket.ItemEntityId] = state;
                }
            }
        }

        private static void CompleteContainerBlendHandoff(VisualProxyState state)
        {
            if (state == null || state.MeshLerper == null)
            {
                return;
            }

            // Pre-align ClientPhysicsObjectSynchroniser's cached server pose/velocity to our live predicted flight
            // so if DoReparenting arrives 1-2 frames before the first PhysicsObjectMessage, MeshLerper NEVER yanks
            // the flying/dropped item backward toward its old pickup spot!
            if (state.PhysicalAttachment != null && state.PhysicalAttachment.m_container != null)
            {
                Rigidbody container = state.PhysicalAttachment.m_container;
                container.transform.position = state.SimPosition;
                container.transform.rotation = state.SimRotation;
                container.position = state.SimPosition;
                container.rotation = state.SimRotation;

                ClientPhysicsObjectSynchroniser physSync = container.GetComponent<ClientPhysicsObjectSynchroniser>();
                if (physSync != null)
                {
                    Transform pTr = container.transform.parent;
                    Vector3 localPos = pTr != null ? pTr.InverseTransformPoint(state.SimPosition) : state.SimPosition;
                    Quaternion localRot = pTr != null ? Quaternion.Inverse(pTr.rotation) * state.SimRotation : state.SimRotation;
                    if (PhysSyncServerLocalPosField != null) PhysSyncServerLocalPosField.SetValue(physSync, localPos);
                    if (PhysSyncServerLocalRotField != null) PhysSyncServerLocalRotField.SetValue(physSync, localRot);
                    if (PhysSyncServerVelField != null) PhysSyncServerVelField.SetValue(physSync, state.SimVelocity);
                    if (PhysSyncLastMsgTimeField != null) PhysSyncLastMsgTimeField.SetValue(physSync, Time.time);
                }
            }

            // CRITICAL: Hand our live predicted world position directly into OC2's native MeshLerper
            // so it glides smoothly (over 90ms) to ClientPhysicsObjectSynchroniser.GetExtrapolatedServerPosition()
            // with ZERO snap-back or hitch!
            if (state.PhysicalAttachment != null)
            {
                state.PhysicalAttachment.UseMeshLerp();
            }
            else
            {
                state.MeshLerper.SetLerpActive(true);
            }

            state.MeshLerper.SetPosition(state.SimPosition);
            state.MeshLerper.transform.position = state.SimPosition;
            state.MeshLerper.SetTargets(MeshLerper.Target.CurrentPosition, MeshLerper.Target.ServerPosition, 0.09f);
        }

        private static void CompleteHandoffImmediate(VisualProxyState state)
        {
            if (state == null || state.MeshLerper == null)
            {
                return;
            }

            state.MeshLerper.transform.localPosition = Vector3.zero;
            state.MeshLerper.transform.localRotation = Quaternion.identity;
            if (state.PhysicalAttachment != null)
            {
                // Respect current authoritative state: if attached to container, MeshLerper should be active
                bool onContainer = state.ItemGo != null && state.PhysicalAttachment.m_container != null &&
                    state.ItemGo.transform.parent == state.PhysicalAttachment.m_container.transform;
                if (onContainer)
                {
                    state.PhysicalAttachment.UseMeshLerp();
                    state.MeshLerper.SetPosition(state.SimPosition);
                    state.MeshLerper.transform.position = state.SimPosition;
                    state.MeshLerper.SetTargets(MeshLerper.Target.CurrentPosition, MeshLerper.Target.ServerPosition, 0.08f);
                }
                else
                {
                    state.PhysicalAttachment.UseStaticPositioning();
                }
            }
        }

        private static void RollbackStateById(int ticketId, string reason)
        {
            VisualProxyState state;
            if (!States.TryGetValue(ticketId, out state))
            {
                return;
            }
            States.Remove(ticketId);
            SmoothTelemetry.RecordClientPredictionRolledBack();
            Plugin.LogDebug(string.Format("Prediction rollback ({0}) kind={1} item={2}",
                reason, state.Ticket.Kind, state.Ticket.ItemEntityId));

            if (state.MeshLerper == null)
            {
                return;
            }

            // 100% atomic clean visual restoration — item.transform.parent was NEVER modified!
            state.MeshLerper.transform.localPosition = Vector3.zero;
            state.MeshLerper.transform.localRotation = Quaternion.identity;
            if (state.PhysicalAttachment != null)
            {
                if (state.WasMeshLerpActive)
                {
                    state.PhysicalAttachment.UseMeshLerp();
                }
                else
                {
                    state.PhysicalAttachment.UseStaticPositioning();
                }
            }
        }

        private static readonly Collider[] StaticOverlapScratch = new Collider[4];

        private static bool IsItemInsideStaticCollisionClient(GameObject itemGo)
        {
            if (itemGo == null) return false;
            Collider col = itemGo.GetComponent<Collider>();
            if (col == null) return false;
            EnsureLayerMasks();
            Bounds b = col.bounds;
            int hits = Physics.OverlapBoxNonAlloc(b.center, b.extents * 0.5f, StaticOverlapScratch, col.transform.rotation, _collisionMask, QueryTriggerInteraction.Ignore);
            return hits > 0;
        }

        private static void EnsureLayerMasks()
        {
            if (_collisionMask < 0)
            {
                _collisionMask = LayerMask.GetMask("Default", "Ground", "SlopedGround", "Walls", "Worktops", "PlateStationBlock", "CookingStationBlock");
            }
            if (_groundMask < 0)
            {
                _groundMask = LayerMask.GetMask("Ground", "SlopedGround", "Default");
            }
        }
    }
}
