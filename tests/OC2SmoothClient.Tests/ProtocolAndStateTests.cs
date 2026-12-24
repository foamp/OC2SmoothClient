using System;
using OC2SmoothClient.Core;
using Xunit;

namespace OC2SmoothClient.Tests
{
    public class ProtocolAndStateTests
    {
        [Fact]
        public void ClientHello_RoundTrip_PreservesFieldsAndMagic()
        {
            byte[] buf = new byte[SmoothProtocol.MaxPacketSize];
            ClientHelloPacket input = new ClientHelloPacket
            {
                ProtocolVersion = SmoothProtocol.ProtocolVersion,
                ClientNonce = 0xCAFEBABEu
            };

            int len = SmoothProtocol.WriteClientHello(buf, input);
            Assert.Equal(SmoothProtocol.HeaderSize + 6, len);
            Assert.True(SmoothProtocol.HasValidHeader(buf, 0, len));
            Assert.True(SmoothProtocol.TryPeekKind(buf, 0, len, out SmoothPacketKind kind));
            Assert.Equal(SmoothPacketKind.ClientHello, kind);

            Assert.True(SmoothProtocol.TryReadClientHello(buf, 0, len, out ClientHelloPacket decoded));
            Assert.Equal(input.ProtocolVersion, decoded.ProtocolVersion);
            Assert.Equal(input.ClientNonce, decoded.ClientNonce);
        }

        [Fact]
        public void HostWelcome_RoundTrip_PreservesFields()
        {
            byte[] buf = new byte[SmoothProtocol.MaxPacketSize];
            HostWelcomePacket input = new HostWelcomePacket
            {
                ProtocolVersion = 1,
                ServerNonce = 0x12345678u,
                Flags = 1
            };

            int len = SmoothProtocol.WriteHostWelcome(buf, input);
            Assert.True(SmoothProtocol.TryReadHostWelcome(buf, 0, len, out HostWelcomePacket decoded));
            Assert.Equal(input.ProtocolVersion, decoded.ProtocolVersion);
            Assert.Equal(input.ServerNonce, decoded.ServerNonce);
            Assert.Equal(input.Flags, decoded.Flags);
        }

        [Fact]
        public void ClientChefState_RoundTrip_FitsUnderVanillaBatchLimit()
        {
            byte[] buf = new byte[SmoothProtocol.MaxPacketSize];
            ClientChefStatePacket input = new ClientChefStatePacket
            {
                ChefEntityId = 42,
                Sequence = 9001,
                Epoch = 7,
                Flags = ChefStateFlags.HasParent | ChefStateFlags.IsMoving | ChefStateFlags.IsDashing,
                ParentEntityId = 188,
                Position = new Vec3(1.25f, -0.5f, 3.75f),
                Velocity = new Vec3(4.5f, 0.0f, -2.25f),
                Rotation = new Quat(0f, 0.7071f, 0f, 0.7071f),
                ClientTime = 123.456f
            };

            int len = SmoothProtocol.WriteClientChefState(buf, input);
            Assert.True(len < 128, "Packet must stay well below OC2's 255-byte single message batch limit.");
            Assert.True(SmoothProtocol.TryReadClientChefState(buf, 0, len, out ClientChefStatePacket decoded));
            Assert.Equal(input.ChefEntityId, decoded.ChefEntityId);
            Assert.Equal(input.Sequence, decoded.Sequence);
            Assert.Equal(input.Epoch, decoded.Epoch);
            Assert.Equal(input.Flags, decoded.Flags);
            Assert.Equal(input.ParentEntityId, decoded.ParentEntityId);
            Assert.Equal(input.Position.X, decoded.Position.X, 4);
            Assert.Equal(input.Position.Y, decoded.Position.Y, 4);
            Assert.Equal(input.Position.Z, decoded.Position.Z, 4);
            Assert.Equal(input.Velocity.X, decoded.Velocity.X, 4);
            Assert.Equal(input.Rotation.W, decoded.Rotation.W, 4);
            Assert.Equal(input.ClientTime, decoded.ClientTime, 4);
        }

