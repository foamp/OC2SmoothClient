using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using OC2SmoothClient.Core;
using OC2SmoothClient.Net;
using Team17.Online;
using Team17.Online.Multiplayer;
using Team17.Online.Multiplayer.Connection;
using Team17.Online.Multiplayer.Messaging;
using UnityEngine;

namespace OC2SmoothClient.Runtime
{
    internal sealed class ClientChefRuntime
    {
        public uint EntityId;
        public ClientChefSynchroniser Sync;
        public EpochStateMachine StateMachine = new EpochStateMachine(1);
        public BurstEmitDetector EmitDetector = new BurstEmitDetector();
        public CarryActionGuard CarryGuard = new CarryActionGuard();
        public uint NextSequence = 1;
        public float IdleSinceTime = -1f;
        public float HighDriftSinceTime = -1f;
        public float SpawnWaitStartTime = -1f;
        public bool InitialSpawnAligned;
        public bool HasReceivedHostPos;
        public Vector3 LastHostWorldPos;
        public bool HadPendingSnap;
        public Vec3 PendingSnapPos;
        public bool PendingSnapHasParent;
        public uint PendingSnapParentId;
    }

    internal sealed class HostChefRuntime
    {
        public uint EntityId;
        public ServerChefSynchroniser Sync;
        public ClientPlayerControlsImpl_Default ControlsImpl;
        public ServerPlayerControlsImpl_Default ServerControlsImpl;
        public IOnlineMultiplayerSessionUserId Owner;
        public byte OwnerUniqueId;
        public bool HasOwner;
        public EpochStateMachine StateMachine = new EpochStateMachine(1);
        public MovementValidator Validator;
        public HostSmoothMotor Motor = new HostSmoothMotor();
        public Transform CachedTargetParent;

        public HostChefRuntime(MovementGuardConfig config)
        {
            Validator = new MovementValidator(config);
        }
    }

    /// <summary>
    /// Central coordinator for handshake, per-chef authority state machines, client state emission,
    /// host-side position application, and action pose alignment.
    /// </summary>
    internal static class SmoothSessionManager
    {
        private static readonly FieldInfo ClientSyncLocalField =
            AccessTools.Field(typeof(ClientChefSynchroniser), "m_bLocallyControlled");

        private static readonly FieldInfo ClientSyncRigidbodyField =
            AccessTools.Field(typeof(ClientChefSynchroniser), "m_Rigidbody");

        private static readonly FieldInfo ClientSyncPositionRecorderField =
            AccessTools.Field(typeof(ClientChefSynchroniser), "m_PositionRecorder");

        private static readonly FieldInfo ClientSyncPlayerControlsField =
            AccessTools.Field(typeof(ClientChefSynchroniser), "m_PlayerControls");

        private static readonly FieldInfo ClientSyncServerLocalPosField =
            AccessTools.Field(typeof(ClientChefSynchroniser), "m_ServerLocalPosition");

        private static readonly FieldInfo ClientSyncServerGlobalPosField =
            AccessTools.Field(typeof(ClientChefSynchroniser), "m_ServerGlobalPosition");

        private static readonly FieldInfo ClientSyncServerLastLocalPosField =
            AccessTools.Field(typeof(ClientChefSynchroniser), "m_ServerLastLocalPosition");

        private static readonly FieldInfo ClientSyncServerLastGlobalPosField =
            AccessTools.Field(typeof(ClientChefSynchroniser), "m_ServerLastGlobalPosition");

        private static readonly FieldInfo ClientSyncQueuedGlobalPosField =
            AccessTools.Field(typeof(ClientChefSynchroniser), "m_QueuedServerGlobalPosition");

        private static readonly FieldInfo ClientSyncQueuedLocalPosField =
            AccessTools.Field(typeof(ClientChefSynchroniser), "m_QueuedServerLocalPosition");

        private static readonly FieldInfo ClientSyncDesiredPosField =
            AccessTools.Field(typeof(ClientChefSynchroniser), "m_DesiredPosition");

        private static readonly FieldInfo ClientSyncDesiredLocalPosField =
            AccessTools.Field(typeof(ClientChefSynchroniser), "m_DesiredLocalPosition");

        private static readonly FieldInfo ClientSyncServerParentField =
            AccessTools.Field(typeof(ClientChefSynchroniser), "m_ServerParent");

        private static readonly FieldInfo ClientSyncServerVelocityField =
            AccessTools.Field(typeof(ClientChefSynchroniser), "m_ServerVelocity");

        private static readonly FieldInfo ClientSyncReceivedTimeField =
            AccessTools.Field(typeof(ClientChefSynchroniser), "m_ReceivedTimeStamp");

        private static readonly FieldInfo ClientSyncQueuedTimeField =
            AccessTools.Field(typeof(ClientChefSynchroniser), "m_QueuedReceivedTimeStamp");

        private static readonly FieldInfo ClientSyncDoCorrectionField =
            AccessTools.Field(typeof(ClientChefSynchroniser), "m_bDoCorrection");

        private static readonly FieldInfo ClientSyncLerpRigidBodyField =
            AccessTools.Field(typeof(ClientChefSynchroniser), "m_bLerpRigidBody");

        private static readonly FieldInfo ClientSyncGoField =
            AccessTools.Field(typeof(ClientChefSynchroniser), "m_Go");

        private static readonly FieldInfo ClientSyncDisableReparentField =
            AccessTools.Field(typeof(ClientChefSynchroniser), "m_DisableDynamicReparenting");

        private static readonly FieldInfo ClientWorldObjTransformField =
            AccessTools.Field(typeof(ClientWorldObjectSynchroniser), "m_Transform");

        private static readonly FieldInfo ClientWorldObjPhysicalAttachmentField =
            AccessTools.Field(typeof(ClientWorldObjectSynchroniser), "m_PhysicalAttachment");

        private static readonly FieldInfo ClientWorldObjLerperField =
            AccessTools.Field(typeof(ClientWorldObjectSynchroniser), "m_Lerper");

        private static readonly FieldInfo ClientControlsImpactTimerField =
            AccessTools.Field(typeof(ClientPlayerControlsImpl_Default), "m_impactTimer");

        private static readonly FieldInfo ClientControlsDashTimerField =
            AccessTools.Field(typeof(ClientPlayerControlsImpl_Default), "m_dashTimer");

        private static readonly FieldInfo ClientSyncPausedField =
            AccessTools.Field(typeof(ClientWorldObjectSynchroniser), "m_bPaused");

        private static readonly MethodInfo ClientSyncGetLocalParentMethod =
            AccessTools.Method(typeof(ClientChefSynchroniser), "GetLocalCurrentParent");

        private static readonly FieldInfo ServerSyncOwnerField =
            AccessTools.Field(typeof(ServerChefSynchroniser), "m_Owner");

        private static readonly FieldInfo ServerSyncRigidbodyField =
            AccessTools.Field(typeof(ServerChefSynchroniser), "m_Rigidbody");

        private static readonly FieldInfo ServerSyncPausedField =
            AccessTools.Field(typeof(ServerWorldObjectSynchroniser), "m_bPaused");

        private static readonly FieldInfo ServerControlsCarrierField =
            AccessTools.Field(typeof(ServerPlayerControlsImpl_Default), "m_iCarrier");

        private static readonly FieldInfo ServerControlsCatcherField =
            AccessTools.Field(typeof(ServerPlayerControlsImpl_Default), "m_iCatcher");

        private static readonly FieldInfo ServerControlsObjectField =
            AccessTools.Field(typeof(ServerPlayerControlsImpl_Default), "m_controlObject");

        private static readonly FieldInfo ServerControlsCompField =
            AccessTools.Field(typeof(ServerPlayerControlsImpl_Default), "m_controls");

        private static readonly FieldInfo ServerControlsEntityIdField =
            AccessTools.Field(typeof(ServerPlayerControlsImpl_Default), "m_entityID");

        private static readonly MethodInfo ServerSyncSendEventMethod =
            AccessTools.Method(typeof(ServerSynchroniserBase), "SendServerEvent");

        private const int MaxHandshakeAttempts = 6;
        private const float HandshakeRetryInterval = 1.5f;

        // Client session state
        private static bool _clientHandshakeComplete;
        private static bool _hostSupportsFastTick;
        private static int _handshakeAttempts;
        private static float _nextHandshakeTime;
        private static uint _clientNonce = 1;
        private static readonly Dictionary<uint, ClientChefRuntime> ClientChefs = new Dictionary<uint, ClientChefRuntime>();

        // Host session state (keyed by UniqueId to avoid reference-equality mismatches on OnlineMultiplayerSessionUserId)
        private static readonly HashSet<byte> SmoothClientUniqueIds = new HashSet<byte>();
        private static readonly Dictionary<uint, HostChefRuntime> HostChefs = new Dictionary<uint, HostChefRuntime>();
        private static readonly Dictionary<ServerThrowableItem, FlyingItemHistory> FlyingItems =
            new Dictionary<ServerThrowableItem, FlyingItemHistory>();

        // HUD toast state
        internal static string HudMessage { get; private set; }
        internal static float HudExpireTime { get; private set; }

        internal static bool IsEnabled
        {
            get { return Plugin.ConfigEnabled != null && Plugin.ConfigEnabled.Value; }
        }

        internal static bool IsClientHandshakeComplete
        {
            get { return _clientHandshakeComplete; }
        }

        internal static bool IsClientSmoothActive
        {
            get { return IsEnabled && _clientHandshakeComplete && SmoothTransport.HasRemoteServerConnection(); }
        }

        internal static bool IsClientFastLerpActive
        {
            get
            {
                return IsClientSmoothActive
                    && _hostSupportsFastTick
                    && (Plugin.ConfigFastRemoteLerp == null || Plugin.ConfigFastRemoteLerp.Value);
            }
        }

        internal static bool IsHostSession
        {
            get { return SmoothTransport.ActiveServer != null; }
        }

        internal static int SmoothClientCount
        {
            get { return SmoothClientUniqueIds.Count; }
        }

        internal static bool ShouldUpgradeHostTickRate()
        {
            return IsEnabled
                && IsHostSession
                && (Plugin.ConfigUpgradeHostTickRate == null || Plugin.ConfigUpgradeHostTickRate.Value)
                && SmoothTransport.HasAnyRemoteClients();
        }

