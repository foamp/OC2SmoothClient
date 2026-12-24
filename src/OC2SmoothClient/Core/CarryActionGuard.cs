using System;

namespace OC2SmoothClient.Core
{
    /// <summary>
    /// Prevents accidental double-tap pickup-then-immediate-drop on high-latency clients
    /// while a PickUp/Place/Take ChefEvent is in flight awaiting host ChefCarryMessage confirmation.
    /// Immediately releases as soon as the host confirmation arrives (0ms extra delay).
    /// </summary>
    public sealed class CarryActionGuard
    {
        private bool _hasPending;
        private byte _pendingEventType;
        private double _expiresAt;

        public bool IsPending(double now)
        {
            if (!_hasPending) return false;
            if (now >= _expiresAt)
            {
                _hasPending = false;
                return false;
            }
            return true;
        }

        public byte PendingEventType
        {
            get { return _pendingEventType; }
        }

        public void BeginPending(byte chefEventType, double now, double estimatedRttSeconds)
        {
            double window = Math.Max(0.08, Math.Min(0.32, estimatedRttSeconds + 0.06));
            _hasPending = true;
            _pendingEventType = chefEventType;
            _expiresAt = now + window;
        }

        public void ConfirmFromHost()
        {
            _hasPending = false;
        }

        public void Reset()
        {
            _hasPending = false;
            _pendingEventType = 0;
            _expiresAt = 0.0;
        }

        public bool ShouldSuppressDuplicate(byte candidateEventType, double now)
        {
            // Only guard PickUp (0), Place (1), Take (2)
            if (candidateEventType > 2)
            {
                return false;
            }
            if (!IsPending(now))
            {
                return false;
            }
            // Only suppress SAME-direction rapid double-taps (PickUp->PickUp or Place/Drop->Place/Drop).
            // Never swallow opposite-direction combos (PickUp->Place/Drop or Place/Drop->PickUp)!
            bool pendingIsPickup = (_pendingEventType == 0);
            bool candidateIsPickup = (candidateEventType == 0);
            return pendingIsPickup == candidateIsPickup;
        }
    }

    public struct TrajectorySample
    {
        public double Time;
        public Vec3 Position;
    }

    /// <summary>
    /// Compact 16-slot ring buffer storing recent world positions of a flying throwable item
    /// for host-side lag-compensated catching.
    /// </summary>
    public sealed class FlyingItemHistory
    {
        private const int Capacity = 16;
        private readonly TrajectorySample[] _samples = new TrajectorySample[Capacity];
        private int _count;
        private int _head;

        public int Count
        {
            get { return _count; }
        }

        public void Clear()
        {
            _count = 0;
            _head = 0;
        }

        public void Record(double time, Vec3 position)
        {
            if (!position.IsFinite()) return;
            _samples[_head] = new TrajectorySample { Time = time, Position = position };
            _head = (_head + 1) % Capacity;
            if (_count < Capacity) _count++;
        }

        /// <summary>
        /// Interpolates the item's historical position at targetTime.
        /// Returns false if history is empty or targetTime is too far outside recorded window.
        /// </summary>
        public bool TrySampleAt(double targetTime, out Vec3 result)
        {
            result = Vec3.Zero;
            if (_count == 0)
            {
                return false;
            }

            int oldestIdx = (_head - _count + Capacity) % Capacity;
            TrajectorySample oldest = _samples[oldestIdx];
            int newestIdx = (_head - 1 + Capacity) % Capacity;
            TrajectorySample newest = _samples[newestIdx];

            if (targetTime <= oldest.Time)
            {
                // Allow tiny 60ms clamp past oldest sample
                if (oldest.Time - targetTime > 0.06)
                {
                    return false;
                }
                result = oldest.Position;
                return true;
            }

            if (targetTime >= newest.Time)
            {
                result = newest.Position;
                return true;
            }

            for (int i = 0; i < _count - 1; i++)
            {
                int idxA = (oldestIdx + i) % Capacity;
                int idxB = (oldestIdx + i + 1) % Capacity;
                TrajectorySample a = _samples[idxA];
                TrajectorySample b = _samples[idxB];
                if (targetTime >= a.Time && targetTime <= b.Time)
                {
                    double span = b.Time - a.Time;
                    if (span <= 0.00001)
                    {
                        result = b.Position;
                        return true;
                    }
                    float t = (float)((targetTime - a.Time) / span);
                    result = new Vec3(
                        a.Position.X + (b.Position.X - a.Position.X) * t,
                        a.Position.Y + (b.Position.Y - a.Position.Y) * t,
                        a.Position.Z + (b.Position.Z - a.Position.Z) * t);
                    return true;
                }
            }

            result = newest.Position;
            return true;
        }

        public static bool IsWithinCatchEnvelope(Vec3 chefPos, Vec3 chefForwardXZ, Vec3 itemPos, float maxRadius, float maxVerticalGap, float minForwardDot)
        {
            if (!chefPos.IsFinite() || !itemPos.IsFinite()) return false;
            float dy = Math.Abs(itemPos.Y - chefPos.Y);
            if (dy > maxVerticalGap) return false;

            float dx = itemPos.X - chefPos.X;
            float dz = itemPos.Z - chefPos.Z;
            float horizSq = dx * dx + dz * dz;
            if (horizSq > maxRadius * maxRadius) return false;

            // Very close items right on top of the chef can always be caught
            if (horizSq < 0.20f) return true;

            float fLen = (float)Math.Sqrt(chefForwardXZ.X * chefForwardXZ.X + chefForwardXZ.Z * chefForwardXZ.Z);
            if (fLen <= 0.0001f) return true;

            float hLen = (float)Math.Sqrt(horizSq);
            float dot = (dx * chefForwardXZ.X + dz * chefForwardXZ.Z) / (hLen * fLen);
            return dot >= minForwardDot;
        }
    }

    /// <summary>
    /// Computes tightened BasicLerp interpolation duration when host broadcasts at high tick rates (30-50Hz),
    /// eliminating vanilla's hardcoded +100ms interpolation buffer and sluggish 0.01 convergence weight.
    /// </summary>
    public static class AdaptiveLerpMath
    {
        public static float ComputeNextLerpTime(float currentLerpTime, float measuredIntervalSec, float extraBufferSec)
        {
            float clampedInterval = Math.Max(0.015f, Math.Min(0.15f, measuredIntervalSec));
            float clampedBuffer = Math.Max(0.01f, Math.Min(0.08f, extraBufferSec));
            float target = Math.Max(0.03f, Math.Min(0.16f, clampedInterval + clampedBuffer));
            if (currentLerpTime <= 0.001f || currentLerpTime > 0.35f)
            {
                return target;
            }
            return currentLerpTime + (target - currentLerpTime) * 0.25f;
        }
    }
}