        [Fact]
        public void HostEpochSync_And_ClientActionPose_RoundTrip()
        {
            byte[] buf = new byte[SmoothProtocol.MaxPacketSize];

            HostEpochSyncPacket epochIn = new HostEpochSyncPacket
            {
                ChefEntityId = 19,
                Epoch = 12,
                Reason = EpochSyncReason.Cannon,
                LockHostAuthority = true,
                HasPosition = true,
                HasParent = true,
                ParentEntityId = 77,
                Position = new Vec3(9.5f, 2.0f, -4.25f)
            };
            int len1 = SmoothProtocol.WriteHostEpochSync(buf, epochIn);
            Assert.True(SmoothProtocol.TryReadHostEpochSync(buf, 0, len1, out HostEpochSyncPacket epochOut));
            Assert.Equal(epochIn.ChefEntityId, epochOut.ChefEntityId);
            Assert.Equal(epochIn.Epoch, epochOut.Epoch);
            Assert.Equal(epochIn.Reason, epochOut.Reason);
            Assert.True(epochOut.LockHostAuthority);
            Assert.True(epochOut.HasPosition);
            Assert.True(epochOut.HasParent);
            Assert.Equal(77u, epochOut.ParentEntityId);
            Assert.Equal(9.5f, epochOut.Position.X, 4);

            ClientActionPosePacket poseIn = new ClientActionPosePacket
            {
                ChefEntityId = 19,
                Epoch = 13,
                ChefEventType = 5, // Throw
                TargetEntityId = 305,
                HasParent = false,
                ParentEntityId = 0,
                Position = new Vec3(-2.5f, 0f, 6.25f),
                Rotation = new Quat(0f, 1f, 0f, 0f),
                Velocity = new Vec3(0f, 0f, 3.5f)
            };
            int len2 = SmoothProtocol.WriteClientActionPose(buf, poseIn);
            Assert.True(SmoothProtocol.TryReadClientActionPose(buf, 0, len2, out ClientActionPosePacket poseOut));
            Assert.Equal(poseIn.ChefEntityId, poseOut.ChefEntityId);
            Assert.Equal(poseIn.Epoch, poseOut.Epoch);
            Assert.Equal(poseIn.ChefEventType, poseOut.ChefEventType);
            Assert.Equal(poseIn.TargetEntityId, poseOut.TargetEntityId);
            Assert.Equal(poseIn.Position.Z, poseOut.Position.Z, 4);
            Assert.Equal(poseIn.Velocity.Z, poseOut.Velocity.Z, 4);
        }

        [Fact]
        public void InvalidMagicOrVanillaMessageType_IsRejectedCleanly()
        {
            byte[] vanillaPacket = new byte[] { 19, 0x4F, 0x43, 0x53, 0x43, 1, 0, 0, 0, 0, 0, 0 };
            Assert.False(SmoothProtocol.HasValidHeader(vanillaPacket, 0, vanillaPacket.Length));

            byte[] wrongMagic = new byte[] { SmoothProtocol.CustomMessageType, 0x01, 0x02, 0x03, 0x04, 1, 0, 0, 0, 0, 0, 0 };
            Assert.False(SmoothProtocol.HasValidHeader(wrongMagic, 0, wrongMagic.Length));
        }

        [Fact]
        public void EpochStateMachine_LocksAcrossCannonAndRespawn_AndRejectsStaleEpochs()
        {
            EpochStateMachine hostSm = new EpochStateMachine(1);
            EpochStateMachine clientSm = new EpochStateMachine(1);

            Assert.True(hostSm.IsClientAuthorityAllowed(10.0));
            Assert.True(clientSm.IsClientAuthorityAllowed(10.0));

            // Enter cannon on host -> epoch bumps to 2, host locks
            ushort lockEpoch = hostSm.AcquireHostLock(AuthorityLockFlags.Cannon);
            Assert.Equal((ushort)2, lockEpoch);
            Assert.True(hostSm.IsHostAuthoritative(10.1));

            // Stale client packet from epoch 1 is rejected
            Assert.False(hostSm.TryAcceptSequence(1, 50));

            // Client receives lock sync
            Assert.True(clientSm.ApplyHostEpochSync(lockEpoch, true, EpochSyncReason.Cannon, 10.15, 0.15));
            Assert.True(clientSm.IsHostAuthoritative(10.15));

            // Host exits cannon -> epoch bumps to 3 with 0.2s grace
            Assert.True(hostSm.ReleaseHostLock(AuthorityLockFlags.Cannon, 12.0, 0.2, out ushort unlockEpoch));
            Assert.Equal((ushort)3, unlockEpoch);
            Assert.True(hostSm.IsHostAuthoritative(12.1));
            Assert.True(hostSm.IsClientAuthorityAllowed(12.25));

            // Client receives unlock sync
            Assert.True(clientSm.ApplyHostEpochSync(unlockEpoch, false, EpochSyncReason.Cannon, 12.05, 0.15));
            Assert.True(clientSm.IsHostAuthoritative(12.1));
            Assert.True(clientSm.IsClientAuthorityAllowed(12.25));

            // Old epoch packet (epoch 2) is ignored on client
            Assert.False(clientSm.ApplyHostEpochSync(2, true, EpochSyncReason.Cannon, 12.3, 0.1));
            Assert.Equal((ushort)3, clientSm.CurrentEpoch);
        }