        internal static void ShowToast(string message)
        {
            if (Plugin.ConfigShowHud == null || !Plugin.ConfigShowHud.Value)
            {
                return;
            }
            float duration = Plugin.ConfigHudDurationSeconds != null ? Plugin.ConfigHudDurationSeconds.Value : 5.0f;
            HudMessage = message;
            HudExpireTime = Time.realtimeSinceStartup + duration;
        }

        internal static void ToggleEnabledByUser()
        {
            if (Plugin.ConfigEnabled == null) return;
            Plugin.ConfigEnabled.Value = !Plugin.ConfigEnabled.Value;
            if (Plugin.ConfigEnabled.Value)
            {
                if (_clientHandshakeComplete)
                {
                    ShowToast("OC2SmoothClient: 已开启无延迟同步");
                }
                else
                {
                    ResetClientHandshake("Re-enabled by user");
                    ShowToast("OC2SmoothClient: 已开启 (等待主机握手)");
                }
            }
            else
            {
                ClientActionPredictor.RollbackAll("Disabled by user");
                ShowToast("OC2SmoothClient: 已暂停 (回退原版同步)");
            }
        }

        internal static void ResetAll(string reason)
        {
            Plugin.LogDebug("ResetAll: " + reason);
            _clientHandshakeComplete = false;
            _hostSupportsFastTick = false;
            _handshakeAttempts = 0;
            _nextHandshakeTime = 0f;
            ClientActionPredictor.RollbackAll(reason);
            ClientChefs.Clear();
            SmoothClientUniqueIds.Clear();
            HostChefs.Clear();
            FlyingItems.Clear();
            SmoothTelemetry.ResetLevelCounters();
        }

        internal static void ResetClientHandshake(string reason)
        {
            Plugin.LogDebug("ResetClientHandshake: " + reason);
            _clientHandshakeComplete = false;
            _hostSupportsFastTick = false;
            _handshakeAttempts = 0;
            _nextHandshakeTime = Time.realtimeSinceStartup + 0.5f;
            _clientNonce++;
            ClientActionPredictor.RollbackAll(reason);
            foreach (ClientChefRuntime rt in ClientChefs.Values)
            {
                rt.StateMachine.Reset(1);
                rt.EmitDetector.Reset();
                rt.CarryGuard.Reset();
                rt.NextSequence = 1;
                rt.IdleSinceTime = -1f;
                rt.HighDriftSinceTime = -1f;
                rt.SpawnWaitStartTime = -1f;
                rt.InitialSpawnAligned = false;
                rt.HasReceivedHostPos = false;
                rt.HadPendingSnap = false;
            }
        }

        internal static void OnHostClientDisconnected(IOnlineMultiplayerSessionUserId userId)
        {
            if (userId == null) return;
            byte uid = userId.UniqueId;
            if (SmoothClientUniqueIds.Remove(uid))
            {
                Plugin.Log.LogInfo(string.Format("Smooth client (uid={0}) disconnected.", uid));
            }

            List<uint> toRemove = new List<uint>();
            foreach (KeyValuePair<uint, HostChefRuntime> kv in HostChefs)
            {
                if (kv.Value.HasOwner && kv.Value.OwnerUniqueId == uid)
                {
                    toRemove.Add(kv.Key);
                }
            }
            for (int i = 0; i < toRemove.Count; i++)
            {
                HostChefs.Remove(toRemove[i]);
            }
        }

        internal static void OnSceneOrLevelReset()
        {
            ClientActionPredictor.RollbackAll("SceneLoaded");
            ClientChefs.Clear();
            HostChefs.Clear();
            FlyingItems.Clear();
            SmoothTelemetry.ResetLevelCounters();
            if (SmoothTransport.HasRemoteServerConnection() && !_clientHandshakeComplete)
            {
                _handshakeAttempts = 0;
                _nextHandshakeTime = Time.realtimeSinceStartup + 0.5f;
            }
        }

        internal static void Tick()
        {
            float now = Time.realtimeSinceStartup;

            // Client-side handshake retries when connected to a remote host
            if (IsEnabled && !_clientHandshakeComplete && SmoothTransport.HasRemoteServerConnection())
            {
                if (_handshakeAttempts < MaxHandshakeAttempts && now >= _nextHandshakeTime)
                {
                    _handshakeAttempts++;
                    _nextHandshakeTime = now + HandshakeRetryInterval;
                    bool sent = SmoothTransport.SendClientHello(new ClientHelloPacket
                    {
                        ProtocolVersion = SmoothProtocol.ProtocolVersion,
                        ClientNonce = _clientNonce
                    });
                    Plugin.LogDebug(string.Format("Sent ClientHello attempt {0}/{1} (sent={2})", _handshakeAttempts, MaxHandshakeAttempts, sent));
                }
            }
        }

        internal static void FixedTickHost()
        {
            if (!IsEnabled || !IsHostSession || HostChefs.Count == 0)
            {
                return;
            }

            double now = Time.realtimeSinceStartup;
            List<uint> dead = null;
            foreach (KeyValuePair<uint, HostChefRuntime> kv in HostChefs)
            {
                HostChefRuntime rt = kv.Value;
                if (rt.Sync == null)
                {
                    if (dead == null) dead = new List<uint>();
                    dead.Add(kv.Key);
                    continue;
                }

                if (!IsHostSmoothMotorActive(rt, now))
                {
                    continue;
                }

                // Keep Rigidbody aligned on physics tick too so collisions/triggers/catch scans use live position
                ApplySmoothRenderStepToHostChef(rt, now, Time.fixedDeltaTime, false);
            }

            if (dead != null)
            {
                for (int i = 0; i < dead.Count; i++)
                {
                    HostChefs.Remove(dead[i]);
                }
            }
        }

        /// <summary>
        /// Runs every render frame (60Hz/144Hz/240Hz) on Host to glide remote smooth-synced chefs continuously
        /// using bounded velocity dead-reckoning + frame-rate-independent exponential damping.
        /// </summary>
        internal static void UpdateHostSmoothVisuals(float deltaTime)
        {
            if (!IsEnabled || !IsHostSession || HostChefs.Count == 0 || deltaTime <= 0f)
            {
                return;
            }

            double now = Time.realtimeSinceStartup;

            foreach (KeyValuePair<uint, HostChefRuntime> kv in HostChefs)
            {
                HostChefRuntime rt = kv.Value;
                if (rt.Sync == null || !IsHostSmoothMotorActive(rt, now))
                {
                    continue;
                }

                ApplySmoothRenderStepToHostChef(rt, now, deltaTime, true);
            }
        }

        private static bool IsHostSmoothMotorActive(HostChefRuntime rt, double now)
        {
            if (rt == null || rt.Sync == null || !rt.HasOwner || !SmoothClientUniqueIds.Contains(rt.OwnerUniqueId))
            {
                return false;
            }
            if (rt.Motor.IsStale(now, 0.35))
            {
                return false;
            }
            if (rt.StateMachine.IsHostAuthoritative(now) || IsServerSyncPaused(rt.Sync))
            {
                rt.Motor.Reset();
                return false;
            }
            if (IsHostChefUnderKnockback(rt))
            {
                return false;
            }
            return true;
        }

        private static bool IsHostChefUnderKnockback(HostChefRuntime rt)
        {
            if (rt.ControlsImpl == null && rt.Sync != null)
            {
                rt.ControlsImpl = rt.Sync.GetComponent<ClientPlayerControlsImpl_Default>();
            }
            if (rt.ControlsImpl != null && ClientControlsImpactTimerField != null)
            {
                return (float)ClientControlsImpactTimerField.GetValue(rt.ControlsImpl) > 0f;
            }
            return false;
        }

        internal static void OnCustomPacketReceived(PeerBase peer, NetworkConnection connection, byte[] buffer, int length)
        {
            if (!SmoothProtocol.TryPeekKind(buffer, 0, length, out SmoothPacketKind kind))
            {
                return;
            }

            bool isServerPeer = peer is Server;
            IOnlineMultiplayerSessionUserId sender = connection != null ? connection.GetRemoteSessionUserId() : null;

            switch (kind)
            {
                case SmoothPacketKind.ClientHello:
                    if (isServerPeer && sender != null && SmoothProtocol.TryReadClientHello(buffer, 0, length, out ClientHelloPacket hello))
                    {
                        HandleClientHelloOnHost(sender, hello);
                    }
                    break;

                case SmoothPacketKind.HostWelcome:
                    if (!isServerPeer && SmoothProtocol.TryReadHostWelcome(buffer, 0, length, out HostWelcomePacket welcome))
                    {
                        HandleHostWelcomeOnClient(welcome);
                    }
                    break;

                case SmoothPacketKind.ClientChefState:
                    if (isServerPeer && sender != null && SmoothProtocol.TryReadClientChefState(buffer, 0, length, out ClientChefStatePacket state))
                    {
                        HandleClientChefStateOnHost(sender, state);
                    }
                    break;

                case SmoothPacketKind.HostEpochSync:
                    if (!isServerPeer && SmoothProtocol.TryReadHostEpochSync(buffer, 0, length, out HostEpochSyncPacket epochSync))
                    {
                        HandleHostEpochSyncOnClient(epochSync);
                    }
                    break;

                case SmoothPacketKind.ClientActionPose:
                    if (isServerPeer && sender != null && SmoothProtocol.TryReadClientActionPose(buffer, 0, length, out ClientActionPosePacket actionPose))
                    {
                        HandleClientActionPoseOnHost(sender, actionPose);
                    }
                    break;
            }
        }

