using System.Text;
using UnityEngine;

namespace OC2SmoothClient.Runtime
{
    /// <summary>
    /// Live per-second telemetry counters for verifying anti-rubber-banding, 5x host tick upgrade,
    /// urgent action flushes, and diagnosing drop reasons in real time.
    /// </summary>
    internal static class SmoothTelemetry
    {
        private static int _accClientSmoothTicks;
        private static int _accClientVanillaTicks;
        private static int _accClientStatesSent;
        private static int _accClientLocalRecvSkipped;
        private static int _accHostStatesRecv;
        private static int _accHostStatesAccepted;

        internal static int ClientSmoothTicksPerSec { get; private set; }
        internal static int ClientVanillaTicksPerSec { get; private set; }
        internal static int ClientStatesSentPerSec { get; private set; }
        internal static int ClientLocalRecvSkippedPerSec { get; private set; }
        internal static int HostStatesRecvPerSec { get; private set; }
        internal static int HostStatesAcceptedPerSec { get; private set; }

        internal static int VanillaTeleportCount { get; private set; }
        internal static int SmoothSnapCount { get; private set; }
        internal static int ClientBurstEmits { get; private set; }
        internal static int ClientActionPosesSent { get; private set; }
        internal static int ClientCarryGuardBlocked { get; private set; }
        internal static int ClientPredStarted { get; private set; }
        internal static int ClientPredConfirmed { get; private set; }
        internal static int ClientPredRolledBack { get; private set; }
        internal static int ClientBufferedCombos { get; private set; }
        internal static int HostActionPosesApplied { get; private set; }
        internal static int HostLagCompCatches { get; private set; }
        internal static int HostUrgentFlushes { get; private set; }
        internal static int HostWallClamps { get; private set; }
        internal static int HostDropNotSmoothClient { get; private set; }
        internal static int HostDropOwnerMismatch { get; private set; }
        internal static int HostDropEpochOrSeq { get; private set; }
        internal static int HostDropSanityReject { get; private set; }
        internal static int HostDropPausedOrLock { get; private set; }

        internal static string LastClientSkipReason { get; private set; }
        internal static float LastServerDriftMeters { get; private set; }
        internal static float LastHostGapMeters { get; private set; }
        internal static float MaxHostGapMeters { get; private set; }

        internal static bool SuppressTeleportCounting;

        private static float _nextSnapshotTime;
        private static float _nextLogSummaryTime;

        static SmoothTelemetry()
        {
            LastClientSkipReason = "None";
        }

        internal static void ResetLevelCounters()
        {
            VanillaTeleportCount = 0;
            SmoothSnapCount = 0;
            ClientBurstEmits = 0;
            ClientActionPosesSent = 0;
            ClientCarryGuardBlocked = 0;
            ClientPredStarted = 0;
            ClientPredConfirmed = 0;
            ClientPredRolledBack = 0;
            ClientBufferedCombos = 0;
            HostActionPosesApplied = 0;
            HostLagCompCatches = 0;
            HostUrgentFlushes = 0;
            HostWallClamps = 0;
            HostDropNotSmoothClient = 0;
            HostDropOwnerMismatch = 0;
            HostDropEpochOrSeq = 0;
            HostDropSanityReject = 0;
            HostDropPausedOrLock = 0;
            LastServerDriftMeters = 0f;
            LastHostGapMeters = 0f;
            MaxHostGapMeters = 0f;
            LastClientSkipReason = "None";
        }

        internal static void RecordClientSmoothTick() { _accClientSmoothTicks++; LastClientSkipReason = "Active"; }
        internal static void RecordClientVanillaTick(string reason) { _accClientVanillaTicks++; LastClientSkipReason = reason; }
        internal static void RecordClientStateSent(bool isBurst) { _accClientStatesSent++; if (isBurst) ClientBurstEmits++; }
        internal static void RecordClientLocalRecvSkipped(float driftMeters) { _accClientLocalRecvSkipped++; LastServerDriftMeters = driftMeters; }
        internal static void RecordClientServerDrift(float driftMeters) { LastServerDriftMeters = driftMeters; }
        internal static void RecordClientActionPoseSent() { ClientActionPosesSent++; }
        internal static void RecordClientCarryGuardBlocked() { ClientCarryGuardBlocked++; }
        internal static void RecordClientPredictionStarted() { ClientPredStarted++; }
        internal static void RecordClientPredictionConfirmed() { ClientPredConfirmed++; }
        internal static void RecordClientPredictionRolledBack() { ClientPredRolledBack++; }
        internal static void RecordClientBufferedCombo() { ClientBufferedCombos++; }
        internal static void RecordVanillaTeleport() { if (!SuppressTeleportCounting) VanillaTeleportCount++; }
        internal static void RecordSmoothSnap() { SmoothSnapCount++; }