        [Fact]
        public void EpochStateMachine_HandlesWrapAround_AndOutOfOrderSequences()
        {
            EpochStateMachine sm = new EpochStateMachine(65535);
            ushort next = sm.AcquireHostLock(AuthorityLockFlags.Teleportal);
            Assert.Equal((ushort)1, next); // skips 0 cleanly

            Assert.True(EpochStateMachine.IsNewerEpoch(1, 65535));
            Assert.False(EpochStateMachine.IsNewerEpoch(65535, 1));

            Assert.True(sm.ReleaseHostLock(AuthorityLockFlags.Teleportal, 1.0, 0.0, out ushort unlocked));
            Assert.Equal((ushort)2, unlocked);

            Assert.True(sm.TryAcceptSequence(2, 10));
            Assert.False(sm.TryAcceptSequence(2, 9));  // out-of-order rejected
            Assert.False(sm.TryAcceptSequence(2, 10)); // duplicate rejected
            Assert.True(sm.TryAcceptSequence(2, 11));
        }

        [Fact]
        public void MovementValidator_AcceptsNormalMove_RejectsTeleportAndNaN()
        {
            EpochStateMachine sm = new EpochStateMachine(1);
            MovementValidator validator = new MovementValidator(MovementGuardConfig.Default);

            ClientChefStatePacket good = new ClientChefStatePacket
            {
                ChefEntityId = 10,
                Sequence = 1,
                Epoch = 1,
                Position = new Vec3(1.0f, 0f, 0f),
                Velocity = new Vec3(4.0f, 0f, 0f),
                Rotation = Quat.Identity
            };

            Assert.Equal(ValidationResult.Accepted,
                validator.ValidateChefState(sm, good, new Vec3(0f, 0f, 0f), new Vec3(1.0f, 0f, 0f), false, 1.0));

            // Excessive teleport (20m in 0.05s without parent change)
            ClientChefStatePacket teleport = good;
            teleport.Sequence = 2;
            teleport.Position = new Vec3(21.0f, 0f, 0f);
            Assert.Equal(ValidationResult.RejectedExcessiveDisplacement,
                validator.ValidateChefState(sm, teleport, new Vec3(1.0f, 0f, 0f), new Vec3(21.0f, 0f, 0f), false, 1.05));

            // NaN rejected
            ClientChefStatePacket nanPkt = good;
            nanPkt.Sequence = 3;
            nanPkt.Position = new Vec3(float.NaN, 0f, 0f);
            Assert.Equal(ValidationResult.RejectedInvalidData,
                validator.ValidateChefState(sm, nanPkt, new Vec3(1.0f, 0f, 0f), new Vec3(float.NaN, 0f, 0f), false, 1.1));
        }

