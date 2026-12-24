using HarmonyLib;
using OC2SmoothClient.Core;
using OC2SmoothClient.Runtime;
using Team17.Online.Multiplayer.Messaging;
using UnityEngine;

namespace OC2SmoothClient.Patches
{
    [HarmonyPatch]
    internal static class ChefSyncPatches
    {
        [HarmonyPatch(typeof(ClientChefSynchroniser), "StartSynchronising")]
        [HarmonyPostfix]
        private static void ClientChefSynchroniser_StartSynchronising_Postfix(ClientChefSynchroniser __instance)
        {
            if (SmoothSessionManager.IsLocallyControlled(__instance))
            {
                SmoothSessionManager.RegisterOrGetClientChef(__instance);
            }
        }

        [HarmonyPatch(typeof(ClientChefSynchroniser), "ChefSetup")]
        [HarmonyPostfix]
        private static void ClientChefSynchroniser_ChefSetup_Postfix(ClientChefSynchroniser __instance)
        {
            if (SmoothSessionManager.IsLocallyControlled(__instance))
            {
                SmoothSessionManager.RegisterOrGetClientChef(__instance);
            }
        }

        [HarmonyPatch(typeof(ClientChefSynchroniser), "OnDestroy")]
        [HarmonyPrefix]
        private static void ClientChefSynchroniser_OnDestroy_Prefix(ClientChefSynchroniser __instance)
        {
            SmoothSessionManager.UnregisterClientChef(__instance);
        }

        /// <summary>
        /// Replaces vanilla correction/rubber-banding on locally controlled remote chefs when smooth sync is active.
        /// Falls back automatically to vanilla RunCorrection during forced displacements or if host does not support the mod.
        /// </summary>
        [HarmonyPatch(typeof(ClientChefSynchroniser), "RunCorrection")]
        [HarmonyPrefix]
        private static bool ClientChefSynchroniser_RunCorrection_Prefix(ClientChefSynchroniser __instance)
        {
            if (SmoothSessionManager.HandleClientFixedTick(__instance))
            {
                return false;
            }
            return true;
        }

        /// <summary>
        /// When client authority is active, prevent stale server ChefPositionMessage from forcing dynamic reparenting
        /// or resetting local transforms mid-movement. During host locks (respawn/cannon/teleportal), allow full vanilla updates.
        /// </summary>
        [HarmonyPatch(typeof(ClientChefSynchroniser), "LocalChefReceiveData")]
        [HarmonyPrefix]
        private static bool ClientChefSynchroniser_LocalChefReceiveData_Prefix(
            ClientChefSynchroniser __instance,
            ChefPositionMessage dataReceived)
        {
            if (SmoothSessionManager.ShouldSkipLocalChefReceiveData(__instance, dataReceived))
            {
                return false;
            }
            return true;
        }

        [HarmonyPatch(typeof(PositionRecorder), "Teleport")]
        [HarmonyPostfix]
        private static void PositionRecorder_Teleport_Postfix()
        {
            SmoothTelemetry.RecordVanillaTeleport();
        }

        [HarmonyPatch(typeof(ClientPlayerControlsImpl_Default), "Update_Movement")]
        [HarmonyPrefix]
        private static bool ClientPlayerControlsImpl_Default_Update_Movement_Prefix(ClientPlayerControlsImpl_Default __instance)
        {
            if (SmoothSessionManager.ShouldSkipHostUpdateMovement(__instance))
            {
                return false;
            }
            return true;
        }

        [HarmonyPatch(typeof(ClientChefSynchroniser), "ApplyResumeData")]
        [HarmonyPostfix]
        private static void ClientChefSynchroniser_ApplyResumeData_Postfix(ClientChefSynchroniser __instance)
        {
            if (__instance != null && SmoothSessionManager.IsLocallyControlled(__instance))
            {
                SmoothSessionManager.ClientSetLocalLock(__instance.gameObject, AuthorityLockFlags.SyncPaused, false, 0.12);
            }
        }

