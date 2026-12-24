using System;

namespace OC2SmoothClient.Core
{
    public enum EmitTrigger
    {
        None = 0,
        Periodic = 1,
        DashStart = 2,
        ParentChanged = 3,
        VelocityImpulse = 4
    }

    /// <summary>
    /// Decides when the client should emit a ClientChefState packet:
    /// rock-solid 50Hz fixed-tick cadence (with jitter tolerance so 0.0198s FixedUpdate frames
    /// never drop to 25-31Hz!) PLUS immediate zero-wait burst emissions on dash start,
    /// moving-platform parent transitions, or abrupt direction/stop impulses.
    /// </summary>
    public sealed class BurstEmitDetector
    {
        private const float MinBurstIntervalSeconds = 0.004f;
        private const float VelocityDeltaThreshold = 3.5f;
        // 85% period tolerance ensures 50Hz FixedUpdate (dt=0.020s) never misses a slot due to realtimeSinceStartup jitter
        private const float PeriodJitterTolerance = 0.85f;

        private bool _hasPrev;
        private bool _prevDashing;
        private uint _prevParentId;
        private Vec3 _prevVelocity;
        private float _lastEmitTime;

        public void Reset()
        {
            _hasPrev = false;
            _prevDashing = false;
            _prevParentId = 0;
            _prevVelocity = Vec3.Zero;
            _lastEmitTime = 0f;
        }

        public EmitTrigger Evaluate(float now, int sendRateHz, bool isDashing, uint parentId, Vec3 velocity)
        {
            int clampedHz = sendRateHz < 20 ? 20 : (sendRateHz > 60 ? 60 : sendRateHz);
            float period = (1f / clampedHz) * PeriodJitterTolerance;

            if (!_hasPrev)
            {
                Record(now, isDashing, parentId, velocity);
                return EmitTrigger.Periodic;
            }

            float elapsed = now - _lastEmitTime;
            EmitTrigger trigger = EmitTrigger.None;

            if (elapsed >= MinBurstIntervalSeconds)
            {
                if (isDashing && !_prevDashing)
                {
                    trigger = EmitTrigger.DashStart;
                }
                else if (parentId != _prevParentId)
                {
                    trigger = EmitTrigger.ParentChanged;
                }
                else if ((velocity - _prevVelocity).Magnitude() >= VelocityDeltaThreshold)
                {
                    trigger = EmitTrigger.VelocityImpulse;
                }
            }

            if (trigger == EmitTrigger.None && elapsed >= period)
            {
                trigger = EmitTrigger.Periodic;
            }

            if (trigger != EmitTrigger.None)
            {
                Record(now, isDashing, parentId, velocity);
            }
            return trigger;
        }

        private void Record(float now, bool isDashing, uint parentId, Vec3 velocity)
        {
            _hasPrev = true;
            _prevDashing = isDashing;
            _prevParentId = parentId;
            _prevVelocity = velocity;
            _lastEmitTime = now;
        }
    }

    public static class SchedulerRateMath
    {
        public static float ClampFrameDelay(int hz, int minHz, int maxHz)
        {
            int clamped = hz < minHz ? minHz : (hz > maxHz ? maxHz : hz);
            return 1f / clamped;
        }

        public static float AdvanceTimerCapped(float currentTimer, float deltaTime, float frameDelay)
        {
            float next = currentTimer + Math.Max(0f, deltaTime);
            float cap = frameDelay * 2.5f;
            return next > cap ? cap : next;
        }
    }
}
