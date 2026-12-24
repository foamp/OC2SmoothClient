using BitStream;
using HarmonyLib;
using OC2SmoothClient.Net;
using OC2SmoothClient.Runtime;
using Team17.Online;
using Team17.Online.Multiplayer;
using Team17.Online.Multiplayer.Connection;

namespace OC2SmoothClient.Patches
{
    [HarmonyPatch]
    internal static class NetworkLifecyclePatches
    {
        [HarmonyPatch(typeof(Server), "Initialise")]
        [HarmonyPostfix]
        private static void Server_Initialise_Postfix(Server __instance)
        {
            SmoothTransport.BindServer(__instance);
        }

        [HarmonyPatch(typeof(Server), "Reset")]
        [HarmonyPrefix]
        private static void Server_Reset_Prefix(Server __instance)
        {
            LatencySimulator.Clear();
            SmoothTransport.UnbindServer(__instance);
            SmoothSessionManager.ResetAll("Server.Reset");
        }

        [HarmonyPatch(typeof(Server), "OnUserRemoved")]
        [HarmonyPostfix]
        private static void Server_OnUserRemoved_Postfix(User user)
        {
            if (user != null && user.SessionId != null)
            {
                SmoothSessionManager.OnHostClientDisconnected(user.SessionId);
            }
        }

        [HarmonyPatch(typeof(Server), "HandleConnectionLost")]
        [HarmonyPostfix]
        private static void Server_HandleConnectionLost_Postfix(IOnlineMultiplayerSessionUserId sessionUserId)
        {
            if (sessionUserId != null)
            {
                SmoothSessionManager.OnHostClientDisconnected(sessionUserId);
            }
        }

        [HarmonyPatch(typeof(Client), "Initialise")]
        [HarmonyPostfix]
        private static void Client_Initialise_Postfix(Client __instance)
        {
            SmoothTransport.BindClient(__instance);
            SmoothSessionManager.ResetClientHandshake("Client.Initialise");
        }

        [HarmonyPatch(typeof(Client), "HandleOutgoingServerConnectionAccepted")]
        [HarmonyPostfix]
        private static void Client_HandleOutgoingServerConnectionAccepted_Postfix(Client __instance)
        {
            SmoothTransport.BindClient(__instance);
            SmoothSessionManager.ResetClientHandshake("Client connected to server");
        }

        [HarmonyPatch(typeof(Client), "Reset")]
        [HarmonyPrefix]
        private static void Client_Reset_Prefix(Client __instance)
        {
            LatencySimulator.Clear();
            SmoothTransport.UnbindClient(__instance);
            SmoothSessionManager.ResetClientHandshake("Client.Reset");
        }

        [HarmonyPatch(typeof(Client), "HandleConnectionLost")]
        [HarmonyPostfix]
        private static void Client_HandleConnectionLost_Postfix()
        {
            SmoothSessionManager.ResetClientHandshake("Client.HandleConnectionLost");
        }

        /// <summary>
        /// Intercepts custom OC2SmoothClient packets before OC2's Message.Deserialise / NetworkMessageTracker / Mailbox.
        /// Any vanilla message leaves reader untouched and proceeds normally.
        /// </summary>
        [HarmonyPatch(typeof(PeerBase), "HandleReceivedGameMessage")]
        [HarmonyPrefix]
        private static bool PeerBase_HandleReceivedGameMessage_Prefix(
            PeerBase __instance,
            BitStreamReader reader,
            NetworkConnection connection,
            int gameMessageSize)
        {
            byte[] packetBuffer;
            int packetLength;
            if (!SmoothTransport.TryInterceptCustomMessage(reader, gameMessageSize, out packetBuffer, out packetLength))
            {
                return true;
            }

            SmoothSessionManager.OnCustomPacketReceived(__instance, connection, packetBuffer, packetLength);
            return false;
        }

        [HarmonyPatch(typeof(RemoteConnection), "TransmitMessage")]
        [HarmonyPrefix]
        private static bool RemoteConnection_TransmitMessage_Prefix(
            RemoteConnection __instance,
            byte[] data,
            int size,
            bool bReliable,
            ref bool __result)
        {
            if (LatencySimulator.TryEnqueue(__instance, data, size, bReliable))
            {
                __result = true;
                return false;
            }
            return true;
        }
    }
}
