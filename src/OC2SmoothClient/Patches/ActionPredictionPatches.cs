using HarmonyLib;
using OC2SmoothClient.Core;
using OC2SmoothClient.Runtime;
using UnityEngine;

namespace OC2SmoothClient.Patches
{
    /// <summary>
    /// v4.0 Hooks for Zero-Hitch MeshLerper Visual Prediction & Bidirectional Combo Buffering:
    /// - NEVER blocks underlying ClientWorldObjectSynchroniser / ClientPhysicsObjectSynchroniser packets!
    /// - Buffers rapid opposite-direction carry/throw combos (PickUp->Throw, PickUp->Place, Throw/Drop->PickUp).
    /// - Clears throw aiming & movement lock immediately at 0ms when an item is predicted thrown/dropped.
    /// - Drives 0ms chef Holding animation state and deduplicates host-delayed Pickup/PutDown/Throw audio.
    /// </summary>
    [HarmonyPatch]
    internal static class ActionPredictionPatches
    {
        [HarmonyPatch(typeof(ClientAttachStation), "ApplyServerEvent")]
        [HarmonyPostfix]
        private static void ClientAttachStation_ApplyServerEvent_Postfix(ClientAttachStation __instance)
        {
            ClientActionPredictor.OnHostStationEvent(__instance);
        }

        [HarmonyPatch(typeof(ClientThrowableItem), "StartFlight")]
        [HarmonyPostfix]
        private static void ClientThrowableItem_StartFlight_Postfix(ClientThrowableItem __instance)
        {
            ClientActionPredictor.OnHostThrowableStartFlight(__instance);
        }

        [HarmonyPatch(typeof(ClientPlayerControlsImpl_Default), "DoThrow")]
        [HarmonyPrefix]
        private static bool ClientPlayerControlsImpl_Default_DoThrow_Prefix(ClientPlayerControlsImpl_Default __instance)
        {
            if (__instance != null && ClientActionPredictor.ShouldSuppressHostDoThrow(__instance.gameObject))
            {
                return false;
            }
            return true;
        }

        [HarmonyPatch(typeof(ClientPlayerControlsImpl_Default), "OnCarriedItemChanged")]
        [HarmonyPrefix]
        private static bool ClientPlayerControlsImpl_Default_OnCarriedItemChanged_Prefix(
            ClientPlayerControlsImpl_Default __instance,
            GameObject _before,
            GameObject _after)
        {
            if (__instance != null && ClientActionPredictor.ShouldSuppressCarryAudio(__instance.gameObject, _before, _after))
            {
                return false;
            }
            return true;
        }

        [HarmonyPatch(typeof(ClientPlayerControlsImpl_Default), "Update_Carry")]
        [HarmonyPrefix]
        private static bool ClientPlayerControlsImpl_Default_Update_Carry_Prefix(ClientPlayerControlsImpl_Default __instance)
        {
            if (ClientActionPredictor.TryBufferCarryCombo(__instance))
            {
                return false;
            }
            return true;
        }

        [HarmonyPatch(typeof(ClientPlayerControlsImpl_Default), "Update_Throw")]
        [HarmonyPrefix]
        private static void ClientPlayerControlsImpl_Default_Update_Throw_Prefix(
            ClientPlayerControlsImpl_Default __instance,
            bool justReleased,
            bool isSuppressed)
        {
            ClientActionPredictor.TryBufferThrowIfPickupPending(__instance, justReleased, isSuppressed);
        }

        [HarmonyPatch(typeof(ClientPlayerControlsImpl_Default), "Update_Aim")]
        [HarmonyPostfix]
        private static void ClientPlayerControlsImpl_Default_Update_Aim_Postfix(ClientPlayerControlsImpl_Default __instance)
        {
            ClientActionPredictor.ClearAimIfPredictedEmpty(__instance);
        }

        [HarmonyPatch(typeof(PlayerAnimationDecisions), "IsHoldingSomething")]
        [HarmonyPostfix]
        private static void PlayerAnimationDecisions_IsHoldingSomething_Postfix(
            PlayerAnimationDecisions __instance,
            ref bool __result)
        {
            if (__instance == null) return;
            PredictedHandState pred = ClientActionPredictor.GetPredictedHandState(__instance.gameObject);
            if (pred == PredictedHandState.PredictedHolding)
            {
                __result = true;
            }
            else if (pred == PredictedHandState.PredictedEmpty)
            {
                __result = false;
            }
        }
    }
}