        internal static void RecordHostStateRecv() { _accHostStatesRecv++; }
        internal static void RecordHostStateAccepted(float gapMeters)
        {
            _accHostStatesAccepted++;
            LastHostGapMeters = gapMeters;
            if (gapMeters > MaxHostGapMeters) MaxHostGapMeters = gapMeters;
        }
        internal static void RecordHostActionAligned() { HostActionPosesApplied++; }
        internal static void RecordHostLagCompCatch() { HostLagCompCatches++; }
        internal static void RecordHostUrgentFlush() { HostUrgentFlushes++; }
        internal static void RecordHostWallClamp() { HostWallClamps++; }
        internal static void RecordHostDropNotSmoothClient() { HostDropNotSmoothClient++; }
        internal static void RecordHostDropOwnerMismatch() { HostDropOwnerMismatch++; }
        internal static void RecordHostDropEpochOrSeq() { HostDropEpochOrSeq++; }
        internal static void RecordHostDropSanityReject() { HostDropSanityReject++; }
        internal static void RecordHostDropPausedOrLock() { HostDropPausedOrLock++; }

        internal static void Tick()
        {
            float now = Time.realtimeSinceStartup;
            if (now >= _nextSnapshotTime)
            {
                _nextSnapshotTime = now + 1.0f;
                ClientSmoothTicksPerSec = _accClientSmoothTicks;
                ClientVanillaTicksPerSec = _accClientVanillaTicks;
                ClientStatesSentPerSec = _accClientStatesSent;
                ClientLocalRecvSkippedPerSec = _accClientLocalRecvSkipped;
                HostStatesRecvPerSec = _accHostStatesRecv;
                HostStatesAcceptedPerSec = _accHostStatesAccepted;

                _accClientSmoothTicks = 0;
                _accClientVanillaTicks = 0;
                _accClientStatesSent = 0;
                _accClientLocalRecvSkipped = 0;
                _accHostStatesRecv = 0;
                _accHostStatesAccepted = 0;
            }

            if (now >= _nextLogSummaryTime)
            {
                _nextLogSummaryTime = now + 5.0f;
                bool shouldLog = (Plugin.ConfigDebugLogging != null && Plugin.ConfigDebugLogging.Value)
                    || (Plugin.ConfigShowDebugOverlay != null && Plugin.ConfigShowDebugOverlay.Value);
                if (shouldLog && (ClientSmoothTicksPerSec > 0 || ClientVanillaTicksPerSec > 0 || HostStatesRecvPerSec > 0))
                {
                    Plugin.Log.LogInfo(BuildCompactLogLine());
                }
            }
        }

        internal static string BuildCompactLogLine()
        {
            return string.Format(
                "[Telemetry] v{0} En={1} Host={2} HS={3} | Client: smooth={4}/s van={5}/s sent={6}/s(burst={7}) st={8} vanTP={9} drift={10:F2}m act={11} | Host: cli={12} tickUp={13} recv={14}/s acc={15}/s drop(nc={16},ow={17},ep={18},sn={19},lk={20}) act={21} urg={22} wall={23} gap={24:F2}m(max {25:F2}m) | SimLag={26}ms",
                Plugin.PluginVersion,
                SmoothSessionManager.IsEnabled,
                SmoothSessionManager.IsHostSession,
                SmoothSessionManager.IsClientHandshakeComplete,
                ClientSmoothTicksPerSec,
                ClientVanillaTicksPerSec,
                ClientStatesSentPerSec,
                ClientBurstEmits,
                LastClientSkipReason,
                VanillaTeleportCount,
                LastServerDriftMeters,
                ClientActionPosesSent,
                SmoothSessionManager.SmoothClientCount,
                SmoothSessionManager.ShouldUpgradeHostTickRate(),
                HostStatesRecvPerSec,
                HostStatesAcceptedPerSec,
                HostDropNotSmoothClient,
                HostDropOwnerMismatch,
                HostDropEpochOrSeq,
                HostDropSanityReject,
                HostDropPausedOrLock,
                HostActionPosesApplied,
                HostUrgentFlushes,
                HostWallClamps,
                LastHostGapMeters,
                MaxHostGapMeters,
                Net.LatencySimulator.CurrentDelayMs);
        }

