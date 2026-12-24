using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using OC2SmoothClient.Core;
using OC2SmoothClient.Runtime;
using Team17.Online.Multiplayer.Messaging;
using UnityEngine;

namespace OC2SmoothClient.Patches
{
    /// <summary>
    /// Host-side high-impact netcode upgrades (zero-GC hot path):
    /// 1. Upgrades OC2's vanilla 10 Hz ServerSynchronisationScheduler to 50 Hz (Chefs) / 30 Hz (Items & Physics)
    ///    using a strongly-typed delegate (zero per-frame array/boxing allocation).
    /// 2. Stops stale 100ms-old ControllerStateMessage.rotation in ServerInputReceiver from snapping
    ///    our smoothly Slerped remote chef rotation backwards.
    /// 3. Immediately flags dropped/thrown items and their physics containers as UrgentUpdate (0ms scheduler wait).
    /// </summary>
    [HarmonyPatch]
    internal static class HostSchedulerPatches
    {
        private delegate void SynchroniseListDelegate(
            ServerSynchronisationScheduler instance,
            FastList<EntitySerialisationEntry> entities,
            float frameDelay,
            ref float nextUpdate);

        private static readonly FieldInfo SchedulerStartedField =
            AccessTools.Field(typeof(ServerSynchronisationScheduler), "m_bStarted");

        private static readonly FieldInfo SchedulerNextUpdateField =
            AccessTools.Field(typeof(ServerSynchronisationScheduler), "m_fNextUpdate");

        private static readonly FieldInfo SchedulerNextFastUpdateField =
            AccessTools.Field(typeof(ServerSynchronisationScheduler), "m_fNextFastUpdate");

        private static readonly FieldInfo SchedulerEntitiesListField =
            AccessTools.Field(typeof(ServerSynchronisationScheduler), "m_EntitiesList");

        private static readonly FieldInfo SchedulerFastEntitiesListField =
            AccessTools.Field(typeof(ServerSynchronisationScheduler), "m_FastEntitiesList");

        private static readonly MethodInfo SchedulerSynchroniseListMethod =
            AccessTools.Method(typeof(ServerSynchronisationScheduler), "SynchroniseList");

        private static readonly SynchroniseListDelegate SynchroniseListFast = BuildSynchroniseListDelegate();

        private static readonly FieldInfo InputReceiverChefEntityIdField =
            AccessTools.Field(typeof(ServerInputReceiver), "m_ChefEntityID");

        private static readonly FieldInfo InputReceiverTransformField =
            AccessTools.Field(typeof(ServerInputReceiver), "m_Transform");

        private static SynchroniseListDelegate BuildSynchroniseListDelegate()
        {
            if (SchedulerSynchroniseListMethod == null)
            {
                return null;
            }
            try
            {
                return (SynchroniseListDelegate)Delegate.CreateDelegate(
                    typeof(SynchroniseListDelegate),
                    SchedulerSynchroniseListMethod);
            }
            catch
            {
                return null;
            }
        }

        [HarmonyPatch(typeof(ServerSynchronisationScheduler), "Update")]
        [HarmonyPrefix]
        private static bool ServerSynchronisationScheduler_Update_Prefix(ServerSynchronisationScheduler __instance)
        {
            if (!SmoothSessionManager.ShouldUpgradeHostTickRate())
            {
                return true;
            }

            if (SchedulerStartedField == null || SchedulerNextUpdateField == null ||
                SchedulerNextFastUpdateField == null || SchedulerEntitiesListField == null ||
                SchedulerFastEntitiesListField == null || (SynchroniseListFast == null && SchedulerSynchroniseListMethod == null))
            {
                return true;
            }

            bool started = (bool)SchedulerStartedField.GetValue(__instance);
            if (!started)
            {
                return false;
            }

            float dt = Time.deltaTime;
            int entityHz = Plugin.ConfigHostEntitySyncHz != null ? Plugin.ConfigHostEntitySyncHz.Value : 30;
            int fastHz = Plugin.ConfigHostFastSyncHz != null ? Plugin.ConfigHostFastSyncHz.Value : 50;

            float entityDelay = SchedulerRateMath.ClampFrameDelay(entityHz, 10, 50);
            float fastDelay = SchedulerRateMath.ClampFrameDelay(fastHz, 15, 60);

            float nextUpdate = SchedulerRateMath.AdvanceTimerCapped((float)SchedulerNextUpdateField.GetValue(__instance), dt, entityDelay);
            float nextFast = SchedulerRateMath.AdvanceTimerCapped((float)SchedulerNextFastUpdateField.GetValue(__instance), dt, fastDelay);

            FastList<EntitySerialisationEntry> entitiesList = SchedulerEntitiesListField.GetValue(__instance) as FastList<EntitySerialisationEntry>;
            FastList<EntitySerialisationEntry> fastList = SchedulerFastEntitiesListField.GetValue(__instance) as FastList<EntitySerialisationEntry>;

            if (SynchroniseListFast != null)
            {
                SynchroniseListFast(__instance, entitiesList, entityDelay, ref nextUpdate);
                SchedulerNextUpdateField.SetValue(__instance, nextUpdate);

                SynchroniseListFast(__instance, fastList, fastDelay, ref nextFast);
                SchedulerNextFastUpdateField.SetValue(__instance, nextFast);
            }
            else
            {
                object[] entityArgs = new object[] { entitiesList, entityDelay, nextUpdate };
                SchedulerSynchroniseListMethod.Invoke(__instance, entityArgs);
                SchedulerNextUpdateField.SetValue(__instance, (float)entityArgs[2]);

                object[] fastArgs = new object[] { fastList, fastDelay, nextFast };
                SchedulerSynchroniseListMethod.Invoke(__instance, fastArgs);
                SchedulerNextFastUpdateField.SetValue(__instance, (float)fastArgs[2]);
            }

            EntitySerialisationRegistry.HasUrgentOutgoingUpdates = false;
            return false;
        }