        [Fact]
        public void MovementValidator_ActionPose_MatchesEventTypeAndExpiresAfterTtl()
        {
            EpochStateMachine sm = new EpochStateMachine(3);
            MovementValidator validator = new MovementValidator(MovementGuardConfig.Default);

            ClientActionPosePacket throwPose = new ClientActionPosePacket
            {
                ChefEntityId = 15,
                Epoch = 3,
                ChefEventType = 5, // Throw
                TargetEntityId = 99,
                Position = new Vec3(3.0f, 0f, 2.0f),
                Rotation = Quat.Identity,
                Velocity = Vec3.Zero
            };

            Assert.True(validator.StoreActionPose(sm, throwPose, 5.0));

            // Wrong event type does not consume
            Assert.False(validator.TryConsumeActionPose(1, new Vec3(2.5f, 0f, 2.0f), new Vec3(3.0f, 0f, 2.0f), 5.05, out _));

            // Matching event type within TTL and gap succeeds once
            Assert.True(validator.TryConsumeActionPose(5, new Vec3(2.5f, 0f, 2.0f), new Vec3(3.0f, 0f, 2.0f), 5.08, out ClientActionPosePacket consumed));
            Assert.Equal(99u, consumed.TargetEntityId);

            // Second consume fails (single-use)
            Assert.False(validator.TryConsumeActionPose(5, new Vec3(2.5f, 0f, 2.0f), new Vec3(3.0f, 0f, 2.0f), 5.09, out _));

            // Expired pose fails
            Assert.True(validator.StoreActionPose(sm, throwPose, 10.0));
            Assert.False(validator.TryConsumeActionPose(5, new Vec3(2.5f, 0f, 2.0f), new Vec3(3.0f, 0f, 2.0f), 11.0, out _));
        }

        [Fact]
        public void BurstEmitDetector_TriggersOnDashParentChangeVelocityAndRespectsAntiFlood()
        {
            BurstEmitDetector det = new BurstEmitDetector();

            // First sample always emits
            Assert.Equal(EmitTrigger.Periodic, det.Evaluate(1.000f, 50, false, 0, Vec3.Zero));

            // 2ms later (under 5ms anti-flood floor) -> suppressed even on dash
            Assert.Equal(EmitTrigger.None, det.Evaluate(1.002f, 50, true, 0, new Vec3(6f, 0f, 0f)));

            // 6ms later -> DashStart triggers immediately without waiting 20ms
            Assert.Equal(EmitTrigger.DashStart, det.Evaluate(1.006f, 50, true, 0, new Vec3(6f, 0f, 0f)));

            // 12ms later -> stepping onto moving platform triggers ParentChanged immediately
            Assert.Equal(EmitTrigger.ParentChanged, det.Evaluate(1.012f, 50, true, 42, new Vec3(6f, 0f, 0f)));

            // 18ms later -> abrupt reversal triggers VelocityImpulse immediately
            Assert.Equal(EmitTrigger.VelocityImpulse, det.Evaluate(1.018f, 50, false, 42, new Vec3(-2f, 0f, 0f)));

            // Steady motion waits for 20ms (50Hz) cadence
            Assert.Equal(EmitTrigger.None, det.Evaluate(1.030f, 50, false, 42, new Vec3(-2f, 0f, 0f)));
            Assert.Equal(EmitTrigger.Periodic, det.Evaluate(1.039f, 50, false, 42, new Vec3(-2f, 0f, 0f)));
        }

        [Fact]
        public void SchedulerRateMath_ClampsHzAndCapsTimerHitches()
        {
            Assert.Equal(1f / 50f, SchedulerRateMath.ClampFrameDelay(50, 15, 60), 5);
            Assert.Equal(1f / 15f, SchedulerRateMath.ClampFrameDelay(5, 15, 60), 5);
            Assert.Equal(1f / 60f, SchedulerRateMath.ClampFrameDelay(120, 15, 60), 5);

            // Huge 2-second frame hitch gets capped cleanly to 2.5 * frameDelay
            float delay = 0.02f;
            float capped = SchedulerRateMath.AdvanceTimerCapped(0f, 2.0f, delay);
            Assert.Equal(0.05f, capped, 5);
        }

        [Fact]
        public void EpochStateMachine_ConcurrentMultipleLocks_StaysLockedUntilAllReleased()
        {
            EpochStateMachine sm = new EpochStateMachine(1);

            ushort ep1 = sm.AcquireHostLock(AuthorityLockFlags.Cannon);
            ushort ep2 = sm.AcquireHostLock(AuthorityLockFlags.SyncPaused);
            Assert.True(EpochStateMachine.IsNewerEpoch(ep2, ep1));
            Assert.True(sm.IsHostAuthoritative(5.0));

            // Releasing only Cannon leaves SyncPaused active -> stays locked
            Assert.False(sm.ReleaseHostLock(AuthorityLockFlags.Cannon, 6.0, 0.1, out ushort stillEp));
            Assert.Equal(ep2, stillEp);
            Assert.True(sm.IsHostAuthoritative(6.5));

            // Releasing SyncPaused unlocks with grace window
            Assert.True(sm.ReleaseHostLock(AuthorityLockFlags.SyncPaused, 7.0, 0.15, out ushort finalEp));
            Assert.True(EpochStateMachine.IsNewerEpoch(finalEp, ep2));
            Assert.True(sm.IsHostAuthoritative(7.05));
            Assert.True(sm.IsClientAuthorityAllowed(7.20));
        }