        private static void HandleClientHelloOnHost(IOnlineMultiplayerSessionUserId sender, ClientHelloPacket hello)
        {
            if (hello.ProtocolVersion != SmoothProtocol.ProtocolVersion)
            {
                Plugin.Log.LogWarning(string.Format("ClientHello protocol mismatch: client=v{0}, host=v{1}.",
                    hello.ProtocolVersion, SmoothProtocol.ProtocolVersion));
                SmoothTransport.SendHostWelcome(sender, new HostWelcomePacket
                {
                    ProtocolVersion = SmoothProtocol.ProtocolVersion,
                    ServerNonce = hello.ClientNonce ^ 0x5A5A1234u,
                    Flags = 0
                });
                ShowToast(string.Format("OC2SmoothClient: 客机协议版本不匹配 (主机v{0}/客机v{1})，请更新",
                    SmoothProtocol.ProtocolVersion, hello.ProtocolVersion));
                return;
            }

            byte senderUid = sender.UniqueId;
            bool newlyAdded = SmoothClientUniqueIds.Add(senderUid);
            byte hostFlags = 0;
            if (IsEnabled) hostFlags |= 1;
            if (Plugin.ConfigUpgradeHostTickRate == null || Plugin.ConfigUpgradeHostTickRate.Value) hostFlags |= 2;

            SmoothTransport.SendHostWelcome(sender, new HostWelcomePacket
            {
                ProtocolVersion = SmoothProtocol.ProtocolVersion,
                ServerNonce = hello.ClientNonce ^ 0x5A5A1234u,
                Flags = hostFlags
            });

            if (newlyAdded)
            {
                Plugin.Log.LogInfo(string.Format("Handshake complete with remote client (uid={0}, smooth mode enabled).", senderUid));
                ShowToast("OC2SmoothClient: 已与客机建立无延迟同步");
            }

            foreach (HostChefRuntime rt in HostChefs.Values)
            {
                if (rt.Sync != null && ResolveOwner(rt) != null && rt.OwnerUniqueId == senderUid)
                {
                    rt.Owner = sender;
                    SendEpochSync(rt, EpochSyncReason.General, rt.StateMachine.IsHostAuthoritative(Time.realtimeSinceStartup), false);
                }
            }
        }

        private static void HandleHostWelcomeOnClient(HostWelcomePacket welcome)
        {
            if (welcome.ProtocolVersion != SmoothProtocol.ProtocolVersion)
            {
                Plugin.Log.LogWarning(string.Format("Host protocol mismatch: host=v{0}, client=v{1}.",
                    welcome.ProtocolVersion, SmoothProtocol.ProtocolVersion));
                _handshakeAttempts = MaxHandshakeAttempts;
                ShowToast(string.Format("OC2SmoothClient: 主客机版本不一致 (主机v{0}/客机v{1})，请更新到同版本",
                    welcome.ProtocolVersion, SmoothProtocol.ProtocolVersion));
                return;
            }

            if ((welcome.Flags & 1) == 0)
            {
                Plugin.Log.LogInfo("Host has OC2SmoothClient disabled; staying in vanilla mode.");
                ShowToast("OC2SmoothClient: 主机当前已关闭无延迟同步");
                return;
            }

            bool wasActive = _clientHandshakeComplete;
            _clientHandshakeComplete = true;
            _hostSupportsFastTick = (welcome.Flags & 2) != 0;
            if (!wasActive)
            {
                Plugin.Log.LogInfo(string.Format("Handshake complete with host! Smooth client active (hostFastTick={0}).", _hostSupportsFastTick));
                ShowToast(_hostSupportsFastTick
                    ? "OC2SmoothClient: 主机已支持 (50Hz高频+无延迟已开启)"
                    : "OC2SmoothClient: 主机已支持，无延迟同步已开启");
            }
        }

        internal static ClientChefRuntime RegisterOrGetClientChef(ClientChefSynchroniser sync)
        {
            if (sync == null) return null;
            uint entityId = EntitySerialisationRegistry.GetId(sync.gameObject);
            if (entityId == 0) return null;

            ClientChefRuntime rt;
            if (!ClientChefs.TryGetValue(entityId, out rt))
            {
                rt = new ClientChefRuntime
                {
                    EntityId = entityId,
                    Sync = sync
                };
                ClientChefs[entityId] = rt;
            }
            else
            {
                rt.Sync = sync;
            }
            return rt;
        }

        internal static void UnregisterClientChef(ClientChefSynchroniser sync)
        {
            if (sync == null) return;
            uint toRemove = 0;
            foreach (KeyValuePair<uint, ClientChefRuntime> kv in ClientChefs)
            {
                if (kv.Value.Sync == sync)
                {
                    toRemove = kv.Key;
                    break;
                }
            }
            if (toRemove != 0)
            {
                ClientChefs.Remove(toRemove);
            }
        }

        internal static HostChefRuntime RegisterOrGetHostChef(ServerChefSynchroniser sync)
        {
            if (sync == null) return null;
            uint entityId = sync.GetEntityId();
            if (entityId == 0)
            {
                entityId = EntitySerialisationRegistry.GetId(sync.gameObject);
            }
            if (entityId == 0) return null;

            HostChefRuntime rt;
            if (!HostChefs.TryGetValue(entityId, out rt))
            {
                MovementGuardConfig cfg = MovementGuardConfig.Default;
                if (Plugin.ConfigMaxActionGap != null)
                {
                    cfg.ActionPoseMaxGapUnits = Plugin.ConfigMaxActionGap.Value;
                }
                rt = new HostChefRuntime(cfg)
                {
                    EntityId = entityId,
                    Sync = sync
                };
                HostChefs[entityId] = rt;
            }
            else
            {
                rt.Sync = sync;
            }

            ResolveOwner(rt);
            return rt;
        }

        internal static HostChefRuntime TryGetHostChefByObject(GameObject chefGo)
        {
            if (chefGo == null) return null;
            uint entityId = EntitySerialisationRegistry.GetId(chefGo);
            if (entityId == 0) return null;

            HostChefRuntime rt;
            if (HostChefs.TryGetValue(entityId, out rt))
            {
                return rt;
            }

            ServerChefSynchroniser sync = chefGo.GetComponent<ServerChefSynchroniser>();
            return sync != null ? RegisterOrGetHostChef(sync) : null;
        }

        internal static ClientChefRuntime TryGetClientChefByObject(GameObject chefGo)
        {
            if (chefGo == null) return null;
            uint entityId = EntitySerialisationRegistry.GetId(chefGo);
            if (entityId == 0) return null;

            ClientChefRuntime rt;
            if (ClientChefs.TryGetValue(entityId, out rt))
            {
                return rt;
            }

            ClientChefSynchroniser sync = chefGo.GetComponent<ClientChefSynchroniser>();
            return sync != null ? RegisterOrGetClientChef(sync) : null;
        }

        internal static void UnregisterHostChef(ServerChefSynchroniser sync)
        {
            if (sync == null) return;
            uint toRemove = 0;
            foreach (KeyValuePair<uint, HostChefRuntime> kv in HostChefs)
            {
                if (kv.Value.Sync == sync)
                {
                    toRemove = kv.Key;
                    break;
                }
            }
            if (toRemove != 0)
            {
                HostChefs.Remove(toRemove);
            }
        }

        /// <summary>
        /// Called from ClientChefSynchroniser.RunCorrection prefix on remote clients.
        /// Returns true if we handled movement smoothly and vanilla RunCorrection should be skipped.
        /// </summary>
        internal static bool HandleClientFixedTick(ClientChefSynchroniser sync)
        {
            if (sync == null)
            {
                return false;
            }

            if (!IsEnabled)
            {
                SmoothTelemetry.RecordClientVanillaTick("Disabled");
                return false;
            }

            if (!SmoothTransport.HasRemoteServerConnection())
            {
                return false;
            }

            if (!_clientHandshakeComplete)
            {
                SmoothTelemetry.RecordClientVanillaTick("NoHandshake");
                return false;
            }

            if (!IsLocallyControlled(sync))
            {
                return false;
            }

            if (IsClientSyncPaused(sync))
            {
                SmoothTelemetry.RecordClientVanillaTick("SyncPaused");
                return false;
            }

            if (ClientSyncGoField != null && !(bool)ClientSyncGoField.GetValue(sync))
            {
                // During pre-round 3-2-1 countdown, keep host spawn positioning authoritative
                SmoothTelemetry.RecordClientVanillaTick("PreStartCountdown");
                return false;
            }

            ClientChefRuntime rt = RegisterOrGetClientChef(sync);
            if (rt == null)
            {
                SmoothTelemetry.RecordClientVanillaTick("NoEntityId");
                return false;
            }

            // CRITICAL: On level start (or after a large unhandled warp/teleporter), let vanilla RunCorrection
            // align the initial spawn into the kitchen once, with a 1.2s failsafe so custom DIY parent hierarchies
            // can NEVER trap the client in SpawnAligning forever!
            if (!rt.InitialSpawnAligned)
            {
                float nowF = Time.realtimeSinceStartup;
                if (rt.SpawnWaitStartTime < 0f)
                {
                    rt.SpawnWaitStartTime = nowF;
                }

                bool timedOut = (nowF - rt.SpawnWaitStartTime) >= 1.2f;
                if (!timedOut)
                {
                    if (!rt.HasReceivedHostPos)
                    {
                        SmoothTelemetry.RecordClientVanillaTick("WaitingHostSpawn");
                        return false;
                    }

                    float spawnDist = Vector3.Distance(sync.transform.position, rt.LastHostWorldPos);
                    if (spawnDist > 2.5f)
                    {
                        SmoothTelemetry.RecordClientVanillaTick("SpawnAligning");
                        return false;
                    }
                }

                rt.InitialSpawnAligned = true;
                rt.SpawnWaitStartTime = -1f;
                rt.HighDriftSinceTime = -1f;
                Plugin.LogDebug(string.Format("Client chef {0} initial spawn aligned (timedOut={1}); smooth authority active.", rt.EntityId, timedOut));
            }

            double now = Time.realtimeSinceStartup;

            // Apply pending authoritative snap from host if any
            if (rt.HadPendingSnap)
            {
                rt.HadPendingSnap = false;
                ApplyAuthoritativeSnapOnClient(sync, rt);
            }

            if (rt.StateMachine.IsHostAuthoritative(now))
            {
                // During respawn/cannon/teleportal/knockback, let vanilla host sync take full control
                SmoothTelemetry.RecordClientVanillaTick("HostLock:" + rt.StateMachine.ActiveLocks);
                return false;
            }

            PlayerControls controls = ClientSyncPlayerControlsField != null
                ? ClientSyncPlayerControlsField.GetValue(sync) as PlayerControls
                : null;

            if (controls == null || !controls.enabled)
            {
                SmoothTelemetry.RecordClientVanillaTick("ControlsDisabled");
                return false;
            }

            Rigidbody rb = ClientSyncRigidbodyField != null
                ? ClientSyncRigidbodyField.GetValue(sync) as Rigidbody
                : null;

            if (rb != null && rb.isKinematic)
            {
                SmoothTelemetry.RecordClientVanillaTick("Kinematic");
                return false;
            }

            bool directlyControlled = controls.GetDirectlyUnderPlayerControl();
            bool isMoving = (rb != null && rb.velocity.sqrMagnitude > 0.0025f) || controls.IsDashing();

            // In 2-chef single-player-pad mode, if this chef is NOT currently selected and has been stationary
            // for > 0.35s, fall back gently to vanilla sync if another player pushes it on the host.
            if (!directlyControlled && !isMoving)
            {
                if (rt.IdleSinceTime < 0f)
                {
                    rt.IdleSinceTime = Time.realtimeSinceStartup;
                }
                else if (Time.realtimeSinceStartup - rt.IdleSinceTime > 0.35f)
                {
                    SmoothTelemetry.RecordClientVanillaTick("UnselectedIdle");
                    return false;
                }
            }
            else
            {
                rt.IdleSinceTime = -1f;
            }

            SmoothTelemetry.RecordClientSmoothTick();

            // Keep all ClientChefSynchroniser cached positions/velocities synced to live local transform!
            // Critical: ClientPhysicsObjectSynchroniser.RunChefRelativePrediction reads GetDesiredPosition()
            // whenever a dropped/bumped item contacts the chef. Leaving m_DesiredPosition stale causes dropped
            // items to teleport toward the stale position and lerp back.
            Transform liveParent = GetClientLocalCurrentParent(sync);

            // 0ms local dynamic-platform parenting (rafts, trucks, moving platforms):
            // Keep client chef parented to the local ground IParentable immediately without waiting for host round-trip.
            bool disableReparent = ClientSyncDisableReparentField != null && (bool)ClientSyncDisableReparentField.GetValue(sync);
            if (!disableReparent && sync.transform.parent != liveParent)
            {
                sync.transform.SetParent(liveParent, true);
            }

            SyncClientChefCachedFields(sync, rb, liveParent);

            // Keep PositionRecorder up to date so switching back to vanilla never teleports unexpectedly
            PositionRecorder recorder = ClientSyncPositionRecorderField != null
                ? ClientSyncPositionRecorderField.GetValue(sync) as PositionRecorder
                : null;
            if (recorder != null)
            {
                recorder.TakeSample(TimeManager.GetFixedDeltaTime(sync.gameObject), liveParent, Time.time);
            }

            // Emit ClientChefState at full rock-solid 50Hz cadence + zero-wait burst on dash/turn/stop/platform-change
            int hz = Plugin.ConfigSendRateHz != null ? Plugin.ConfigSendRateHz.Value : 50;
            Transform resolvedParentTr;
            uint parentEntityId = ResolveParentEntityId(liveParent, sync.gameObject, out resolvedParentTr);
            Vector3 velocity = rb != null ? rb.velocity : Vector3.zero;
            bool isDashing = controls.IsDashing();

            EmitTrigger trigger = rt.EmitDetector.Evaluate(
                Time.realtimeSinceStartup,
                hz,
                isDashing,
                parentEntityId,
                ToVec3(velocity));

            if (trigger != EmitTrigger.None)
            {
                SendCurrentClientChefState(rt, sync, controls, rb, isMoving, parentEntityId, resolvedParentTr, trigger != EmitTrigger.Periodic);
            }

            return true;
        }

