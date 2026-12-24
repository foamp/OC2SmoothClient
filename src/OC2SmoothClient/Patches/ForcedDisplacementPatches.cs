using System;
using System.Collections;
using HarmonyLib;
using OC2SmoothClient.Core;
using OC2SmoothClient.Runtime;
using UnityEngine;

namespace OC2SmoothClient.Patches
{
    /// <summary>
    /// Handles all host-authoritative forced displacements:
    /// Respawn, Cannon load/launch/land, Teleportal transit, and Knockback impacts.
    /// </summary>
    [HarmonyPatch]
    internal static class ForcedDisplacementPatches
    {
        // --- Respawn ---

        [HarmonyPatch(typeof(ServerPlayerRespawnBehaviour), "RespawnCoroutine")]
        [HarmonyPostfix]
        private static void ServerPlayerRespawnBehaviour_RespawnCoroutine_Postfix(
            ServerPlayerRespawnBehaviour __instance,
            ref IEnumerator __result)
        {
            if (__instance == null || __result == null) return;
            GameObject chefGo = __instance.gameObject;
            SmoothSessionManager.HostAcquireLock(chefGo, AuthorityLockFlags.Respawn, EpochSyncReason.Respawn);
            __result = WrapCoroutine(__result, delegate
            {
                SmoothSessionManager.HostReleaseLock(chefGo, AuthorityLockFlags.Respawn, EpochSyncReason.Respawn, 0.18);
            });
        }

        [HarmonyPatch(typeof(ClientPlayerRespawnBehaviour), "PauseMovement")]
        [HarmonyPostfix]
        private static void ClientPlayerRespawnBehaviour_PauseMovement_Postfix(ClientPlayerRespawnBehaviour __instance)
        {
            if (__instance != null)
            {
                SmoothSessionManager.ClientSetLocalLock(__instance.gameObject, AuthorityLockFlags.Respawn, true, 0.0);
            }
        }

        [HarmonyPatch(typeof(ClientPlayerRespawnBehaviour), "ResumeMovement")]
        [HarmonyPostfix]
        private static void ClientPlayerRespawnBehaviour_ResumeMovement_Postfix(ClientPlayerRespawnBehaviour __instance)
        {
            if (__instance != null)
            {
                SmoothSessionManager.ClientSetLocalLock(__instance.gameObject, AuthorityLockFlags.Respawn, false, 0.18);
            }
        }

        // --- Cannon ---

        [HarmonyPatch(typeof(ServerCannon), "Load")]
        [HarmonyPrefix]
        private static void ServerCannon_Load_Prefix(GameObject _obj)
        {
            if (_obj != null && _obj.GetComponent<PlayerControls>() != null)
            {
                SmoothSessionManager.HostAcquireLock(_obj, AuthorityLockFlags.Cannon, EpochSyncReason.Cannon);
            }
        }

        [HarmonyPatch(typeof(ServerCannonPlayerHandler), "ExitCannonRoutine")]
        [HarmonyPostfix]
        private static void ServerCannonPlayerHandler_ExitCannonRoutine_Postfix(GameObject _obj)
        {
            if (_obj != null)
            {
                SmoothSessionManager.HostReleaseLock(_obj, AuthorityLockFlags.Cannon, EpochSyncReason.Cannon, 0.22);
            }
        }

        [HarmonyPatch(typeof(ClientCannonPlayerHandler), "Load")]
        [HarmonyPrefix]
        private static void ClientCannonPlayerHandler_Load_Prefix(GameObject _player)
        {
            if (_player != null)
            {
                SmoothSessionManager.ClientSetLocalLock(_player, AuthorityLockFlags.Cannon, true, 0.0);
            }
        }

        [HarmonyPatch(typeof(ClientCannonPlayerHandler), "Launch")]
        [HarmonyPrefix]
        private static void ClientCannonPlayerHandler_Launch_Prefix(GameObject _obj)
        {
            if (_obj != null)
            {
                SmoothSessionManager.ClientSetLocalLock(_obj, AuthorityLockFlags.Cannon, true, 0.0);
            }
        }

