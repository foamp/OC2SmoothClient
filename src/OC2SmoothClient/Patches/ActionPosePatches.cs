using HarmonyLib;
using OC2SmoothClient.Runtime;
using Team17.Online;
using Team17.Online.Multiplayer;
using Team17.Online.Multiplayer.Messaging;

namespace OC2SmoothClient.Patches
{
    /// <summary>
    /// Attaches exact client chef pose right before reliable ChefEventMessage packets (Throw/Place/Take/PickUp/Interact),
    /// and aligns the host chef right before ServerPlayerControlsImpl_Default.OnChefEvent executes.
    /// </summary>
    [HarmonyPatch]
    internal static class ActionPosePatches
    {
        [HarmonyPatch(typeof(Client), "SendMessageToServer")]
        [HarmonyPrefix]
        private static bool Client_SendMessageToServer_Prefix(MessageType type, Serialisable message)
        {
            if (type != MessageType.ChefEvent)
            {
                return true;
            }

            ChefEventMessage chefEvt = message as ChefEventMessage;
            if (chefEvt == null)
            {
                return true;
            }

            if (SmoothSessionManager.ShouldSuppressDuplicateCarryEvent(chefEvt))
            {
                return false;
            }

            SmoothSessionManager.SendActionPoseBeforeChefEvent(chefEvt);
            ClientActionPredictor.BeginPredictionForChefEvent(chefEvt);
            return true;
        }

        [HarmonyPatch(typeof(ClientPlayerAttachmentCarrier), "ApplyServerEvent")]
        [HarmonyPostfix]
        private static void ClientPlayerAttachmentCarrier_ApplyServerEvent_Postfix(ClientPlayerAttachmentCarrier __instance)
        {
            if (__instance != null)
            {
                SmoothSessionManager.OnClientCarryConfirmed(__instance.gameObject);
                ClientActionPredictor.OnHostCarryConfirmed(__instance.gameObject, __instance.InspectCarriedItem());
            }
        }

        [HarmonyPatch(typeof(ServerPlayerControlsImpl_Default), "OnChefEvent")]
        [HarmonyPrefix]
        private static void ServerPlayerControlsImpl_Default_OnChefEvent_Prefix(
            IOnlineMultiplayerSessionUserId userID,
            Serialisable serialisable)
        {
            ChefEventMessage chefEvt = serialisable as ChefEventMessage;
            if (chefEvt != null)
            {
                SmoothSessionManager.TryAlignHostChefForEvent(userID, chefEvt);
            }
        }

        [HarmonyPatch(typeof(ServerPlayerControlsImpl_Default), "OnChefEvent")]
        [HarmonyPostfix]
        private static void ServerPlayerControlsImpl_Default_OnChefEvent_Postfix(Serialisable serialisable)
        {
            ChefEventMessage chefEvt = serialisable as ChefEventMessage;
            if (chefEvt != null)
            {
                SmoothSessionManager.MarkEventEntitiesUrgent(chefEvt);
            }
        }

        [HarmonyPatch(typeof(ServerPlayerControlsImpl_Default), "Update_Catch")]
        [HarmonyPostfix]
        private static void ServerPlayerControlsImpl_Default_Update_Catch_Postfix(ServerPlayerControlsImpl_Default __instance)
        {
            if (__instance != null)
            {
                SmoothSessionManager.TryLagCompensatedCatchOnHost(__instance);
            }
        }
    }
}