        internal static bool ShouldSkipLocalChefReceiveData(ClientChefSynchroniser sync, ChefPositionMessage dataReceived)
        {
            if (sync == null) return false;

            ClientChefRuntime rt = RegisterOrGetClientChef(sync);
            float drift = 0f;
            if (dataReceived != null && dataReceived.WorldObject != null)
            {
                Vector3 serverWorld = ResolveServerWorldPosition(sync, dataReceived.WorldObject);
                if (rt != null)
                {
                    rt.HasReceivedHostPos = true;
                    rt.LastHostWorldPos = serverWorld;
                }
                drift = Vector3.Distance(sync.transform.position, serverWorld);
                SmoothTelemetry.RecordClientServerDrift(drift);
            }

            if (!IsClientSmoothActive || rt == null)
            {
                return false;
            }

            // Until initial spawn into the kitchen is aligned, let vanilla LocalChefReceiveData + RunCorrection run!
            if (!rt.InitialSpawnAligned)
            {
                return false;
            }

            if (rt.StateMachine.IsHostAuthoritative(Time.realtimeSinceStartup) || IsClientSyncPaused(sync))
            {
                rt.HighDriftSinceTime = -1f;
                return false;
            }

            // Dual-channel safety circuit-breaker: ONLY trigger on extreme > 12m sustained desync (> 1.0s)
            // such as an unhooked DIY teleporter warp. Never falsely trigger during normal sprinting/dashing!
            if (drift > 12.0f)
            {
                float nowF = Time.realtimeSinceStartup;
                if (rt.HighDriftSinceTime < 0f)
                {
                    rt.HighDriftSinceTime = nowF;
                }
                else if (nowF - rt.HighDriftSinceTime > 1.0f)
                {
                    rt.HighDriftSinceTime = -1f;
                    rt.InitialSpawnAligned = false;
                    rt.SpawnWaitStartTime = -1f;
                    ClientActionPredictor.RollbackChef(sync.gameObject, "DriftRescue");
                    Plugin.LogDebug(string.Format("Drift safety circuit-breaker triggered (drift={0:F2}m); handing back to vanilla sync until re-aligned.", drift));
                    return false;
                }
            }
            else
            {
                rt.HighDriftSinceTime = -1f;
            }

            SmoothTelemetry.RecordClientLocalRecvSkipped(drift);
            return true;
        }

        /// <summary>
        /// Converts a vanilla WorldObjectMessage.LocalPosition into exact Unity world space, handling:
        /// 1. Dynamic networked IParentable (HasParent=true, ParentEntityID!=0)
        /// 2. Static scene parent like LevelRoot/KitchenRoot (HasParent=true, ParentEntityID==0)
        /// 3. DisableDynamicReparenting static parent
        /// 4. Unparented world space
        /// </summary>
        private static Vector3 ResolveServerWorldPosition(ClientChefSynchroniser sync, WorldObjectMessage wo)
        {
            if (wo.HasParent)
            {
                if (wo.ParentEntityID != 0)
                {
                    EntitySerialisationEntry pEntry = EntitySerialisationRegistry.GetEntry(wo.ParentEntityID);
                    if (pEntry != null && pEntry.m_GameObject != null)
                    {
                        IParentable p = pEntry.m_GameObject.RequestInterface<IParentable>();
                        Transform attachTr = p != null ? p.GetAttachPoint(sync.gameObject) : pEntry.m_GameObject.transform;
                        if (attachTr != null)
                        {
                            return attachTr.TransformPoint(wo.LocalPosition);
                        }
                    }
                }
                else if (sync.transform.parent != null)
                {
                    return sync.transform.parent.TransformPoint(wo.LocalPosition);
                }
            }
            else if (ClientSyncDisableReparentField != null && (bool)ClientSyncDisableReparentField.GetValue(sync) && sync.transform.parent != null)
            {
                return sync.transform.parent.TransformPoint(wo.LocalPosition);
            }
            return wo.LocalPosition;
        }

        internal static void SendCurrentClientChefState(
            ClientChefRuntime rt,
            ClientChefSynchroniser sync,
            PlayerControls controls,
            Rigidbody rb,
            bool isMoving,
            uint parentEntityId,
            Transform parentTransform,
            bool isBurst)
        {
            Transform tr = sync.transform;
            bool hasParent = parentEntityId != 0 && parentTransform != null;

            Vector3 encodedPos = hasParent ? parentTransform.InverseTransformPoint(tr.position) : tr.position;
            Vector3 velocity = rb != null ? rb.velocity : Vector3.zero;
            Quaternion rot = tr.rotation;

            ChefStateFlags flags = ChefStateFlags.None;
            if (hasParent) flags |= ChefStateFlags.HasParent;
            if (isMoving) flags |= ChefStateFlags.IsMoving;
            if (controls != null && controls.IsDashing()) flags |= ChefStateFlags.IsDashing;

            ClientChefStatePacket pkt = new ClientChefStatePacket
            {
                ChefEntityId = rt.EntityId,
                Sequence = rt.NextSequence++,
                Epoch = rt.StateMachine.CurrentEpoch,
                Flags = flags,
                ParentEntityId = parentEntityId,
                Position = ToVec3(encodedPos),
                Velocity = ToVec3(velocity),
                Rotation = ToQuat(rot),
                ClientTime = Time.time
            };

            if (SmoothTransport.SendClientChefState(pkt))
            {
                SmoothTelemetry.RecordClientStateSent(isBurst);
            }
        }

        internal static bool ShouldSuppressDuplicateCarryEvent(ChefEventMessage chefEvent)
        {
            if (!IsClientSmoothActive || chefEvent == null || chefEvent.ChefEntityID == 0)
            {
                return false;
            }
            if (Plugin.ConfigCarryDebounceGuard != null && !Plugin.ConfigCarryDebounceGuard.Value)
            {
                return false;
            }

            byte evtType = (byte)chefEvent.EventType;
            // Only protect PickUp (0), Place (1), Take (2)
            if (evtType > 2)
            {
                return false;
            }

            ClientChefRuntime rt;
            if (!ClientChefs.TryGetValue(chefEvent.ChefEntityID, out rt))
            {
                EntitySerialisationEntry entry = EntitySerialisationRegistry.GetEntry(chefEvent.ChefEntityID);
                if (entry == null || entry.m_GameObject == null) return false;
                rt = TryGetClientChefByObject(entry.m_GameObject);
                if (rt == null) return false;
            }

            double now = Time.realtimeSinceStartup;
            if (rt.CarryGuard.ShouldSuppressDuplicate(evtType, now))
            {
                SmoothTelemetry.RecordClientCarryGuardBlocked();
                return true;
            }

            double rtt = SmoothTransport.GetClientOneWayLatencySeconds() * 2.0;
            rt.CarryGuard.BeginPending(evtType, now, rtt);
            return false;
        }

        internal static void OnClientCarryConfirmed(GameObject chefGo)
        {
            if (chefGo == null) return;
            uint entityId = EntitySerialisationRegistry.GetId(chefGo);
            if (entityId == 0) return;

            ClientChefRuntime rt;
            if (ClientChefs.TryGetValue(entityId, out rt))
            {
                rt.CarryGuard.ConfirmFromHost();
            }
        }

