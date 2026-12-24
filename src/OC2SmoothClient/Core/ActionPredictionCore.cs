using System;
using System.Collections.Generic;

namespace OC2SmoothClient.Core
{
    public enum PredictedActionKind : byte
    {
        None = 0,
        PickUp = 1,
        PlaceOnStation = 2,
        DropOnFloor = 3,
        Throw = 4
    }

    public enum BufferedComboKind : byte
    {
        None = 0,
        Throw = 1,
        PickUp = 2,
        PlaceOrDrop = 3
    }

    public enum PredictedHandState : byte
    {
        NoOverride = 0,
        PredictedHolding = 1,
        PredictedEmpty = 2
    }

    public sealed class PredictionTicket
    {
        public int TicketId;
        public uint ChefEntityId;
        public uint ItemEntityId;
        public uint TargetStationEntityId;
        public PredictedActionKind Kind;
        public double CreatedAt;
        public double ExpiresAt;
    }

    public struct BufferedComboIntent
    {
        public BufferedComboKind Kind;
        public uint TargetEntityId;
        public double ExpiresAt;
    }

    /// <summary>
    /// Exact OC2 ballistic helpers matching ServerAttachmentThrower.CalculateThrowVelocity
    /// plus linear Rigidbody air drag so predicted throw trajectories align closely with Host PhysX.
    /// </summary>
    public static class ThrowBallistics
    {
        private const float Deg2Rad = 0.017453292519943295f;

        public static Vec3 ComputeLaunchVelocity(float forwardX, float forwardZ, float throwForce, float throwInclinationDeg)
        {
            float lenSq = forwardX * forwardX + forwardZ * forwardZ;
            if (lenSq < 1e-6f)
            {
                return Vec3.Zero;
            }
            float invLen = 1f / (float)Math.Sqrt(lenSq);
            float nx = forwardX * invLen;
            float nz = forwardZ * invLen;
            float vy = (float)Math.Tan(throwInclinationDeg * Deg2Rad) * throwForce;
            return new Vec3(nx * throwForce, vy, nz * throwForce);
        }

        public static void Step(Vec3 pos, Vec3 vel, float gravityY, float dt, out Vec3 nextPos, out Vec3 nextVel)
        {
            StepWithDrag(pos, vel, gravityY, 0f, dt, out nextPos, out nextVel);
        }

        public static void StepWithDrag(Vec3 pos, Vec3 vel, float gravityY, float linearDrag, float dt, out Vec3 nextPos, out Vec3 nextVel)
        {
            if (dt <= 0f)
            {
                nextPos = pos;
                nextVel = vel;
                return;
            }
            float vy = vel.Y + gravityY * dt;
            float dragFactor = linearDrag > 0f ? Math.Max(0f, 1f - linearDrag * dt) : 1f;
            nextVel = new Vec3(vel.X * dragFactor, vy * dragFactor, vel.Z * dragFactor);
            nextPos = new Vec3(
                pos.X + (vel.X + nextVel.X) * 0.5f * dt,
                pos.Y + (vel.Y + nextVel.Y) * 0.5f * dt,
                pos.Z + (vel.Z + nextVel.Z) * 0.5f * dt);
        }
    }

    /// <summary>
    /// Pure transactional ledger tracking in-flight client-side predicted actions:
    /// - At most 1 active ticket per chef and per item (atomic replacement).
    /// - Virtual hand state query (PredictedHolding / PredictedEmpty) without touching OC2 authoritative slots.
    /// - Bidirectional combo input buffer: PickUp->Throw, PickUp->Place/Drop, and Throw/Place/Drop->PickUp.
    /// - Deduplication tokens for locally played Throw / Pickup / PutDown audio & animations.
    /// </summary>
    public sealed class ActionPredictionLedger
    {
        private int _nextTicketId = 1;
        private readonly Dictionary<uint, PredictionTicket> _byChef = new Dictionary<uint, PredictionTicket>();
        private readonly Dictionary<uint, PredictionTicket> _byItem = new Dictionary<uint, PredictionTicket>();
        private readonly Dictionary<uint, double> _suppressDoThrowUntil = new Dictionary<uint, double>();
        private readonly Dictionary<uint, double> _suppressPickupAudioUntil = new Dictionary<uint, double>();
        private readonly Dictionary<uint, double> _suppressPutDownAudioUntil = new Dictionary<uint, double>();
        private readonly Dictionary<uint, BufferedComboIntent> _bufferedCombos = new Dictionary<uint, BufferedComboIntent>();