        [HarmonyPatch(typeof(ServerChefSynchroniser), "StartSynchronising")]
        [HarmonyPostfix]
        private static void ServerChefSynchroniser_StartSynchronising_Postfix(ServerChefSynchroniser __instance)
        {
            SmoothSessionManager.RegisterOrGetHostChef(__instance);
        }

        [HarmonyPatch(typeof(ServerChefSynchroniser), "OnGameStateChanged")]
        [HarmonyPostfix]
        private static void ServerChefSynchroniser_OnGameStateChanged_Postfix(ServerChefSynchroniser __instance)
        {
            SmoothSessionManager.RegisterOrGetHostChef(__instance);
        }

        [HarmonyPatch(typeof(ClientWorldObjectSynchroniser), "Pause")]
        [HarmonyPostfix]
        private static void ClientWorldObjectSynchroniser_Pause_Postfix(ClientWorldObjectSynchroniser __instance)
        {
            ClientChefSynchroniser chefSync = __instance as ClientChefSynchroniser;
            if (chefSync != null && SmoothSessionManager.IsLocallyControlled(chefSync))
            {
                SmoothSessionManager.ClientSetLocalLock(chefSync.gameObject, AuthorityLockFlags.SyncPaused, true, 0.0);
            }
        }

        [HarmonyPatch(typeof(ClientWorldObjectSynchroniser), "Resume")]
        [HarmonyPostfix]
        private static void ClientWorldObjectSynchroniser_Resume_Postfix(ClientWorldObjectSynchroniser __instance)
        {
            ClientChefSynchroniser chefSync = __instance as ClientChefSynchroniser;
            if (chefSync != null && SmoothSessionManager.IsLocallyControlled(chefSync))
            {
                SmoothSessionManager.ClientSetLocalLock(chefSync.gameObject, AuthorityLockFlags.SyncPaused, false, 0.12);
            }
        }

        [HarmonyPatch(typeof(ClientWorldObjectSynchroniser), "DoReparenting")]
        [HarmonyPostfix]
        private static void ClientWorldObjectSynchroniser_DoReparenting_Postfix(
            ClientWorldObjectSynchroniser __instance,
            IParentable _oldParent,
            IParentable _newParent)
        {
            SmoothSessionManager.OnClientItemReparented(__instance, _oldParent, _newParent);
            ClientActionPredictor.OnClientWorldObjectReparented(__instance, _newParent);
        }

        [HarmonyPatch(typeof(ServerWorldObjectSynchroniser), "PausePositions")]
        [HarmonyPostfix]
        private static void ServerWorldObjectSynchroniser_PausePositions_Postfix(ServerWorldObjectSynchroniser __instance)
        {
            if (__instance is ServerChefSynchroniser)
            {
                SmoothSessionManager.HostAcquireLock(__instance.gameObject, AuthorityLockFlags.SyncPaused, EpochSyncReason.SyncPaused);
            }
        }

        [HarmonyPatch(typeof(ServerWorldObjectSynchroniser), "ResumePositions")]
        [HarmonyPostfix]
        private static void ServerWorldObjectSynchroniser_ResumePositions_Postfix(ServerWorldObjectSynchroniser __instance)
        {
            if (__instance is ServerChefSynchroniser)
            {
                SmoothSessionManager.HostReleaseLock(__instance.gameObject, AuthorityLockFlags.SyncPaused, EpochSyncReason.SyncPaused, 0.12);
            }
        }

        [HarmonyPatch(typeof(ServerWorldObjectSynchroniser), "ResumeAllClients")]
        [HarmonyPostfix]
        private static void ServerWorldObjectSynchroniser_ResumeAllClients_Postfix(ServerWorldObjectSynchroniser __instance)
        {
            if (__instance is ServerChefSynchroniser)
            {
                SmoothSessionManager.HostReleaseLock(__instance.gameObject, AuthorityLockFlags.SyncPaused, EpochSyncReason.SyncPaused, 0.12);
            }
        }
    }
}