        internal static void RecordFlyingItemSample(ServerThrowableItem item)
        {
            if (!IsEnabled || !IsHostSession || item == null)
            {
                return;
            }
            if (Plugin.ConfigLagCompensatedCatch != null && !Plugin.ConfigLagCompensatedCatch.Value)
            {
                return;
            }

            FlyingItemHistory hist;
            if (!FlyingItems.TryGetValue(item, out hist))
            {
                hist = new FlyingItemHistory();
                FlyingItems[item] = hist;
            }
            hist.Record(Time.realtimeSinceStartup, ToVec3(item.transform.position));
        }

        internal static void ClearFlyingItemHistory(ServerThrowableItem item)
        {
            if (item == null) return;
            FlyingItems.Remove(item);
        }

        internal static void TryLagCompensatedCatchOnHost(ServerPlayerControlsImpl_Default controlsImpl)
        {
            if (!IsEnabled || !IsHostSession || controlsImpl == null || FlyingItems.Count == 0)
            {
                return;
            }
            if (Plugin.ConfigLagCompensatedCatch != null && !Plugin.ConfigLagCompensatedCatch.Value)
            {
                return;
            }
            if (ServerControlsCarrierField == null || ServerControlsCatcherField == null ||
                ServerControlsObjectField == null || ServerControlsCompField == null ||
                ServerControlsEntityIdField == null || ServerSyncSendEventMethod == null)
            {
                return;
            }

            PlayerControls pc = ServerControlsCompField.GetValue(controlsImpl) as PlayerControls;
            if (pc == null || pc.m_bRespawning)
            {
                return;
            }

            // If chef is already holding an item (or vanilla Update_Catch just succeeded), nothing to rescue
            ICarrier carrier = ServerControlsCarrierField.GetValue(controlsImpl) as ICarrier;
            if (carrier == null || carrier.InspectCarriedItem() != null)
            {
                return;
            }

            uint chefEntityId = (uint)ServerControlsEntityIdField.GetValue(controlsImpl);
            HostChefRuntime rt;
            if (chefEntityId == 0 || !HostChefs.TryGetValue(chefEntityId, out rt) || !rt.HasOwner || !SmoothClientUniqueIds.Contains(rt.OwnerUniqueId))
            {
                return;
            }

            float owtt = SmoothTransport.GetHostClientOneWayLatencySeconds(rt.OwnerUniqueId);
            // Only activate lag-compensated catch for measurable latency (>= 25ms one-way / ~50ms+ RTT)
            if (owtt < 0.025f)
            {
                return;
            }
            float clampedOwtt = Mathf.Clamp(owtt, 0.025f, 0.22f);

            GameObject controlObj = ServerControlsObjectField.GetValue(controlsImpl) as GameObject;
            IHandleCatch catcher = ServerControlsCatcherField.GetValue(controlsImpl) as IHandleCatch;
            if (controlObj == null || catcher == null)
            {
                return;
            }

            double now = Time.realtimeSinceStartup;
            double rewindTime = now - clampedOwtt;
            Vec3 chefPos = ToVec3(controlObj.transform.position);
            Vector3 fwd = controlObj.transform.forward;
            Vec3 chefFwdXZ = new Vec3(fwd.x, 0f, fwd.z);
            Vector2 fwd2D = new Vector2(fwd.x, fwd.z).normalized;

            List<ServerThrowableItem> deadItems = null;
            foreach (KeyValuePair<ServerThrowableItem, FlyingItemHistory> kv in FlyingItems)
            {
                ServerThrowableItem item = kv.Key;
                if (item == null || !item.IsFlying())
                {
                    if (deadItems == null) deadItems = new List<ServerThrowableItem>();
                    deadItems.Add(item);
                    continue;
                }

                // Do not let the thrower immediately re-catch their own item right after launch
                if (item.GetFlightTime() < 0.12f)
                {
                    continue;
                }

                Vec3 histPos;
                if (!kv.Value.TrySampleAt(rewindTime, out histPos))
                {
                    continue;
                }

                if (!FlyingItemHistory.IsWithinCatchEnvelope(chefPos, chefFwdXZ, histPos, 1.30f, 1.45f, 0.15f))
                {
                    continue;
                }

                ICatchable catchable = item.gameObject.RequestInterface<ICatchable>();
                if (catchable == null || !catcher.CanHandleCatch(catchable, fwd2D))
                {
                    continue;
                }

                catcher.HandleCatch(catchable, fwd2D);
                EntitySerialisationEntry entry = EntitySerialisationRegistry.GetEntry(item.gameObject);
                if (entry != null && entry.m_Header != null)
                {
                    InputEventMessage msg = new InputEventMessage(InputEventMessage.InputEventType.Catch);
                    msg.entityId = entry.m_Header.m_uEntityID;
                    ServerSyncSendEventMethod.Invoke(controlsImpl, new object[] { msg });
                }
                MarkItemAndContainerUrgent(item.gameObject);
                FlyingItems.Remove(item);
                SmoothTelemetry.RecordHostLagCompCatch();
                break;
            }

            if (deadItems != null)
            {
                for (int i = 0; i < deadItems.Count; i++)
                {
                    if (deadItems[i] != null) FlyingItems.Remove(deadItems[i]);
                }
            }
        }

        internal static void SendActionPoseBeforeChefEvent(ChefEventMessage chefEvent)
        {
            if (!IsClientSmoothActive || Plugin.ConfigAlignActionPose == null || !Plugin.ConfigAlignActionPose.Value)
            {
                return;
            }
            if (chefEvent == null || chefEvent.ChefEntityID == 0)
            {
                return;
            }

            // Only align gameplay interaction events (PickUp=0, Place=1, Take=2, Interact=3, TriggerInteract=4, Throw=5)
            byte evtType = (byte)chefEvent.EventType;
            if (evtType > 5)
            {
                return;
            }

            ClientChefRuntime rt;
            if (!ClientChefs.TryGetValue(chefEvent.ChefEntityID, out rt) || rt.Sync == null)
            {
                EntitySerialisationEntry entry = EntitySerialisationRegistry.GetEntry(chefEvent.ChefEntityID);
                if (entry == null || entry.m_GameObject == null)
                {
                    return;
                }
                rt = TryGetClientChefByObject(entry.m_GameObject);
                if (rt == null || rt.Sync == null)
                {
                    return;
                }
            }

            if (!IsLocallyControlled(rt.Sync) || !rt.InitialSpawnAligned || rt.StateMachine.IsHostAuthoritative(Time.realtimeSinceStartup))
            {
                return;
            }

            Transform tr = rt.Sync.transform;
            Rigidbody rb = ClientSyncRigidbodyField != null
                ? ClientSyncRigidbodyField.GetValue(rt.Sync) as Rigidbody
                : null;

            Transform parentTransform;
            uint parentEntityId = ResolveParentEntityId(GetClientLocalCurrentParent(rt.Sync), rt.Sync.gameObject, out parentTransform);
            bool hasParent = parentEntityId != 0 && parentTransform != null;
            Vector3 encodedPos = hasParent ? parentTransform.InverseTransformPoint(tr.position) : tr.position;

            ClientActionPosePacket pkt = new ClientActionPosePacket
            {
                ChefEntityId = rt.EntityId,
                Epoch = rt.StateMachine.CurrentEpoch,
                ChefEventType = evtType,
                TargetEntityId = chefEvent.EntityID,
                HasParent = hasParent,
                ParentEntityId = parentEntityId,
                Position = ToVec3(encodedPos),
                Rotation = ToQuat(tr.rotation),
                Velocity = ToVec3(rb != null ? rb.velocity : Vector3.zero)
            };

            if (SmoothTransport.SendClientActionPose(pkt))
            {
                SmoothTelemetry.RecordClientActionPoseSent();
            }
        }

        private static void HandleClientChefStateOnHost(IOnlineMultiplayerSessionUserId sender, ClientChefStatePacket pkt)
        {
            SmoothTelemetry.RecordHostStateRecv();
            if (!IsEnabled)
            {
                return;
            }
            byte senderUid = sender.UniqueId;
            if (!SmoothClientUniqueIds.Contains(senderUid))
            {
                SmoothTelemetry.RecordHostDropNotSmoothClient();
                return;
            }

            HostChefRuntime rt;
            if (!HostChefs.TryGetValue(pkt.ChefEntityId, out rt) || rt.Sync == null)
            {
                EntitySerialisationEntry entry = EntitySerialisationRegistry.GetEntry(pkt.ChefEntityId);
                if (entry == null || entry.m_GameObject == null)
                {
                    return;
                }
                ServerChefSynchroniser sync = entry.m_GameObject.GetComponent<ServerChefSynchroniser>();
                if (sync == null)
                {
                    return;
                }
                rt = RegisterOrGetHostChef(sync);
                if (rt == null)
                {
                    return;
                }
            }

            IOnlineMultiplayerSessionUserId owner = ResolveOwner(rt);
            if (owner == null || rt.OwnerUniqueId != senderUid)
            {
                SmoothTelemetry.RecordHostDropOwnerMismatch();
                return;
            }
            // Refresh live connection user reference
            rt.Owner = sender;

            if (IsServerSyncPaused(rt.Sync))
            {
                SmoothTelemetry.RecordHostDropPausedOrLock();
                return;
            }

            Vector3 candidateWorldPos;
            Transform resolvedParentAttach;
            bool parentChanged;
            if (!TryResolveCandidateWorldPos(rt.Sync.transform, rt.Sync.gameObject, (pkt.Flags & ChefStateFlags.HasParent) != 0, pkt.ParentEntityId, pkt.Position, out candidateWorldPos, out resolvedParentAttach, out parentChanged))
            {
                return;
            }

            double now = Time.realtimeSinceStartup;
            if (rt.StateMachine.IsHostAuthoritative(now))
            {
                SmoothTelemetry.RecordHostDropPausedOrLock();
                return;
            }

            Vec3 currentHostPos = ToVec3(rt.Sync.transform.position);
            float gap = Vector3.Distance(rt.Sync.transform.position, candidateWorldPos);
            ValidationResult res = rt.Validator.ValidateChefState(rt.StateMachine, pkt, currentHostPos, ToVec3(candidateWorldPos), parentChanged, now);

            if (res == ValidationResult.Accepted)
            {
                SmoothTelemetry.RecordHostStateAccepted(gap);
                bool isDashing = (pkt.Flags & ChefStateFlags.IsDashing) != 0;
                bool dashRisingEdge = rt.Motor.IngestSample(ToVec3(candidateWorldPos), pkt.Velocity, pkt.Rotation, isDashing, now);
                rt.CachedTargetParent = resolvedParentAttach;

                // Sync dynamic moving-platform parenting immediately when client steps on/off a moving platform
                if (parentChanged && rt.Sync.transform.parent != resolvedParentAttach)
                {
                    rt.Sync.transform.SetParent(resolvedParentAttach, true);
                }

                // Keep host-side m_dashTimer synced so OnCollisionEnter -> OnDashCollision still bumps teammates
                if (rt.ControlsImpl == null)
                {
                    rt.ControlsImpl = rt.Sync.GetComponent<ClientPlayerControlsImpl_Default>();
                }
                if (rt.ControlsImpl != null && ClientControlsDashTimerField != null)
                {
                    ClientControlsDashTimerField.SetValue(rt.ControlsImpl, isDashing ? 0.15f : 0f);
                }

                // Trigger host dash VFX/SFX immediately on dash rising edge (zero extra wait for ControllerStateMessage)
                if (dashRisingEdge)
                {
                    if (rt.ServerControlsImpl == null)
                    {
                        rt.ServerControlsImpl = rt.Sync.GetComponent<ServerPlayerControlsImpl_Default>();
                    }
                    if (rt.ServerControlsImpl != null)
                    {
                        rt.ServerControlsImpl.StartDash();
                    }
                }
            }
            else if (res == ValidationResult.IgnoredStaleOrMismatch)
            {
                SmoothTelemetry.RecordHostDropEpochOrSeq();
            }
            else if (res == ValidationResult.RejectedExcessiveDisplacement)
            {
                SmoothTelemetry.RecordHostDropSanityReject();
                Plugin.LogDebug(string.Format("Host sanity reject for chef {0}: gap={1:F2}m",
                    pkt.ChefEntityId, gap));
                rt.StateMachine.ApplyTimedHostLock(now, 0.25);
                rt.Motor.Reset();
                SendEpochSync(rt, EpochSyncReason.SanityReject, false, true);
            }
        }