        public int ActiveCount { get { return _byChef.Count; } }

        public static double ComputeTimeout(double rttSeconds)
        {
            double t = rttSeconds + 0.18;
            if (t < 0.22) t = 0.22;
            if (t > 0.48) t = 0.48;
            return t;
        }

        public PredictionTicket Begin(
            uint chefEntityId,
            uint itemEntityId,
            uint targetStationEntityId,
            PredictedActionKind kind,
            double now,
            double rttSeconds,
            out PredictionTicket replacedChefTicket,
            out PredictionTicket replacedItemTicket)
        {
            replacedChefTicket = null;
            replacedItemTicket = null;

            if (_byChef.TryGetValue(chefEntityId, out PredictionTicket oldChef))
            {
                RemoveInternal(oldChef);
                replacedChefTicket = oldChef;
            }

            if (itemEntityId != 0 && _byItem.TryGetValue(itemEntityId, out PredictionTicket oldItem))
            {
                RemoveInternal(oldItem);
                replacedItemTicket = oldItem;
            }

            PredictionTicket ticket = new PredictionTicket
            {
                TicketId = _nextTicketId++,
                ChefEntityId = chefEntityId,
                ItemEntityId = itemEntityId,
                TargetStationEntityId = targetStationEntityId,
                Kind = kind,
                CreatedAt = now,
                ExpiresAt = now + ComputeTimeout(rttSeconds)
            };

            _byChef[chefEntityId] = ticket;
            if (itemEntityId != 0)
            {
                _byItem[itemEntityId] = ticket;
            }

            double suppressExpiry = now + 0.55;
            if (kind == PredictedActionKind.Throw)
            {
                _suppressDoThrowUntil[chefEntityId] = suppressExpiry;
                _suppressPutDownAudioUntil[chefEntityId] = suppressExpiry;
            }
            else if (kind == PredictedActionKind.PickUp)
            {
                _suppressPickupAudioUntil[chefEntityId] = suppressExpiry;
            }
            else if (kind == PredictedActionKind.PlaceOnStation || kind == PredictedActionKind.DropOnFloor)
            {
                _suppressPutDownAudioUntil[chefEntityId] = suppressExpiry;
            }

            return ticket;
        }

        public PredictedHandState GetPredictedHandState(uint chefEntityId)
        {
            if (!_byChef.TryGetValue(chefEntityId, out PredictionTicket ticket))
            {
                return PredictedHandState.NoOverride;
            }
            return ticket.Kind == PredictedActionKind.PickUp
                ? PredictedHandState.PredictedHolding
                : PredictedHandState.PredictedEmpty;
        }

        public bool HasPendingForChef(uint chefEntityId)
        {
            return _byChef.ContainsKey(chefEntityId);
        }

        public bool HasPendingForItem(uint itemEntityId)
        {
            return itemEntityId != 0 && _byItem.ContainsKey(itemEntityId);
        }

        public bool TryGetPendingForChef(uint chefEntityId, out PredictionTicket ticket)
        {
            return _byChef.TryGetValue(chefEntityId, out ticket);
        }

        public bool TryGetPendingForItem(uint itemEntityId, out PredictionTicket ticket)
        {
            return _byItem.TryGetValue(itemEntityId, out ticket);
        }

        public PredictionTicket ConfirmByChef(uint chefEntityId)
        {
            if (!_byChef.TryGetValue(chefEntityId, out PredictionTicket ticket))
            {
                return null;
            }
            RemoveInternal(ticket);
            return ticket;
        }