        [Fact]
        public void Protocol_TruncatedBuffers_FailSafelyWithoutExceptions()
        {
            byte[] buf = new byte[SmoothProtocol.MaxPacketSize];
            int len = SmoothProtocol.WriteClientChefState(buf, new ClientChefStatePacket
            {
                ChefEntityId = 1,
                Sequence = 2,
                Epoch = 3,
                Position = new Vec3(1f, 2f, 3f),
                Velocity = Vec3.Zero,
                Rotation = Quat.Identity
            });

            for (int trunc = 0; trunc < len; trunc++)
            {
                Assert.False(SmoothProtocol.TryReadClientChefState(buf, 0, trunc, out _));
            }
            Assert.True(SmoothProtocol.TryReadClientChefState(buf, 0, len, out _));
        }

        [Fact]
        public void CarryActionGuard_SuppressesSameDirectionDoubleTapAllowsOppositeCombo()
        {
            CarryActionGuard guard = new CarryActionGuard();

            Assert.False(guard.ShouldSuppressDuplicate(0, 10.0)); // PickUp allowed
            guard.BeginPending(0, 10.0, 0.12); // ~120ms RTT -> 180ms window

            // Duplicate PickUp (0 -> 0) suppressed while in flight
            Assert.True(guard.ShouldSuppressDuplicate(0, 10.05));
            // Opposite-direction Place/Drop (0 -> 1 or 2) is NOT swallowed so rapid combos work!
            Assert.False(guard.ShouldSuppressDuplicate(1, 10.06));
            Assert.False(guard.ShouldSuppressDuplicate(2, 10.07));
            // Throw (5) & Interact (3) are NEVER blocked
            Assert.False(guard.ShouldSuppressDuplicate(5, 10.07));
            Assert.False(guard.ShouldSuppressDuplicate(3, 10.07));

            // Host confirmation releases immediately at 0ms extra wait
            guard.ConfirmFromHost();
            Assert.False(guard.ShouldSuppressDuplicate(0, 10.08));

            // Place/Drop pending suppresses duplicate Place/Drop (1 -> 1 or 2) until timeout, but allows PickUp (0)
            guard.BeginPending(1, 20.0, 0.10);
            Assert.True(guard.ShouldSuppressDuplicate(2, 20.10));
            Assert.False(guard.ShouldSuppressDuplicate(0, 20.10));
            Assert.False(guard.ShouldSuppressDuplicate(2, 20.25));
        }

        [Fact]
        public void FlyingItemHistory_InterpolatesRewoundPositionAndCatchEnvelope()
        {
            FlyingItemHistory hist = new FlyingItemHistory();
            hist.Record(1.00, new Vec3(0f, 1f, 0f));
            hist.Record(1.05, new Vec3(2f, 1f, 0f));
            hist.Record(1.10, new Vec3(4f, 1f, 0f));

            // Rewind 75ms back from 1.10 -> 1.025 => halfway between (0,1,0) and (2,1,0)
            Assert.True(hist.TrySampleAt(1.025, out Vec3 sampled));
            Assert.Equal(1.0f, sampled.X, 3);
            Assert.Equal(1.0f, sampled.Y, 3);

            // Within catch envelope in front of chef
            Assert.True(FlyingItemHistory.IsWithinCatchEnvelope(
                new Vec3(0.5f, 0.5f, 0f), new Vec3(1f, 0f, 0f), sampled, 1.3f, 1.45f, 0.15f));

            // Behind chef (outside forward arc, > 0.45m away)
            Assert.False(FlyingItemHistory.IsWithinCatchEnvelope(
                new Vec3(1.8f, 0.5f, 0f), new Vec3(1f, 0f, 0f), sampled, 1.3f, 1.45f, 0.15f));

            // Too far away
            Assert.False(FlyingItemHistory.IsWithinCatchEnvelope(
                new Vec3(10f, 0.5f, 0f), new Vec3(1f, 0f, 0f), sampled, 1.3f, 1.45f, 0.15f));
        }

