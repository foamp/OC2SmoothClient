using System;

namespace OC2SmoothClient.Core
{
    /// <summary>
    /// Host-side continuous render-rate smooth tracker for remote smooth-synced client chefs.
    /// Eliminates BOTH:
    ///   - v3.0 stutter (snapping to stale 30Hz points and freezing between packets), AND
    ///   - v4.0 stuck-in-place bug (setting rb.velocity while OC2's ApplyGroundMovement pinned rb via MovePosition).
    /// Runs every render frame (60Hz/144Hz/240Hz) using bounded dead-reckoning + frame-rate-independent
    /// exponential damping so the remote chef glides as smoothly as a local player while staying within ~5-15cm.
    /// </summary>
    public sealed class HostSmoothMotor
    {
        public const float MaxExtrapolationSeconds = 0.05f;
        public const float StationarySpeedThresholdSq = 0.0025f;
        public const float PositionSharpness = 28.0f;
        public const float RotationSharpness = 26.0f;
        public const float TeleportThresholdMeters = 3.5f;
        public const float SnapDeadzoneMeters = 0.004f;

        private bool _hasSample;
        private Vec3 _samplePos;
        private Vec3 _sampleVel;
        private Quat _sampleRot;
        private double _sampleReceivedAt;
        private bool _wasDashing;

        public bool HasSample { get { return _hasSample; } }
        public double LastSampleTime { get { return _sampleReceivedAt; } }
        public Vec3 LatestSamplePos { get { return _samplePos; } }
        public Vec3 LatestSampleVel { get { return _sampleVel; } }
        public Quat LatestSampleRot { get { return _sampleRot; } }

        public void Reset()
        {
            _hasSample = false;
            _samplePos = Vec3.Zero;
            _sampleVel = Vec3.Zero;
            _sampleRot = Quat.Identity;
            _sampleReceivedAt = 0.0;
            _wasDashing = false;
        }

        /// <summary>
        /// Feeds a validated client state sample into the tracker.
        /// Returns true on rising edge of isDashing so Host can trigger StartDash VFX/SFX once cleanly.
        /// </summary>
        public bool IngestSample(Vec3 worldPos, Vec3 velocity, Quat rotation, bool isDashing, double now)
        {
            bool dashRisingEdge = isDashing && !_wasDashing;
            _wasDashing = isDashing;

            _samplePos = worldPos;
            _sampleVel = velocity;
            _sampleRot = rotation.Normalized();
            _sampleReceivedAt = now;
            _hasSample = true;
            return dashRisingEdge;
        }

        public void SyncAfterActionAlign(Vec3 worldPos, Vec3 velocity, Quat rotation, double now)
        {
            _samplePos = worldPos;
            _sampleVel = velocity;
            _sampleRot = rotation.Normalized();
            _sampleReceivedAt = now;
            _hasSample = true;
        }

        public bool IsStale(double now, double timeoutSeconds = 0.35)
        {
            return !_hasSample || (now - _sampleReceivedAt > timeoutSeconds);
        }

        /// <summary>
        /// Evaluates the bounded dead-reckoned target position at timestamp `now`.
        /// Zero overshoot when the client is stationary.
        /// </summary>
        public Vec3 EvaluateTargetPosition(double now)
        {
            if (!_hasSample)
            {
                return Vec3.Zero;
            }

            float velSq = _sampleVel.X * _sampleVel.X + _sampleVel.Y * _sampleVel.Y + _sampleVel.Z * _sampleVel.Z;
            if (velSq < StationarySpeedThresholdSq)
            {
                return _samplePos;
            }

            double dt = now - _sampleReceivedAt;
            if (dt < 0.0) dt = 0.0;
            if (dt > MaxExtrapolationSeconds) dt = MaxExtrapolationSeconds;

            return new Vec3(
                _samplePos.X + _sampleVel.X * (float)dt,
                _samplePos.Y + _sampleVel.Y * (float)(dt * 0.5),
                _samplePos.Z + _sampleVel.Z * (float)dt);
        }

        /// <summary>
        /// Computes the smooth next world position for the current render frame (60Hz/144Hz/240Hz).
        /// </summary>
        public Vec3 ComputeRenderStep(Vec3 currentPos, double now, float deltaTime, out bool teleported)
        {
            teleported = false;
            if (!_hasSample)
            {
                return currentPos;
            }

            Vec3 target = EvaluateTargetPosition(now);
            Vec3 err = target - currentPos;
            float dist = err.Magnitude();

            if (dist >= TeleportThresholdMeters)
            {
                teleported = true;
                return target;
            }

            if (dist <= SnapDeadzoneMeters)
            {
                return target;
            }

            float alpha = ComputePositionBlendFactor(deltaTime);
            return new Vec3(
                currentPos.X + err.X * alpha,
                currentPos.Y + err.Y * alpha,
                currentPos.Z + err.Z * alpha);
        }

        public static float ComputePositionBlendFactor(float deltaTime)
        {
            if (deltaTime <= 0f) return 0f;
            float t = 1f - (float)Math.Exp(-PositionSharpness * deltaTime);
            return t > 1f ? 1f : t;
        }

        public static float ComputeRotationBlendFactor(float deltaTime)
        {
            if (deltaTime <= 0f) return 0f;
            float t = 1f - (float)Math.Exp(-RotationSharpness * deltaTime);
            return t > 1f ? 1f : t;
        }
    }
}
