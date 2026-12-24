using System;
using System.Collections.Generic;
using System.Reflection;
using BitStream;
using HarmonyLib;
using OC2SmoothClient.Core;
using Team17.Online;
using Team17.Online.Multiplayer;
using Team17.Online.Multiplayer.Connection;

namespace OC2SmoothClient.Net
{
    /// <summary>
    /// Low-level custom message framing over OC2's native NetworkConnection batching.
    /// Uses MessageType 0xD9 + 4-byte magic "OCSC" so vanilla peers silently skip packets with zero errors.
    /// </summary>
    internal static class SmoothTransport
    {
        private static readonly FieldInfo ServerRemoteConnectionsField =
            AccessTools.Field(typeof(Server), "m_RemoteClientConnections");

        private static readonly FieldInfo ClientServerConnectionField =
            AccessTools.Field(typeof(Client), "m_ServerConnection");

        private static readonly FieldInfo ReaderByteArrayField =
            AccessTools.Field(typeof(BitStreamReader), "_byteArray");

        private static readonly FieldInfo ReaderByteIndexField =
            AccessTools.Field(typeof(BitStreamReader), "_byteArrayIndex");

        private static readonly FieldInfo ReaderPartialByteField =
            AccessTools.Field(typeof(BitStreamReader), "_partialByte");

        private static readonly FieldInfo ReaderPartialBitsField =
            AccessTools.Field(typeof(BitStreamReader), "_cbitsInPartialByte");

        private static readonly FieldInfo ReaderRemainingBitsField =
            AccessTools.Field(typeof(BitStreamReader), "_bufferLengthInBits");

        private static readonly FieldInfo RemoteConnReliableLatencyField =
            AccessTools.Field(typeof(RemoteConnection), "m_ReliableLatencyMeasure");

        private static readonly byte[] SendScratch = new byte[SmoothProtocol.MaxPacketSize];
        private static readonly byte[] RecvScratch = new byte[SmoothProtocol.MaxPacketSize];

        internal static Server ActiveServer { get; private set; }
        internal static Client ActiveClient { get; private set; }

        internal static void BindServer(Server server)
        {
            ActiveServer = server;
            Plugin.LogDebug("SmoothTransport bound Server instance.");
        }

        internal static void UnbindServer(Server server)
        {
            if (ActiveServer == server)
            {
                ActiveServer = null;
            }
        }

        internal static void BindClient(Client client)
        {
            ActiveClient = client;
            Plugin.LogDebug("SmoothTransport bound Client instance.");
        }

        internal static void UnbindClient(Client client)
        {
            if (ActiveClient == client)
            {
                ActiveClient = null;
            }
        }

        internal static bool HasRemoteServerConnection()
        {
            if (ActiveClient == null || ClientServerConnectionField == null)
            {
                return false;
            }
            NetworkConnection conn = ClientServerConnectionField.GetValue(ActiveClient) as NetworkConnection;
            if (conn == null)
            {
                return false;
            }
            return !(conn is LocalLoopbackConnection);
        }

        internal static bool HasAnyRemoteClients()
        {
            if (ActiveServer == null || ServerRemoteConnectionsField == null)
            {
                return false;
            }
            Dictionary<IOnlineMultiplayerSessionUserId, NetworkConnection> dict =
                ServerRemoteConnectionsField.GetValue(ActiveServer) as Dictionary<IOnlineMultiplayerSessionUserId, NetworkConnection>;
            return dict != null && dict.Count > 0;
        }

        internal static float GetClientOneWayLatencySeconds()
        {
            float baseLatency = 0.03f;
            if (ActiveClient != null && ClientServerConnectionField != null)
            {
                RemoteConnection rc = ClientServerConnectionField.GetValue(ActiveClient) as RemoteConnection;
                if (rc != null && RemoteConnReliableLatencyField != null)
                {
                    LatencyMeasure lm = RemoteConnReliableLatencyField.GetValue(rc) as LatencyMeasure;
                    if (lm != null)
                    {
                        float measured = lm.GetAverageOneWayTripTime();
                        if (measured > 0.001f && measured < 2.0f)
                        {
                            baseLatency = measured;
                        }
                    }
                }
            }
            return baseLatency + (LatencySimulator.CurrentDelayMs / 1000f);
        }