        internal static string BuildOverlayText()
        {
            StringBuilder sb = new StringBuilder(384);
            string role = SmoothSessionManager.IsHostSession ? "HOST" : (Net.SmoothTransport.HasRemoteServerConnection() ? "CLIENT" : "OFFLINE");
            sb.AppendFormat("OC2SmoothClient v{0} [{1}] | Enabled: {2} | SimLag: {3}ms\n",
                Plugin.PluginVersion,
                role,
                SmoothSessionManager.IsEnabled ? "ON" : "OFF",
                Net.LatencySimulator.CurrentDelayMs);

            if (!SmoothSessionManager.IsHostSession)
            {
                int rttMs = Mathf.RoundToInt(Net.SmoothTransport.GetClientOneWayLatencySeconds() * 2000f);
                sb.AppendFormat("Handshake: {0} | Status: {1} | RTT: ~{2}ms | FastLerp: {3}\n",
                    SmoothSessionManager.IsClientHandshakeComplete ? "OK" : "WAITING",
                    LastClientSkipReason,
                    rttMs,
                    SmoothSessionManager.IsClientFastLerpActive ? "ON" : "OFF");
                sb.AppendFormat("SmoothTicks: {0}/s | VanillaTicks: {1}/s | Sent: {2}/s (Burst: {3})\n",
                    ClientSmoothTicksPerSec, ClientVanillaTicksPerSec, ClientStatesSentPerSec, ClientBurstEmits);
                sb.AppendFormat("VanillaTP: {0} | Drift: {1:F2}m | CarryGuard: {2} | Combos: {3}\n",
                    VanillaTeleportCount, LastServerDriftMeters, ClientCarryGuardBlocked, ClientBufferedCombos);
                sb.AppendFormat("LocalPred -> ok:{0} rollback:{1} active:{2} (total:{3})",
                    ClientPredConfirmed, ClientPredRolledBack, ClientActionPredictor.ActivePredictionCount, ClientPredStarted);
            }
            else
            {
                int fastHz = Plugin.ConfigHostFastSyncHz != null ? Plugin.ConfigHostFastSyncHz.Value : 50;
                int entHz = Plugin.ConfigHostEntitySyncHz != null ? Plugin.ConfigHostEntitySyncHz.Value : 30;
                sb.AppendFormat("SmoothClients: {0} | HostTick: {1} ({2}Hz/{3}Hz) | Recv: {4}/s Acc: {5}/s\n",
                    SmoothSessionManager.SmoothClientCount,
                    SmoothSessionManager.ShouldUpgradeHostTickRate() ? "BOOST" : "10Hz",
                    fastHz,
                    entHz,
                    HostStatesRecvPerSec,
                    HostStatesAcceptedPerSec);
                sb.AppendFormat("Drops -> owner:{0} epoch:{1} sanity:{2} lock:{3} | WallGuard:{4}\n",
                    HostDropOwnerMismatch, HostDropEpochOrSeq, HostDropSanityReject, HostDropPausedOrLock, HostWallClamps);
                sb.AppendFormat("Gap: {0:F2}m(max {1:F2}m) | Act:{2} | Urgent:{3} | LagCatch:{4}",
                    LastHostGapMeters, MaxHostGapMeters, HostActionPosesApplied, HostUrgentFlushes, HostLagCompCatches);
            }
            return sb.ToString();
        }
    }
}