        [HarmonyPatch(typeof(ClientCannonPlayerHandler), "Land")]
        [HarmonyPostfix]
        private static void ClientCannonPlayerHandler_Land_Postfix(GameObject _obj)
        {
            if (_obj != null)
            {
                SmoothSessionManager.ClientSetLocalLock(_obj, AuthorityLockFlags.Cannon, false, 0.22);
            }
        }

        // --- Teleportal ---

        [HarmonyPatch(typeof(ServerTeleportal), "TeleportFrom")]
        [HarmonyPostfix]
        private static void ServerTeleportal_TeleportFrom_Postfix(ITeleportable _object, ref IEnumerator __result)
        {
            GameObject chefGo = ExtractChefGameObject(_object);
            if (chefGo == null || __result == null) return;
            SmoothSessionManager.HostAcquireLock(chefGo, AuthorityLockFlags.Teleportal, EpochSyncReason.Teleportal);
            __result = WrapCoroutine(__result, delegate
            {
                SmoothSessionManager.HostReleaseLock(chefGo, AuthorityLockFlags.Teleportal, EpochSyncReason.Teleportal, 0.16);
            });
        }

        [HarmonyPatch(typeof(ServerTeleportal), "TeleportTo")]
        [HarmonyPostfix]
        private static void ServerTeleportal_TeleportTo_Postfix(ITeleportable _object, ref IEnumerator __result)
        {
            GameObject chefGo = ExtractChefGameObject(_object);
            if (chefGo == null || __result == null) return;
            SmoothSessionManager.HostAcquireLock(chefGo, AuthorityLockFlags.Teleportal, EpochSyncReason.Teleportal);
            __result = WrapCoroutine(__result, delegate
            {
                SmoothSessionManager.HostReleaseLock(chefGo, AuthorityLockFlags.Teleportal, EpochSyncReason.Teleportal, 0.16);
            });
        }

        [HarmonyPatch(typeof(ClientTeleportal), "TeleportFrom")]
        [HarmonyPostfix]
        private static void ClientTeleportal_TeleportFrom_Postfix(IClientTeleportable _object, ref IEnumerator __result)
        {
            GameObject chefGo = ExtractChefGameObject(_object);
            if (chefGo == null || __result == null) return;
            SmoothSessionManager.ClientSetLocalLock(chefGo, AuthorityLockFlags.Teleportal, true, 0.0);
            __result = WrapCoroutine(__result, delegate
            {
                SmoothSessionManager.ClientSetLocalLock(chefGo, AuthorityLockFlags.Teleportal, false, 0.16);
            });
        }

        [HarmonyPatch(typeof(ClientTeleportal), "TeleportTo")]
        [HarmonyPostfix]
        private static void ClientTeleportal_TeleportTo_Postfix(IClientTeleportable _object, ref IEnumerator __result)
        {
            GameObject chefGo = ExtractChefGameObject(_object);
            if (chefGo == null || __result == null) return;
            SmoothSessionManager.ClientSetLocalLock(chefGo, AuthorityLockFlags.Teleportal, true, 0.0);
            __result = WrapCoroutine(__result, delegate
            {
                SmoothSessionManager.ClientSetLocalLock(chefGo, AuthorityLockFlags.Teleportal, false, 0.16);
            });
        }

        // --- Knockback ---

        [HarmonyPatch(typeof(ServerPlayerControlsImpl_Default), "ReceiveKnockbackEvent")]
        [HarmonyPostfix]
        private static void ServerPlayerControlsImpl_Default_ReceiveKnockbackEvent_Postfix(ServerPlayerControlsImpl_Default __instance)
        {
            if (__instance != null)
            {
                SmoothSessionManager.HostTriggerTimedLock(__instance.gameObject, EpochSyncReason.Knockback, 0.25);
            }
        }

        private static GameObject ExtractChefGameObject(object portable)
        {
            Component comp = portable as Component;
            if (comp == null || comp.gameObject == null)
            {
                return null;
            }
            return comp.gameObject.GetComponent<PlayerControls>() != null ? comp.gameObject : null;
        }

        private static IEnumerator WrapCoroutine(IEnumerator inner, Action onFinally)
        {
            try
            {
                while (inner != null && inner.MoveNext())
                {
                    yield return inner.Current;
                }
            }
            finally
            {
                if (onFinally != null)
                {
                    onFinally();
                }
            }
        }
    }
}