        internal static float GetHostClientOneWayLatencySeconds(byte clientUniqueId)
        {
            float baseLatency = 0.03f;
            if (ActiveServer != null && ServerRemoteConnectionsField != null)
            {
                Dictionary<IOnlineMultiplayerSessionUserId, NetworkConnection> dict =
                    ServerRemoteConnectionsField.GetValue(ActiveServer) as Dictionary<IOnlineMultiplayerSessionUserId, NetworkConnection>;
                if (dict != null)
                {
                    foreach (KeyValuePair<IOnlineMultiplayerSessionUserId, NetworkConnection> kv in dict)
                    {
                        if (kv.Key != null && kv.Key.UniqueId == clientUniqueId)
                        {
                            RemoteConnection rc = kv.Value as RemoteConnection;
                            if (rc != null && RemoteConnReliableLatencyField != null)
                            {
                                LatencyMeasure lm = RemoteConnReliableLatencyField.GetValue(rc) as LatencyMeasure;
                                if (lm != null)
                                {
                                    float measured = lm.GetAverageOneWayTripTime();
                                    if (measured > 0.001f && measured < 2.0f)
                                    {
                                        baseLatency = measured;
                                    }
                                }
                            }
                            break;
                        }
                    }
                }
            }
            return baseLatency + (LatencySimulator.CurrentDelayMs / 1000f);
        }

        internal static bool SendToHost(byte[] payload, int length, bool reliable)
        {
            if (ActiveClient == null || ClientServerConnectionField == null || length <= 0)
            {
                return false;
            }

            NetworkConnection conn = ClientServerConnectionField.GetValue(ActiveClient) as NetworkConnection;
            if (conn == null || conn is LocalLoopbackConnection)
            {
                return false;
            }

            try
            {
                return conn.SendMessage(payload, length, reliable);
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("SendToHost failed: " + ex.Message);
                return false;
            }
        }

        internal static bool SendToClient(IOnlineMultiplayerSessionUserId userId, byte[] payload, int length, bool reliable)
        {
            if (ActiveServer == null || userId == null || ServerRemoteConnectionsField == null || length <= 0)
            {
                return false;
            }

            Dictionary<IOnlineMultiplayerSessionUserId, NetworkConnection> dict =
                ServerRemoteConnectionsField.GetValue(ActiveServer) as Dictionary<IOnlineMultiplayerSessionUserId, NetworkConnection>;
            if (dict == null)
            {
                return false;
            }

            NetworkConnection conn;
            if (!dict.TryGetValue(userId, out conn) || conn == null)
            {
                // Fallback match by UniqueId in case OnlineMultiplayerSessionUserId instances differ
                byte targetUid = userId.UniqueId;
                foreach (KeyValuePair<IOnlineMultiplayerSessionUserId, NetworkConnection> kv in dict)
                {
                    if (kv.Key != null && kv.Key.UniqueId == targetUid && kv.Value != null)
                    {
                        conn = kv.Value;
                        break;
                    }
                }
            }
            if (conn == null)
            {
                return false;
            }

            try
            {
                return conn.SendMessage(payload, length, reliable);
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("SendToClient failed: " + ex.Message);
                return false;
            }
        }

        internal static bool SendClientHello(ClientHelloPacket pkt)
        {
            int len = SmoothProtocol.WriteClientHello(SendScratch, pkt);
            return SendToHost(SendScratch, len, true);
        }

        internal static bool SendHostWelcome(IOnlineMultiplayerSessionUserId userId, HostWelcomePacket pkt)
        {
            int len = SmoothProtocol.WriteHostWelcome(SendScratch, pkt);
            return SendToClient(userId, SendScratch, len, true);
        }