        [Fact]
        public void AdaptiveLerpMath_CompressesVanilla100msBufferToFastTarget()
        {
            float lerpTime = 0.20f; // vanilla 10Hz + 100ms buffer
            for (int i = 0; i < 20; i++)
            {
                lerpTime = AdaptiveLerpMath.ComputeNextLerpTime(lerpTime, 0.02f, 0.025f);
            }
            // Converges tightly near 0.045s (20ms interval + 25ms buffer) instead of 0.12s+
            Assert.InRange(lerpTime, 0.044f, 0.050f);
        }

        [Fact]
        public void ThrowBallistics_MatchesVanillaFormulaAndStepsGravityWithDrag()
        {
            // forward = (1, 0), force = 10, inclination = 45 deg -> vx=10, vy=tan(45)*10=10, vz=0
            Vec3 v0 = ThrowBallistics.ComputeLaunchVelocity(1f, 0f, 10f, 45f);
            Assert.Equal(10f, v0.X, 3);
            Assert.Equal(10f, v0.Y, 2);
            Assert.Equal(0f, v0.Z, 3);

            ThrowBallistics.Step(Vec3.Zero, v0, -10f, 0.02f, out Vec3 p1, out Vec3 v1);
            Assert.Equal(9.8f, v1.Y, 3);
            Assert.InRange(p1.X, 0.199f, 0.201f);
            Assert.InRange(p1.Y, 0.197f, 0.199f);

            // With drag = 1.0, horizontal velocity decays smoothly
            ThrowBallistics.StepWithDrag(Vec3.Zero, v0, -10f, 1.0f, 0.02f, out _, out Vec3 vDrag);
            Assert.True(vDrag.X < v0.X);
            Assert.Equal(9.8f, vDrag.X, 3);
        }

        [Fact]
        public void ActionPredictionLedger_EnforcesSingleSlotVirtualHandAndAudioDedup()
        {
            ActionPredictionLedger ledger = new ActionPredictionLedger();

            PredictionTicket t1 = ledger.Begin(10, 100, 200, PredictedActionKind.PickUp, 1.0, 0.12, out var repChef, out var repItem);
            Assert.Null(repChef);
            Assert.Null(repItem);
            Assert.True(ledger.HasPendingForChef(10));
            Assert.True(ledger.HasPendingForItem(100));
            Assert.Equal(PredictedHandState.PredictedHolding, ledger.GetPredictedHandState(10));
            Assert.True(ledger.ConsumePickupAudioSuppression(10, 1.10));
            Assert.False(ledger.ConsumePickupAudioSuppression(10, 1.11));

            // Starting a second action on the same chef atomically replaces the first
            PredictionTicket t2 = ledger.Begin(10, 101, 0, PredictedActionKind.Throw, 1.05, 0.12, out repChef, out repItem);
            Assert.NotNull(repChef);
            Assert.Equal(t1.TicketId, repChef.TicketId);
            Assert.False(ledger.HasPendingForItem(100));
            Assert.True(ledger.HasPendingForItem(101));
            Assert.Equal(PredictedHandState.PredictedEmpty, ledger.GetPredictedHandState(10));

            // Throw arms single-use DoThrow & PutDown audio dedup tokens
            Assert.True(ledger.ConsumeDoThrowSuppression(10, 1.15));
            Assert.False(ledger.ConsumeDoThrowSuppression(10, 1.16));
            Assert.True(ledger.ConsumePutDownAudioSuppression(10, 1.15));

            // Timeout collects and removes expired ticket
            var noneExpired = ledger.CollectExpired(1.20);
            Assert.Null(noneExpired);
            var expired = ledger.CollectExpired(2.00);
            Assert.NotNull(expired);
            Assert.Single(expired);
            Assert.Equal(t2.TicketId, expired[0].TicketId);
            Assert.Equal(0, ledger.ActiveCount);
            Assert.Equal(PredictedHandState.NoOverride, ledger.GetPredictedHandState(10));
        }