        internal static bool ShouldSkipHostUpdateMovement(ClientPlayerControlsImpl_Default controlsImpl)
        {
            if (!IsEnabled || !IsHostSession || controlsImpl == null || HostChefs.Count == 0)
            {
                return false;
            }

            uint entityId = EntitySerialisationRegistry.GetId(controlsImpl.gameObject);
            if (entityId == 0) return false;

            HostChefRuntime rt;
            if (!HostChefs.TryGetValue(entityId, out rt))
            {
                return false;
            }

            // Skip vanilla delayed-input Update_Movement on Host while our smooth tracker owns this remote chef!
            // This prevents ApplyGroundMovement's MovePosition(rb.position), stale rotation, and duplicate StartDash from fighting us.
            return IsHostSmoothMotorActive(rt, Time.realtimeSinceStartup);
        }

        internal static bool IsHostChefSmoothControlled(uint chefEntityId)
        {
            if (!IsEnabled || !IsHostSession || chefEntityId == 0 || HostChefs.Count == 0)
            {
                return false;
            }
            HostChefRuntime rt;
            return HostChefs.TryGetValue(chefEntityId, out rt) && IsHostSmoothMotorActive(rt, Time.realtimeSinceStartup);
        }

        internal static void MarkEventEntitiesUrgent(ChefEventMessage chefEvt)
        {
            if (!IsEnabled || !IsHostSession || chefEvt == null)
            {
                return;
            }
            if (Plugin.ConfigUrgentActionSync != null && !Plugin.ConfigUrgentActionSync.Value)
            {
                return;
            }

            bool flushedAny = false;
            if (chefEvt.ChefEntityID != 0)
            {
                EntitySerialisationEntry chefEntry = EntitySerialisationRegistry.GetEntry(chefEvt.ChefEntityID);
                if (chefEntry != null)
                {
                    chefEntry.SetRequiresUrgentUpdate(true);
                    flushedAny = true;
                }
            }

            if (chefEvt.EntityID != 0)
            {
                EntitySerialisationEntry targetEntry = EntitySerialisationRegistry.GetEntry(chefEvt.EntityID);
                if (targetEntry != null)
                {
                    targetEntry.SetRequiresUrgentUpdate(true);
                    flushedAny = true;
                    if (targetEntry.m_GameObject != null)
                    {
                        MarkItemAndContainerUrgent(targetEntry.m_GameObject);
                    }
                }
            }

            if (flushedAny)
            {
                EntitySerialisationRegistry.HasUrgentOutgoingUpdates = true;
                SmoothTelemetry.RecordHostUrgentFlush();
            }
        }

        internal static void MarkItemAndContainerUrgent(GameObject itemGo)
        {
            if (!IsEnabled || !IsHostSession || itemGo == null)
            {
                return;
            }
            if (Plugin.ConfigUrgentActionSync != null && !Plugin.ConfigUrgentActionSync.Value)
            {
                return;
            }

            bool flagged = false;
            EntitySerialisationEntry itemEntry = EntitySerialisationRegistry.GetEntry(itemGo);
            if (itemEntry != null)
            {
                itemEntry.SetRequiresUrgentUpdate(true);
                flagged = true;
            }

            PhysicalAttachment pa = itemGo.GetComponent<PhysicalAttachment>();
            if (pa != null && pa.m_container != null)
            {
                EntitySerialisationEntry containerEntry = EntitySerialisationRegistry.GetEntry(pa.m_container.gameObject);
                if (containerEntry != null)
                {
                    containerEntry.SetRequiresUrgentUpdate(true);
                    flagged = true;
                }
            }

            if (flagged)
            {
                EntitySerialisationRegistry.HasUrgentOutgoingUpdates = true;
                SmoothTelemetry.RecordHostUrgentFlush();
            }
        }

        private static void HandleClientActionPoseOnHost(IOnlineMultiplayerSessionUserId sender, ClientActionPosePacket pkt)
        {
            if (!IsEnabled || !SmoothClientUniqueIds.Contains(sender.UniqueId))
            {
                return;
            }
            if (Plugin.ConfigAlignActionPose != null && !Plugin.ConfigAlignActionPose.Value)
            {
                return;
            }

            HostChefRuntime rt;
            if (!HostChefs.TryGetValue(pkt.ChefEntityId, out rt) || rt.Sync == null)
            {
                EntitySerialisationEntry entry = EntitySerialisationRegistry.GetEntry(pkt.ChefEntityId);
                if (entry == null || entry.m_GameObject == null) return;
                rt = TryGetHostChefByObject(entry.m_GameObject);
                if (rt == null) return;
            }

            IOnlineMultiplayerSessionUserId owner = ResolveOwner(rt);
            if (owner == null || rt.OwnerUniqueId != sender.UniqueId)
            {
                return;
            }

            rt.Validator.StoreActionPose(rt.StateMachine, pkt, Time.realtimeSinceStartup);
        }

        internal static void TryAlignHostChefForEvent(IOnlineMultiplayerSessionUserId sender, ChefEventMessage chefEvent)
        {
            if (!IsEnabled || sender == null || chefEvent == null || !SmoothClientUniqueIds.Contains(sender.UniqueId))
            {
                return;
            }
            if (Plugin.ConfigAlignActionPose != null && !Plugin.ConfigAlignActionPose.Value)
            {
                return;
            }

            HostChefRuntime rt;
            if (!HostChefs.TryGetValue(chefEvent.ChefEntityID, out rt) || rt.Sync == null)
            {
                return;
            }

            IOnlineMultiplayerSessionUserId owner = ResolveOwner(rt);
            if (owner == null || rt.OwnerUniqueId != sender.UniqueId)
            {
                return;
            }

            double now = Time.realtimeSinceStartup;
            if (rt.StateMachine.IsHostAuthoritative(now) || IsServerSyncPaused(rt.Sync))
            {
                return;
            }

            Vector3 candidateWorldPos;
            bool parentChanged;
            ClientActionPosePacket consumed;
            if (!TryConsumeAndResolveActionPose(rt, (byte)chefEvent.EventType, now, out consumed, out candidateWorldPos, out parentChanged))
            {
                return;
            }

            Transform tr = rt.Sync.transform;
            Rigidbody rb = ServerSyncRigidbodyField != null
                ? ServerSyncRigidbodyField.GetValue(rt.Sync) as Rigidbody
                : null;

            Quaternion targetRot = ToUnityQuat(consumed.Rotation.Normalized());
            Vector3 targetVel = ToUnityVec3(consumed.Velocity);
            if (rb != null && !rb.isKinematic)
            {
                rb.position = candidateWorldPos;
                rb.velocity = targetVel;
            }
            tr.position = candidateWorldPos;
            tr.rotation = targetRot;

            rt.Motor.SyncAfterActionAlign(ToVec3(candidateWorldPos), consumed.Velocity, consumed.Rotation, now);
            SmoothTelemetry.RecordHostActionAligned();
        }

        private static bool TryConsumeAndResolveActionPose(
            HostChefRuntime rt,
            byte chefEventType,
            double now,
            out ClientActionPosePacket pose,
            out Vector3 worldPos,
            out bool parentChanged)
        {
            pose = default(ClientActionPosePacket);
            worldPos = Vector3.zero;
            parentChanged = false;

            Vec3 hostPos = ToVec3(rt.Sync.transform.position);
            if (!rt.Validator.TryConsumeActionPose(chefEventType, hostPos, hostPos, now, out pose))
            {
                return false;
            }

            Transform resolvedParentAttach;
            if (!TryResolveCandidateWorldPos(rt.Sync.transform, rt.Sync.gameObject, pose.HasParent, pose.ParentEntityId, pose.Position, out worldPos, out resolvedParentAttach, out parentChanged))
            {
                return false;
            }

            float maxGap = Plugin.ConfigMaxActionGap != null ? Plugin.ConfigMaxActionGap.Value : 4.5f;
            return Vector3.Distance(rt.Sync.transform.position, worldPos) <= maxGap;
        }

