using System;

namespace OC2SmoothClient.Core
{
    public enum ValidationResult
    {
        Accepted = 0,
        IgnoredStaleOrMismatch = 1,
        RejectedInvalidData = 2,
        RejectedExcessiveDisplacement = 3
    }

    public struct MovementGuardConfig
    {
        public float MaxSpeedUnitsPerSec;
        public float BaseMarginUnits;
        public float HardTeleportLimitUnits;
        public float ActionPoseMaxGapUnits;
        public double ActionPoseTtlSeconds;

        public static MovementGuardConfig Default
        {
            get
            {
                return new MovementGuardConfig
                {
                    MaxSpeedUnitsPerSec = 26f,
                    BaseMarginUnits = 2.8f,
                    HardTeleportLimitUnits = 7.5f,
                    ActionPoseMaxGapUnits = 4.5f,
                    ActionPoseTtlSeconds = 0.40
                };
            }
        }
    }

    public struct PendingActionPose
    {
        public bool Valid;
        public double ReceivedAt;
        public ClientActionPosePacket Packet;
    }

    /// <summary>
    /// Host-side validation for client movement packets and transient action-pose alignment.
    /// </summary>
    public sealed class MovementValidator
    {
        private readonly MovementGuardConfig _config;
        private double _lastValidTime;
        private bool _hasLastValid;
        private PendingActionPose _pendingAction;

        public MovementValidator(MovementGuardConfig config)
        {
            _config = config;
        }

        public void Reset()
        {
            _hasLastValid = false;
            _lastValidTime = 0.0;
            _pendingAction = default(PendingActionPose);
        }

        public ValidationResult ValidateChefState(
            EpochStateMachine stateMachine,
            ClientChefStatePacket pkt,
            Vec3 currentHostWorldPos,
            Vec3 candidateWorldPos,
            bool parentChanged,
            double now)
        {
            if (!pkt.Position.IsFinite() || !pkt.Velocity.IsFinite() || !pkt.Rotation.IsValid() || !candidateWorldPos.IsFinite())
            {
                return ValidationResult.RejectedInvalidData;
            }

            if (stateMachine.IsHostAuthoritative(now))
            {
                return ValidationResult.IgnoredStaleOrMismatch;
            }

            if (!stateMachine.TryAcceptSequence(pkt.Epoch, pkt.Sequence))
            {
                return ValidationResult.IgnoredStaleOrMismatch;
            }

            float dist = Vec3.Distance(currentHostWorldPos, candidateWorldPos);

            double dt = _hasLastValid ? Math.Max(0.016, Math.Min(0.5, now - _lastValidTime)) : 0.25;
            float allowed = _config.BaseMarginUnits + (float)(_config.MaxSpeedUnitsPerSec * dt);
            if (parentChanged)
            {
                allowed += 2.5f;
            }

            if (dist > _config.HardTeleportLimitUnits && !parentChanged)
            {
                return ValidationResult.RejectedExcessiveDisplacement;
            }

            if (dist > allowed)
            {
                return ValidationResult.RejectedExcessiveDisplacement;
            }

            _lastValidTime = now;
            _hasLastValid = true;
            return ValidationResult.Accepted;
        }

        public bool StoreActionPose(EpochStateMachine stateMachine, ClientActionPosePacket pkt, double now)
        {
            if (!pkt.Position.IsFinite() || !pkt.Velocity.IsFinite() || !pkt.Rotation.IsValid())
            {
                return false;
            }
            if (stateMachine.IsHostAuthoritative(now))
            {
                return false;
            }
            if (pkt.Epoch != stateMachine.CurrentEpoch)
            {
                return false;
            }

            _pendingAction = new PendingActionPose
            {
                Valid = true,
                ReceivedAt = now,
                Packet = pkt
            };
            return true;
        }

        public bool TryConsumeActionPose(
            byte chefEventType,
            Vec3 currentHostWorldPos,
            Vec3 candidateWorldPos,
            double now,
            out ClientActionPosePacket pose)
        {
            pose = default(ClientActionPosePacket);
            if (!_pendingAction.Valid)
            {
                return false;
            }

            if (now - _pendingAction.ReceivedAt > _config.ActionPoseTtlSeconds)
            {
                _pendingAction.Valid = false;
                return false;
            }

            if (_pendingAction.Packet.ChefEventType != chefEventType)
            {
                return false;
            }

            if (!candidateWorldPos.IsFinite())
            {
                _pendingAction.Valid = false;
                return false;
            }

            float gap = Vec3.Distance(currentHostWorldPos, candidateWorldPos);
            _pendingAction.Valid = false;
            if (gap > _config.ActionPoseMaxGapUnits)
            {
                return false;
            }

            pose = _pendingAction.Packet;
            return true;
        }
    }
}