        public PredictionTicket ConfirmByItem(uint itemEntityId)
        {
            if (itemEntityId == 0 || !_byItem.TryGetValue(itemEntityId, out PredictionTicket ticket))
            {
                return null;
            }
            RemoveInternal(ticket);
            return ticket;
        }

        public PredictionTicket RollbackByChef(uint chefEntityId)
        {
            if (!_byChef.TryGetValue(chefEntityId, out PredictionTicket ticket))
            {
                return null;
            }
            RemoveInternal(ticket);
            return ticket;
        }

        public List<PredictionTicket> CollectExpired(double now)
        {
            List<PredictionTicket> expired = null;
            foreach (KeyValuePair<uint, PredictionTicket> kv in _byChef)
            {
                if (now >= kv.Value.ExpiresAt)
                {
                    if (expired == null) expired = new List<PredictionTicket>();
                    expired.Add(kv.Value);
                }
            }
            if (expired != null)
            {
                for (int i = 0; i < expired.Count; i++)
                {
                    RemoveInternal(expired[i]);
                }
            }
            return expired;
        }

        public bool ConsumeDoThrowSuppression(uint chefEntityId, double now)
        {
            return ConsumeSuppression(_suppressDoThrowUntil, chefEntityId, now);
        }

        public bool ConsumePickupAudioSuppression(uint chefEntityId, double now)
        {
            return ConsumeSuppression(_suppressPickupAudioUntil, chefEntityId, now);
        }

        public bool ConsumePutDownAudioSuppression(uint chefEntityId, double now)
        {
            return ConsumeSuppression(_suppressPutDownAudioUntil, chefEntityId, now);
        }

        public void BufferComboIntent(uint chefEntityId, BufferedComboKind kind, uint targetEntityId, double now, double windowSeconds = 0.26)
        {
            _bufferedCombos[chefEntityId] = new BufferedComboIntent
            {
                Kind = kind,
                TargetEntityId = targetEntityId,
                ExpiresAt = now + windowSeconds
            };
        }

        public bool ConsumeBufferedCombo(uint chefEntityId, double now, out BufferedComboIntent intent)
        {
            intent = default(BufferedComboIntent);
            if (!_bufferedCombos.TryGetValue(chefEntityId, out BufferedComboIntent stored))
            {
                return false;
            }
            _bufferedCombos.Remove(chefEntityId);
            if (now <= stored.ExpiresAt)
            {
                intent = stored;
                return true;
            }
            return false;
        }

        // Legacy helper kept for existing unit test clarity
        public void BufferThrowIntent(uint chefEntityId, double now, double windowSeconds = 0.26)
        {
            BufferComboIntent(chefEntityId, BufferedComboKind.Throw, 0u, now, windowSeconds);
        }

        public bool ConsumeBufferedThrowIntent(uint chefEntityId, double now)
        {
            return ConsumeBufferedCombo(chefEntityId, now, out BufferedComboIntent intent) && intent.Kind == BufferedComboKind.Throw;
        }

        public void ClearAll()
        {
            _byChef.Clear();
            _byItem.Clear();
            _suppressDoThrowUntil.Clear();
            _suppressPickupAudioUntil.Clear();
            _suppressPutDownAudioUntil.Clear();
            _bufferedCombos.Clear();
        }

        private void RemoveInternal(PredictionTicket ticket)
        {
            if (_byChef.TryGetValue(ticket.ChefEntityId, out PredictionTicket curChef) && curChef.TicketId == ticket.TicketId)
            {
                _byChef.Remove(ticket.ChefEntityId);
            }
            if (ticket.ItemEntityId != 0 && _byItem.TryGetValue(ticket.ItemEntityId, out PredictionTicket curItem) && curItem.TicketId == ticket.TicketId)
            {
                _byItem.Remove(ticket.ItemEntityId);
            }
        }

        private static bool ConsumeSuppression(Dictionary<uint, double> map, uint chefEntityId, double now)
        {
            if (!map.TryGetValue(chefEntityId, out double expiry))
            {
                return false;
            }
            map.Remove(chefEntityId);
            return now <= expiry;
        }
    }
}