        private static void ApplySmoothRenderStepToHostChef(HostChefRuntime rt, double now, float deltaTime, bool updateRotation)
        {
            Transform tr = rt.Sync.transform;
            Rigidbody rb = ServerSyncRigidbodyField != null
                ? ServerSyncRigidbodyField.GetValue(rt.Sync) as Rigidbody
                : null;

            if (rb != null && rb.isKinematic)
            {
                return;
            }

            Vec3 nextPosV = rt.Motor.ComputeRenderStep(ToVec3(tr.position), now, deltaTime, out _);
            Vector3 nextPos = ToUnityVec3(nextPosV);

            tr.position = nextPos;
            if (rb != null)
            {
                rb.position = nextPos;
                rb.velocity = ToUnityVec3(rt.Motor.LatestSampleVel);
            }

            if (updateRotation)
            {
                float rotT = HostSmoothMotor.ComputeRotationBlendFactor(deltaTime);
                tr.rotation = Quaternion.Slerp(tr.rotation, ToUnityQuat(rt.Motor.LatestSampleRot), rotT);
            }
        }

        private static void HandleHostEpochSyncOnClient(HostEpochSyncPacket pkt)
        {
            ClientChefRuntime rt;
            if (!ClientChefs.TryGetValue(pkt.ChefEntityId, out rt))
            {
                EntitySerialisationEntry entry = EntitySerialisationRegistry.GetEntry(pkt.ChefEntityId);
                if (entry == null || entry.m_GameObject == null) return;
                rt = TryGetClientChefByObject(entry.m_GameObject);
                if (rt == null) return;
            }

            double now = Time.realtimeSinceStartup;
            double grace = pkt.LockHostAuthority ? 0.0 : 0.12;
            if (!rt.StateMachine.ApplyHostEpochSync(pkt.Epoch, pkt.LockHostAuthority, pkt.Reason, now, grace))
            {
                return;
            }

            Plugin.LogDebug(string.Format("Client received HostEpochSync chef={0} epoch={1} lock={2} reason={3} hasPos={4}",
                pkt.ChefEntityId, pkt.Epoch, pkt.LockHostAuthority, pkt.Reason, pkt.HasPosition));

            if (pkt.HasPosition)
            {
                rt.HadPendingSnap = true;
                rt.PendingSnapPos = pkt.Position;
                rt.PendingSnapHasParent = pkt.HasParent;
                rt.PendingSnapParentId = pkt.ParentEntityId;

                if (rt.Sync != null)
                {
                    ApplyAuthoritativeSnapOnClient(rt.Sync, rt);
                    rt.HadPendingSnap = false;
                }
            }
        }

        private static void ApplyAuthoritativeSnapOnClient(ClientChefSynchroniser sync, ClientChefRuntime rt)
        {
            Vector3 worldPos;
            Transform resolvedParentAttach;
            bool parentChanged;
            if (!TryResolveCandidateWorldPos(sync.transform, sync.gameObject, rt.PendingSnapHasParent, rt.PendingSnapParentId, rt.PendingSnapPos, out worldPos, out resolvedParentAttach, out parentChanged))
            {
                return;
            }

            PositionRecorder recorder = ClientSyncPositionRecorderField != null
                ? ClientSyncPositionRecorderField.GetValue(sync) as PositionRecorder
                : null;

            Rigidbody rb = ClientSyncRigidbodyField != null
                ? ClientSyncRigidbodyField.GetValue(sync) as Rigidbody
                : null;

            Transform curParent = GetClientLocalCurrentParent(sync);
            rt.HasReceivedHostPos = true;
            rt.LastHostWorldPos = worldPos;
            ClientActionPredictor.RollbackChef(sync.gameObject, "EpochSnap");
            SmoothTelemetry.RecordSmoothSnap();
            if (recorder != null)
            {
                SmoothTelemetry.SuppressTeleportCounting = true;
                try
                {
                    recorder.Teleport(worldPos, curParent);
                    recorder.Clear(curParent);
                }
                finally
                {
                    SmoothTelemetry.SuppressTeleportCounting = false;
                }
            }
            else
            {
                sync.transform.position = worldPos;
                if (rb != null && !rb.isKinematic)
                {
                    rb.position = worldPos;
                    rb.velocity = Vector3.zero;
                }
            }

            if (ClientSyncServerGlobalPosField != null) ClientSyncServerGlobalPosField.SetValue(sync, worldPos);
            if (ClientSyncQueuedGlobalPosField != null) ClientSyncQueuedGlobalPosField.SetValue(sync, worldPos);
            if (ClientSyncDesiredPosField != null) ClientSyncDesiredPosField.SetValue(sync, worldPos);
            Vector3 localPos = sync.transform.parent != null ? sync.transform.parent.InverseTransformPoint(worldPos) : worldPos;
            if (ClientSyncServerLocalPosField != null) ClientSyncServerLocalPosField.SetValue(sync, localPos);
            if (ClientSyncQueuedLocalPosField != null) ClientSyncQueuedLocalPosField.SetValue(sync, localPos);
            if (ClientSyncDesiredLocalPosField != null) ClientSyncDesiredLocalPosField.SetValue(sync, localPos);
        }

        private static void SyncClientChefCachedFields(ClientChefSynchroniser sync, Rigidbody rb, Transform currentParent)
        {
            Transform tr = sync.transform;
            Vector3 worldPos = tr.position;
            Vector3 localPos = currentParent != null ? currentParent.InverseTransformPoint(worldPos) : worldPos;
            Vector3 vel = rb != null ? rb.velocity : Vector3.zero;
            float nowTime = Time.time;

            if (ClientSyncDesiredPosField != null) ClientSyncDesiredPosField.SetValue(sync, worldPos);
            if (ClientSyncDesiredLocalPosField != null) ClientSyncDesiredLocalPosField.SetValue(sync, localPos);
            if (ClientSyncServerGlobalPosField != null) ClientSyncServerGlobalPosField.SetValue(sync, worldPos);
            if (ClientSyncServerLocalPosField != null) ClientSyncServerLocalPosField.SetValue(sync, localPos);
            if (ClientSyncQueuedGlobalPosField != null) ClientSyncQueuedGlobalPosField.SetValue(sync, worldPos);
            if (ClientSyncQueuedLocalPosField != null) ClientSyncQueuedLocalPosField.SetValue(sync, localPos);
            if (ClientSyncServerLastGlobalPosField != null) ClientSyncServerLastGlobalPosField.SetValue(sync, worldPos);
            if (ClientSyncServerLastLocalPosField != null) ClientSyncServerLastLocalPosField.SetValue(sync, localPos);
            if (ClientSyncServerParentField != null) ClientSyncServerParentField.SetValue(sync, currentParent);
            if (ClientSyncServerVelocityField != null) ClientSyncServerVelocityField.SetValue(sync, vel);
            if (ClientSyncReceivedTimeField != null) ClientSyncReceivedTimeField.SetValue(sync, nowTime);
            if (ClientSyncQueuedTimeField != null) ClientSyncQueuedTimeField.SetValue(sync, nowTime);
            if (ClientSyncDoCorrectionField != null) ClientSyncDoCorrectionField.SetValue(sync, false);
            if (ClientSyncLerpRigidBodyField != null) ClientSyncLerpRigidBodyField.SetValue(sync, false);
        }

        /// <summary>
        /// Handles two critical client-side reparenting fixes on DoReparenting Postfix:
        /// 1. When an item is attached to a locally controlled chef (PickUp) or predicted station (Place),
        ///    immediately snap localPosition/localRotation to zero and Reset() BasicLerp so the item NEVER
        ///    visibly yanks ("有东西扯一下") from 1.2m behind the chef!
        /// 2. When a held item detaches from a locally controlled chef back onto its kinematic ObjectContainer,
        ///    arm 0.30s Physics.IgnoreCollision(chef, item) so PhysX depenetration NEVER shoves the chef
        ///    backwards ("丢食材的时候角色会往后退一下")!
        /// </summary>
        internal static void OnClientItemReparented(ClientWorldObjectSynchroniser sync, IParentable oldParent, IParentable newParent)
        {
            if (!IsClientSmoothActive || sync == null)
            {
                return;
            }

            Transform itemTr = ClientWorldObjTransformField != null
                ? ClientWorldObjTransformField.GetValue(sync) as Transform
                : sync.transform;
            if (itemTr == null) return;

            // Case 1: Attached onto a locally controlled chef -> zero BasicLerp yank immediately!
            MonoBehaviour newMb = newParent as MonoBehaviour;
            if (newMb != null && !(newParent is ObjectContainer))
            {
                ClientChefSynchroniser targetChef = newMb.GetComponentInParent<ClientChefSynchroniser>();
                if (targetChef != null && IsLocallyControlled(targetChef))
                {
                    SnapItemAndResetLerper(sync, itemTr);
                    return;
                }

                // Also zero BasicLerp yank if this item was just predicted-placed onto an AttachStation
                if (newParent is ClientAttachStation && ClientActionPredictor.HasTrackedItem(sync.gameObject))
                {
                    SnapItemAndResetLerper(sync, itemTr);
                    return;
                }
            }

            // Case 2: Detached from a locally controlled chef back onto its kinematic physics ObjectContainer
            if (!(newParent is ObjectContainer))
            {
                return;
            }

            MonoBehaviour oldMb = oldParent as MonoBehaviour;
            if (oldMb == null)
            {
                return;
            }

            ClientChefSynchroniser chefSync = oldMb.GetComponentInParent<ClientChefSynchroniser>();
            if (chefSync == null || !IsLocallyControlled(chefSync))
            {
                return;
            }

            // CRITICAL: Always ignore chef<->item collision briefly on detach so kinematic ObjectContainer
            // NEVER kicks the throwing/dropping client chef backwards!
            ClientActionPredictor.IgnoreChefItemCollisionBriefly(chefSync.gameObject, sync.gameObject, 0.30);

            // If ClientActionPredictor owns the visual handoff for this item, let CompleteContainerBlendHandoff
            // position the container at SimPosition (forward in flight), NOT back inside the chef's chest!
            if (ClientActionPredictor.HasTrackedItem(sync.gameObject))
            {
                return;
            }

            PhysicalAttachment attachment = ClientWorldObjPhysicalAttachmentField != null
                ? ClientWorldObjPhysicalAttachmentField.GetValue(sync) as PhysicalAttachment
                : null;

            if (attachment == null || attachment.m_container == null)
            {
                return;
            }

            Vector3 worldPos = itemTr.position;
            Quaternion worldRot = itemTr.rotation;
            Rigidbody containerRb = attachment.m_container;
            containerRb.transform.position = worldPos;
            containerRb.transform.rotation = worldRot;
            containerRb.position = worldPos;
            containerRb.rotation = worldRot;
            itemTr.localPosition = Vector3.zero;
            itemTr.localRotation = Quaternion.identity;

            if (attachment.m_meshLerper != null)
            {
                attachment.m_meshLerper.SetServerPosition(worldPos, worldRot);
                attachment.m_meshLerper.SetPosition(worldPos);
            }
        }

