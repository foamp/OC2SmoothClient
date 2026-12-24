using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Team17.Online;
using Team17.Online.Multiplayer.Connection;
using UnityEngine;

namespace OC2SmoothClient.Net
{
    /// <summary>
    /// Optional artificial one-way outbound latency injector for reproducible local/LAN self-testing.
    /// Completely bypassed (zero allocation) when SimulatedLatencyMs == 0.
    /// </summary>
    internal static class LatencySimulator
    {
        private struct DelayedPacket
        {
            public IOnlineMultiplayerSessionCoordinator Coordinator;
            public IOnlineMultiplayerSessionUserId Target;
            public byte[] Data;
            public int Size;
            public bool Reliable;
            public double SendAt;
        }

        private static readonly FieldInfo CoordinatorField =
            AccessTools.Field(typeof(RemoteConnection), "m_OnlineMultiplayerSessionCoordinator");

        private static readonly FieldInfo RemoteUserField =
            AccessTools.Field(typeof(RemoteConnection), "m_RemoteUserId");

        private static readonly Queue<DelayedPacket> ReliableQueue = new Queue<DelayedPacket>();
        private static readonly Queue<DelayedPacket> UnreliableQueue = new Queue<DelayedPacket>();

        internal static bool IsActive
        {
            get { return Plugin.ConfigSimulatedLatencyMs != null && Plugin.ConfigSimulatedLatencyMs.Value > 0; }
        }

        internal static int CurrentDelayMs
        {
            get { return Plugin.ConfigSimulatedLatencyMs != null ? Plugin.ConfigSimulatedLatencyMs.Value : 0; }
        }

        internal static bool TryEnqueue(RemoteConnection conn, byte[] data, int size, bool bReliable)
        {
            if (!IsActive || conn == null || data == null || size <= 0)
            {
                return false;
            }

            if (CoordinatorField == null || RemoteUserField == null)
            {
                return false;
            }

            IOnlineMultiplayerSessionCoordinator coord = CoordinatorField.GetValue(conn) as IOnlineMultiplayerSessionCoordinator;
            IOnlineMultiplayerSessionUserId target = RemoteUserField.GetValue(conn) as IOnlineMultiplayerSessionUserId;
            if (coord == null || target == null)
            {
                return false;
            }

            byte[] copy = new byte[size];
            Buffer.BlockCopy(data, 0, copy, 0, size);

            double delaySec = CurrentDelayMs / 1000.0;
            DelayedPacket pkt = new DelayedPacket
            {
                Coordinator = coord,
                Target = target,
                Data = copy,
                Size = size,
                Reliable = bReliable,
                SendAt = Time.realtimeSinceStartup + delaySec
            };

            if (bReliable)
            {
                ReliableQueue.Enqueue(pkt);
            }
            else
            {
                UnreliableQueue.Enqueue(pkt);
            }
            return true;
        }

        internal static void FlushDuePackets()
        {
            if (ReliableQueue.Count == 0 && UnreliableQueue.Count == 0)
            {
                return;
            }

            double now = Time.realtimeSinceStartup;
            DrainQueue(ReliableQueue, now);
            DrainQueue(UnreliableQueue, now);
        }

        internal static void Clear()
        {
            ReliableQueue.Clear();
            UnreliableQueue.Clear();
        }

        private static void DrainQueue(Queue<DelayedPacket> queue, double now)
        {
            while (queue.Count > 0)
            {
                DelayedPacket front = queue.Peek();
                if (front.SendAt > now)
                {
                    break;
                }
                queue.Dequeue();
                try
                {
                    if (front.Coordinator != null && front.Target != null)
                    {
                        front.Coordinator.SendData(front.Target, front.Data, front.Size, front.Reliable);
                    }
                }
                catch
                {
                    // Connection may have closed while packet was queued
                }
            }
        }
    }
}