        internal static bool SendClientChefState(ClientChefStatePacket pkt)
        {
            int len = SmoothProtocol.WriteClientChefState(SendScratch, pkt);
            return SendToHost(SendScratch, len, false);
        }

        internal static bool SendHostEpochSync(IOnlineMultiplayerSessionUserId userId, HostEpochSyncPacket pkt)
        {
            int len = SmoothProtocol.WriteHostEpochSync(SendScratch, pkt);
            return SendToClient(userId, SendScratch, len, true);
        }

        internal static bool SendClientActionPose(ClientActionPosePacket pkt)
        {
            int len = SmoothProtocol.WriteClientActionPose(SendScratch, pkt);
            return SendToHost(SendScratch, len, true);
        }

        /// <summary>
        /// Peeks the next byte from OC2's BitStreamReader without mutating reader state.
        /// Only consumes the frame if it begins with CustomMessageType (0xD9) and Magic ("OCSC").
        /// </summary>
        internal static bool TryInterceptCustomMessage(
            BitStreamReader reader,
            int gameMessageSize,
            out byte[] packetBuffer,
            out int packetLength)
        {
            packetBuffer = null;
            packetLength = 0;

            if (reader == null || gameMessageSize < SmoothProtocol.HeaderSize || gameMessageSize > SmoothProtocol.MaxPacketSize)
            {
                return false;
            }

            if (!TryPeekFirstByte(reader, out byte firstByte))
            {
                return false;
            }

            if (firstByte != SmoothProtocol.CustomMessageType)
            {
                return false;
            }

            // Peek magic bytes too before mutating reader state, just in case another mod reuses byte 0xD9.
            if (!PeekMatchesMagic(reader))
            {
                return false;
            }

            for (int i = 0; i < gameMessageSize; i++)
            {
                RecvScratch[i] = reader.ReadByte(8);
            }

            if (!SmoothProtocol.HasValidHeader(RecvScratch, 0, gameMessageSize))
            {
                return false;
            }

            packetBuffer = RecvScratch;
            packetLength = gameMessageSize;
            return true;
        }

        private static bool TryPeekFirstByte(BitStreamReader reader, out byte value)
        {
            value = 0;
            if (ReaderByteArrayField == null || ReaderByteIndexField == null ||
                ReaderPartialByteField == null || ReaderPartialBitsField == null ||
                ReaderRemainingBitsField == null)
            {
                return false;
            }

            uint remainingBits = (uint)ReaderRemainingBitsField.GetValue(reader);
            if (remainingBits < (uint)(SmoothProtocol.HeaderSize * 8))
            {
                return false;
            }

            int partialBits = (int)ReaderPartialBitsField.GetValue(reader);
            if (partialBits == 8)
            {
                value = (byte)ReaderPartialByteField.GetValue(reader);
                return true;
            }

            if (partialBits == 0)
            {
                byte[] arr = ReaderByteArrayField.GetValue(reader) as byte[];
                int idx = (int)ReaderByteIndexField.GetValue(reader);
                if (arr != null && idx >= 0 && idx < arr.Length)
                {
                    value = arr[idx];
                    return true;
                }
            }

            return false;
        }

        private static bool PeekMatchesMagic(BitStreamReader reader)
        {
            int partialBits = (int)ReaderPartialBitsField.GetValue(reader);
            byte[] arr = ReaderByteArrayField.GetValue(reader) as byte[];
            int idx = (int)ReaderByteIndexField.GetValue(reader);
            if (arr == null)
            {
                return false;
            }

            int magicStart = (partialBits == 8) ? idx : (idx + 1);
            if (magicStart < 0 || magicStart + 4 > arr.Length)
            {
                return false;
            }

            uint magic = (uint)(arr[magicStart]
                | (arr[magicStart + 1] << 8)
                | (arr[magicStart + 2] << 16)
                | (arr[magicStart + 3] << 24));
            return magic == SmoothProtocol.Magic;
        }
    }
}