        private static void SnapItemAndResetLerper(ClientWorldObjectSynchroniser sync, Transform itemTr)
        {
            itemTr.localPosition = Vector3.zero;
            itemTr.localRotation = Quaternion.identity;
            Lerp lerper = ClientWorldObjLerperField != null
                ? ClientWorldObjLerperField.GetValue(sync) as Lerp
                : null;
            if (lerper != null)
            {
                lerper.Reset();
            }
        }

        internal static void HostAcquireLock(GameObject chefGo, AuthorityLockFlags flag, EpochSyncReason reason)
        {
            if (!IsHostSession || chefGo == null) return;
            HostChefRuntime rt = TryGetHostChefByObject(chefGo);
            if (rt == null) return;
            IOnlineMultiplayerSessionUserId owner = ResolveOwner(rt);
            if (owner == null || !SmoothClientUniqueIds.Contains(rt.OwnerUniqueId)) return;

            rt.StateMachine.AcquireHostLock(flag);
            rt.Motor.Reset();
            SendEpochSync(rt, reason, true, false);
        }

        internal static void HostReleaseLock(GameObject chefGo, AuthorityLockFlags flag, EpochSyncReason reason, double graceSeconds = 0.12)
        {
            if (!IsHostSession || chefGo == null) return;
            HostChefRuntime rt = TryGetHostChefByObject(chefGo);
            if (rt == null) return;
            IOnlineMultiplayerSessionUserId owner = ResolveOwner(rt);
            if (owner == null || !SmoothClientUniqueIds.Contains(rt.OwnerUniqueId)) return;

            ushort newEpoch;
            bool unlocked = rt.StateMachine.ReleaseHostLock(flag, Time.realtimeSinceStartup, graceSeconds, out newEpoch);
            if (unlocked)
            {
                SendEpochSync(rt, reason, false, true);
            }
        }

        internal static void HostTriggerTimedLock(GameObject chefGo, EpochSyncReason reason, double durationSeconds)
        {
            if (!IsHostSession || chefGo == null) return;
            HostChefRuntime rt = TryGetHostChefByObject(chefGo);
            if (rt == null) return;
            IOnlineMultiplayerSessionUserId owner = ResolveOwner(rt);
            if (owner == null || !SmoothClientUniqueIds.Contains(rt.OwnerUniqueId)) return;

            rt.StateMachine.ApplyTimedHostLock(Time.realtimeSinceStartup, durationSeconds);
            rt.Motor.Reset();
            SendEpochSync(rt, reason, true, false);
        }

        internal static void ClientSetLocalLock(GameObject chefGo, AuthorityLockFlags flag, bool locked, double releaseGraceSeconds = 0.10)
        {
            if (chefGo == null) return;
            if (locked)
            {
                ClientActionPredictor.RollbackChef(chefGo, "LocalLock:" + flag);
            }
            ClientChefRuntime rt = TryGetClientChefByObject(chefGo);
            if (rt == null) return;
            rt.StateMachine.SetLocalLock(flag, locked, Time.realtimeSinceStartup, releaseGraceSeconds);
        }

        private static void SendEpochSync(HostChefRuntime rt, EpochSyncReason reason, bool lockHost, bool includePos)
        {
            if (rt == null || rt.Owner == null || rt.Sync == null) return;

            bool hasParent = false;
            uint parentId = 0;
            Vec3 pos = Vec3.Zero;

            if (includePos)
            {
                Transform tr = rt.Sync.transform;
                Transform parentTransform;
                parentId = ResolveParentEntityId(tr.parent, rt.Sync.gameObject, out parentTransform);
                hasParent = parentId != 0 && parentTransform != null;
                Vector3 encoded = hasParent ? parentTransform.InverseTransformPoint(tr.position) : tr.position;
                pos = ToVec3(encoded);
            }

            SmoothTransport.SendHostEpochSync(rt.Owner, new HostEpochSyncPacket
            {
                ChefEntityId = rt.EntityId,
                Epoch = rt.StateMachine.CurrentEpoch,
                Reason = reason,
                LockHostAuthority = lockHost,
                HasPosition = includePos,
                HasParent = hasParent,
                ParentEntityId = parentId,
                Position = pos
            });
        }

        private static IOnlineMultiplayerSessionUserId ResolveOwner(HostChefRuntime rt)
        {
            if (rt.HasOwner && rt.Owner != null)
            {
                return rt.Owner;
            }
            if (rt.Sync != null && ServerSyncOwnerField != null)
            {
                IOnlineMultiplayerSessionUserId owner = ServerSyncOwnerField.GetValue(rt.Sync) as IOnlineMultiplayerSessionUserId;
                if (owner != null)
                {
                    rt.Owner = owner;
                    rt.OwnerUniqueId = owner.UniqueId;
                    rt.HasOwner = true;
                    return owner;
                }
            }

            // Fallback lookup via ServerUserSystem.m_Users
            FastList<User> users = ServerUserSystem.m_Users;
            if (users != null)
            {
                for (int i = 0; i < users.Count; i++)
                {
                    User u = users._items[i];
                    if (u != null && !u.IsLocal && u.SessionId != null && (u.EntityID == rt.EntityId || u.Entity2ID == rt.EntityId))
                    {
                        rt.Owner = u.SessionId;
                        rt.OwnerUniqueId = u.SessionId.UniqueId;
                        rt.HasOwner = true;
                        return rt.Owner;
                    }
                }
            }
            return null;
        }

        private static bool TryResolveCandidateWorldPos(
            Transform chefTransform,
            GameObject chefGo,
            bool hasParent,
            uint parentEntityId,
            Vec3 encodedPos,
            out Vector3 worldPos,
            out Transform resolvedParentAttach,
            out bool parentChanged)
        {
            worldPos = Vector3.zero;
            resolvedParentAttach = null;
            parentChanged = false;
            if (!encodedPos.IsFinite())
            {
                return false;
            }

            Transform currentParentTransform;
            uint currentParentId = ResolveParentEntityId(chefTransform != null ? chefTransform.parent : null, chefGo, out currentParentTransform);
            parentChanged = (hasParent ? parentEntityId : 0u) != currentParentId;

            if (hasParent && parentEntityId != 0)
            {
                EntitySerialisationEntry entry = EntitySerialisationRegistry.GetEntry(parentEntityId);
                if (entry == null || entry.m_GameObject == null)
                {
                    return false;
                }
                // Match vanilla ServerWorldObjectSynchroniser / ClientWorldObjectSynchroniser: always use IParentable.GetAttachPoint!
                IParentable parentable = entry.m_GameObject.RequestInterface<IParentable>();
                resolvedParentAttach = (parentable != null && chefGo != null)
                    ? parentable.GetAttachPoint(chefGo)
                    : entry.m_GameObject.transform;
                if (resolvedParentAttach == null)
                {
                    resolvedParentAttach = entry.m_GameObject.transform;
                }
                worldPos = resolvedParentAttach.TransformPoint(ToUnityVec3(encodedPos));
                return true;
            }

            worldPos = ToUnityVec3(encodedPos);
            return true;
        }

        internal static uint ResolveParentEntityId(Transform parentTransform, GameObject childGo, out Transform resolvedAttachTransform)
        {
            resolvedAttachTransform = null;
            if (parentTransform == null)
            {
                return 0;
            }

            IParentable parentable = parentTransform.gameObject.RequestInterfaceUpwardsRecursive<IParentable>();
            MonoBehaviour mb = parentable as MonoBehaviour;
            GameObject targetGo = mb != null ? mb.gameObject : parentTransform.gameObject;
            EntitySerialisationEntry entry = EntitySerialisationRegistry.GetEntry(targetGo);
            if (entry != null && entry.m_Header != null && entry.m_Header.m_uEntityID != 0)
            {
                resolvedAttachTransform = (parentable != null && childGo != null)
                    ? parentable.GetAttachPoint(childGo)
                    : targetGo.transform;
                if (resolvedAttachTransform == null)
                {
                    resolvedAttachTransform = targetGo.transform;
                }
                return entry.m_Header.m_uEntityID;
            }
            return 0;
        }

        internal static bool IsLocallyControlled(ClientChefSynchroniser sync)
        {
            return sync != null && ClientSyncLocalField != null && (bool)ClientSyncLocalField.GetValue(sync);
        }

        internal static bool IsClientSyncPaused(ClientChefSynchroniser sync)
        {
            return sync != null && ClientSyncPausedField != null && (bool)ClientSyncPausedField.GetValue(sync);
        }

        internal static bool IsServerSyncPaused(ServerChefSynchroniser sync)
        {
            return sync != null && ServerSyncPausedField != null && (bool)ServerSyncPausedField.GetValue(sync);
        }

        private static Transform GetClientLocalCurrentParent(ClientChefSynchroniser sync)
        {
            if (sync == null) return null;
            if (ClientSyncGetLocalParentMethod != null)
            {
                return ClientSyncGetLocalParentMethod.Invoke(sync, null) as Transform;
            }
            return sync.transform.parent;
        }

        private static Vec3 ToVec3(Vector3 v)
        {
            return new Vec3(v.x, v.y, v.z);
        }

        private static Vector3 ToUnityVec3(Vec3 v)
        {
            return new Vector3(v.X, v.Y, v.Z);
        }

        private static Quat ToQuat(Quaternion q)
        {
            return new Quat(q.x, q.y, q.z, q.w);
        }

        private static Quaternion ToUnityQuat(Quat q)
        {
            return new Quaternion(q.X, q.Y, q.Z, q.W);
        }
    }
}