        [HarmonyPatch(typeof(ServerInputReceiver), "InputServerMessageReceived")]
        [HarmonyPrefix]
        private static void ServerInputReceiver_InputServerMessageReceived_Prefix(
            ServerInputReceiver __instance,
            out Quaternion __state)
        {
            __state = Quaternion.identity;
            if (__instance == null || InputReceiverTransformField == null)
            {
                return;
            }
            Transform tr = InputReceiverTransformField.GetValue(__instance) as Transform;
            if (tr != null)
            {
                __state = tr.rotation;
            }
        }

        [HarmonyPatch(typeof(ServerInputReceiver), "InputServerMessageReceived")]
        [HarmonyPostfix]
        private static void ServerInputReceiver_InputServerMessageReceived_Postfix(
            ServerInputReceiver __instance,
            Quaternion __state)
        {
            if (__instance == null || InputReceiverChefEntityIdField == null || InputReceiverTransformField == null)
            {
                return;
            }

            uint chefId = (uint)InputReceiverChefEntityIdField.GetValue(__instance);
            if (chefId != 0 && SmoothSessionManager.IsHostChefSmoothControlled(chefId))
            {
                Transform tr = InputReceiverTransformField.GetValue(__instance) as Transform;
                if (tr != null)
                {
                    // Preserve our 144Hz Slerped rotation instead of letting stale ControllerStateMessage snap it back
                    tr.rotation = __state;
                }
            }
        }

        [HarmonyPatch(typeof(ServerPlayerAttachmentCarrier), "TakeItem", new[] { typeof(PlayerAttachTarget) })]
        [HarmonyPostfix]
        private static void ServerPlayerAttachmentCarrier_TakeItem_Postfix(GameObject __result)
        {
            if (__result != null)
            {
                SmoothSessionManager.MarkItemAndContainerUrgent(__result);
            }
        }

        [HarmonyPatch(typeof(ServerThrowableItem), "HandleThrow")]
        [HarmonyPostfix]
        private static void ServerThrowableItem_HandleThrow_Postfix(ServerThrowableItem __instance)
        {
            if (__instance != null)
            {
                SmoothSessionManager.MarkItemAndContainerUrgent(__instance.gameObject);
                SmoothSessionManager.RecordFlyingItemSample(__instance);
            }
        }

        [HarmonyPatch(typeof(ServerThrowableItem), "UpdateSynchronising")]
        [HarmonyPostfix]
        private static void ServerThrowableItem_UpdateSynchronising_Postfix(ServerThrowableItem __instance)
        {
            if (__instance != null && __instance.IsFlying())
            {
                SmoothSessionManager.RecordFlyingItemSample(__instance);
            }
        }

        [HarmonyPatch(typeof(ServerThrowableItem), "EndFlight")]
        [HarmonyPostfix]
        private static void ServerThrowableItem_EndFlight_Postfix(ServerThrowableItem __instance)
        {
            if (__instance != null)
            {
                SmoothSessionManager.ClearFlyingItemHistory(__instance);
            }
        }
    }
}