        [Fact]
        public void ActionPredictionLedger_BidirectionalComboBuffer_ConsumesOnceAndExpires()
        {
            ActionPredictionLedger ledger = new ActionPredictionLedger();

            ledger.BufferThrowIntent(7, 5.0, 0.24);
            Assert.True(ledger.ConsumeBufferedThrowIntent(7, 5.12));
            Assert.False(ledger.ConsumeBufferedThrowIntent(7, 5.13)); // single-use

            ledger.BufferComboIntent(7, BufferedComboKind.PickUp, 42u, 8.0, 0.26);
            Assert.True(ledger.ConsumeBufferedCombo(7, 8.15, out BufferedComboIntent combo));
            Assert.Equal(BufferedComboKind.PickUp, combo.Kind);
            Assert.Equal(42u, combo.TargetEntityId);

            ledger.BufferThrowIntent(7, 10.0, 0.20);
            Assert.False(ledger.ConsumeBufferedThrowIntent(7, 10.25)); // expired
        }

        [Fact]
        public void HostSmoothMotor_Continuous144HzRenderTrackingAndZeroStationaryOvershoot()
        {
            HostSmoothMotor motor = new HostSmoothMotor();

            // Client running at 6 m/s along +X; dash rising edge triggers once
            Assert.True(motor.IngestSample(new Vec3(10f, 0f, 0f), new Vec3(6f, 0f, 0f), Quat.Identity, true, 1.000));
            Assert.False(motor.IngestSample(new Vec3(10.12f, 0f, 0f), new Vec3(6f, 0f, 0f), Quat.Identity, true, 1.020));

            // 15ms after sample, bounded dead-reckoning advances target smoothly to 10.12 + 6*0.015 = 10.21
            Vec3 target = motor.EvaluateTargetPosition(1.035);
            Assert.Equal(10.21f, target.X, 3);

            // Extrapolation caps cleanly at 50ms so packet loss never launches chef to infinity
            Vec3 cappedTarget = motor.EvaluateTargetPosition(1.250);
            Assert.Equal(10.12f + 6f * HostSmoothMotor.MaxExtrapolationSeconds, cappedTarget.X, 3);

            // Simulate 144Hz render frames between two 50Hz packets: chef must glide forward EVERY frame (no freeze/jump!)
            Vec3 pos = new Vec3(10.10f, 0f, 0f);
            float dt = 1f / 144f;
            float prevX = pos.X;
            for (int f = 1; f <= 3; f++)
            {
                pos = motor.ComputeRenderStep(pos, 1.020 + f * dt, dt, out bool tp);
                Assert.False(tp);
                Assert.True(pos.X > prevX + 0.005f, "Must advance smoothly every 144Hz frame");
                prevX = pos.X;
            }

            // Stationary sample produces zero overshoot and settles cleanly inside deadzone
            motor.IngestSample(new Vec3(12f, 0f, 0f), Vec3.Zero, Quat.Identity, false, 2.000);
            Assert.Equal(12f, motor.EvaluateTargetPosition(2.050).X, 3);
            Vec3 settled = motor.ComputeRenderStep(new Vec3(12.002f, 0f, 0f), 2.020, dt, out bool stopTp);
            Assert.False(stopTp);
            Assert.Equal(12f, settled.X, 4);

            // Large gap (> 3.5m) teleports cleanly to target
            Vec3 warped = motor.ComputeRenderStep(new Vec3(5.0f, 0f, 0f), 2.020, dt, out bool bigTp);
            Assert.True(bigTp);
            Assert.Equal(12f, warped.X, 3);
        }

        [Fact]
        public void BurstEmitDetector_MaintainsFull50HzUnderFixedUpdateJitter()
        {
            BurstEmitDetector det = new BurstEmitDetector();
            float t = 1.0f;
            int emitted = 0;
            // Simulate 50 FixedUpdate steps with realistic 18.5ms - 21.5ms timer jitter
            float[] dts = { 0.0190f, 0.0205f, 0.0188f, 0.0212f, 0.0195f };
            for (int i = 0; i < 50; i++)
            {
                t += dts[i % dts.Length];
                if (det.Evaluate(t, 50, false, 0, new Vec3(4f, 0f, 0f)) != EmitTrigger.None)
                {
                    emitted++;
                }
            }
            // Must achieve 50/50 sends (no longer dropping to 25-31/s!)
            Assert.Equal(50, emitted);
        }
    }
}
