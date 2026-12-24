using System;

namespace OC2SmoothClient.Core
{
    [Flags]
    public enum AuthorityLockFlags : ushort
    {
        None = 0,
        Respawn = 1 << 0,
        Cannon = 1 << 1,
        Teleportal = 1 << 2,
        Knockback = 1 << 3,
        SyncPaused = 1 << 4,
        LevelReset = 1 << 5
    }

    /// <summary>
    /// Tracks host vs. client movement authority for a single chef across forced displacements
    /// (respawn, cannon, teleportal, knockback, sync pause) using monotonic wrapping epochs.
    /// </summary>
    public sealed class EpochStateMachine
    {
        public ushort CurrentEpoch { get; private set; }
        public AuthorityLockFlags ActiveLocks { get; private set; }
        public double TimedLockUntil { get; private set; }
        public double GraceUntil { get; private set; }
        public uint LastAcceptedSequence { get; private set; }
        public bool HasAcceptedSequence { get; private set; }

        public EpochStateMachine(ushort initialEpoch = 1)
        {
            CurrentEpoch = initialEpoch;
        }

        public bool IsHostAuthoritative(double now)
        {
            return ActiveLocks != AuthorityLockFlags.None
                || now < TimedLockUntil
                || now < GraceUntil;
        }

        public bool IsClientAuthorityAllowed(double now)
        {
            return !IsHostAuthoritative(now);
        }

        public void Reset(ushort initialEpoch = 1)
        {
            CurrentEpoch = initialEpoch;
            ActiveLocks = AuthorityLockFlags.None;
            TimedLockUntil = 0.0;
            GraceUntil = 0.0;
            LastAcceptedSequence = 0;
            HasAcceptedSequence = false;
        }

        /// <summary>
        /// Host-side: acquires a persistent lock (e.g. entered cannon, started respawn, entered teleportal).
        /// Always bumps the epoch so in-flight client state packets from before the event are rejected.
        /// </summary>
        public ushort AcquireHostLock(AuthorityLockFlags flag)
        {
            ActiveLocks |= flag;
            return BumpEpoch();
        }

        /// <summary>
        /// Host-side: releases a persistent lock. When all persistent locks are clear, bumps epoch and starts a short grace window.
        /// </summary>
        public bool ReleaseHostLock(AuthorityLockFlags flag, double now, double graceSeconds, out ushort newEpoch)
        {
            ActiveLocks &= ~flag;
            if (ActiveLocks == AuthorityLockFlags.None)
            {
                GraceUntil = Math.Max(GraceUntil, now + Math.Max(0.0, graceSeconds));
                newEpoch = BumpEpoch();
                return true;
            }
            newEpoch = CurrentEpoch;
            return false;
        }

        /// <summary>
        /// Host-side: applies a short timed host-authority window (e.g. knockback or sanity rejection).
        /// </summary>
        public ushort ApplyTimedHostLock(double now, double durationSeconds)
        {
            TimedLockUntil = Math.Max(TimedLockUntil, now + Math.Max(0.0, durationSeconds));
            return BumpEpoch();
        }

        /// <summary>
        /// Client-side: processes an authoritative HostEpochSync packet.
        /// Returns true if the packet is newer or equal and updated state.
        /// </summary>
        public bool ApplyHostEpochSync(ushort epoch, bool lockHostAuthority, EpochSyncReason reason, double now, double resumeGraceSeconds)
        {
            if (!IsNewerOrEqualEpoch(epoch, CurrentEpoch))
            {
                return false;
            }

            CurrentEpoch = epoch;
            HasAcceptedSequence = false;

            AuthorityLockFlags flag = ReasonToLockFlag(reason);
            if (lockHostAuthority)
            {
                if (flag != AuthorityLockFlags.None)
                {
                    ActiveLocks |= flag;
                }
                else
                {
                    TimedLockUntil = Math.Max(TimedLockUntil, now + Math.Max(0.1, resumeGraceSeconds));
                }
            }
            else
            {
                if (flag != AuthorityLockFlags.None)
                {
                    ActiveLocks &= ~flag;
                }
                else
                {
                    ActiveLocks = AuthorityLockFlags.None;
                }
                TimedLockUntil = 0.0;
                GraceUntil = Math.Max(GraceUntil, now + Math.Max(0.0, resumeGraceSeconds));
            }

            return true;
        }

        /// <summary>
        /// Client-side local lock (e.g. local Pause() or ClientCannonPlayerHandler.Load() before host packet arrives).
        /// </summary>
        public void SetLocalLock(AuthorityLockFlags flag, bool locked, double now, double releaseGraceSeconds)
        {
            if (locked)
            {
                ActiveLocks |= flag;
            }
            else
            {
                ActiveLocks &= ~flag;
                if (ActiveLocks == AuthorityLockFlags.None && releaseGraceSeconds > 0.0)
                {
                    GraceUntil = Math.Max(GraceUntil, now + releaseGraceSeconds);
                }
            }
        }

        public bool TryAcceptSequence(ushort packetEpoch, uint sequence)
        {
            if (packetEpoch != CurrentEpoch)
            {
                return false;
            }
            if (HasAcceptedSequence && !IsNewerSequence(sequence, LastAcceptedSequence))
            {
                return false;
            }
            LastAcceptedSequence = sequence;
            HasAcceptedSequence = true;
            return true;
        }

        private ushort BumpEpoch()
        {
            CurrentEpoch = (ushort)(CurrentEpoch + 1);
            if (CurrentEpoch == 0)
            {
                CurrentEpoch = 1;
            }
            HasAcceptedSequence = false;
            return CurrentEpoch;
        }

        public static bool IsNewerEpoch(ushort candidate, ushort current)
        {
            if (candidate == current) return false;
            ushort diff = (ushort)(candidate - current);
            return diff < 32768;
        }

        public static bool IsNewerOrEqualEpoch(ushort candidate, ushort current)
        {
            return candidate == current || IsNewerEpoch(candidate, current);
        }

        public static bool IsNewerSequence(uint candidate, uint current)
        {
            if (candidate == current) return false;
            uint diff = candidate - current;
            return diff < 0x80000000u;
        }

        public static AuthorityLockFlags ReasonToLockFlag(EpochSyncReason reason)
        {
            switch (reason)
            {
                case EpochSyncReason.Respawn: return AuthorityLockFlags.Respawn;
                case EpochSyncReason.Cannon: return AuthorityLockFlags.Cannon;
                case EpochSyncReason.Teleportal: return AuthorityLockFlags.Teleportal;
                case EpochSyncReason.Knockback: return AuthorityLockFlags.Knockback;
                case EpochSyncReason.SyncPaused: return AuthorityLockFlags.SyncPaused;
                case EpochSyncReason.LevelReset: return AuthorityLockFlags.LevelReset;
                default: return AuthorityLockFlags.None;
            }
        }
    }
}
