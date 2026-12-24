using System;

namespace OC2SmoothClient.Core
{
    public enum SmoothPacketKind : byte
    {
        ClientHello = 1,
        HostWelcome = 2,
        ClientChefState = 3,
        HostEpochSync = 4,
        ClientActionPose = 5
    }

    [Flags]
    public enum ChefStateFlags : byte
    {
        None = 0,
        HasParent = 1 << 0,
        IsMoving = 1 << 1,
        IsDashing = 1 << 2,
        IsFalling = 1 << 3
    }

    public enum EpochSyncReason : byte
    {
        General = 0,
        Respawn = 1,
        Cannon = 2,
        Teleportal = 3,
        Knockback = 4,
        SyncPaused = 5,
        SanityReject = 6,
        LevelReset = 7
    }

    public struct ClientHelloPacket
    {
        public ushort ProtocolVersion;
        public uint ClientNonce;
    }

    public struct HostWelcomePacket
    {
        public ushort ProtocolVersion;
        public uint ServerNonce;
        public byte Flags;
    }

    public struct ClientChefStatePacket
    {
        public uint ChefEntityId;
        public uint Sequence;
        public ushort Epoch;
        public ChefStateFlags Flags;
        public uint ParentEntityId;
        public Vec3 Position;
        public Vec3 Velocity;
        public Quat Rotation;
        public float ClientTime;
    }

    public struct HostEpochSyncPacket
    {
        public uint ChefEntityId;
        public ushort Epoch;
        public EpochSyncReason Reason;
        public bool LockHostAuthority;
        public bool HasPosition;
        public bool HasParent;
        public uint ParentEntityId;
        public Vec3 Position;
    }

    public struct ClientActionPosePacket
    {
        public uint ChefEntityId;
        public ushort Epoch;
        public byte ChefEventType;
        public uint TargetEntityId;
        public bool HasParent;
        public uint ParentEntityId;
        public Vec3 Position;
        public Quat Rotation;
        public Vec3 Velocity;
    }

    /// <summary>
    /// Compact binary packet framing over OC2's batched game message transport.
    /// Wire format: [0xD9 (custom MessageType)][4-byte Magic "OCSC"][1-byte Kind][Payload...]
    /// Vanilla peers silently discard MessageType 0xD9 (>= 42) in Message.Deserialise and advance past the length-prefixed frame.
    /// </summary>
    public static class SmoothProtocol
    {
        public const byte CustomMessageType = 0xD9;
        public const uint Magic = 0x4F435343u; // "OCSC"
        public const ushort ProtocolVersion = 1;
        public const int HeaderSize = 6; // 1 (type) + 4 (magic) + 1 (kind)
        public const int MaxPacketSize = 96;

        public static bool HasValidHeader(byte[] buffer, int offset, int length)
        {
            if (buffer == null || length < HeaderSize || offset < 0 || offset + length > buffer.Length)
            {
                return false;
            }
            if (buffer[offset] != CustomMessageType)
            {
                return false;
            }
            uint magic = ReadUInt32LE(buffer, offset + 1);
            return magic == Magic;
        }

        public static int WriteClientHello(byte[] dst, ClientHelloPacket pkt)
        {
            int pos = WriteHeader(dst, SmoothPacketKind.ClientHello);
            WriteUInt16LE(dst, ref pos, pkt.ProtocolVersion);
            WriteUInt32LE(dst, ref pos, pkt.ClientNonce);
            return pos;
        }

        public static bool TryReadClientHello(byte[] src, int offset, int length, out ClientHelloPacket pkt)
        {
            pkt = default(ClientHelloPacket);
            if (!CheckPacket(src, offset, length, SmoothPacketKind.ClientHello, HeaderSize + 6))
            {
                return false;
            }
            int pos = offset + HeaderSize;
            pkt.ProtocolVersion = ReadUInt16LE(src, ref pos);
            pkt.ClientNonce = ReadUInt32LE(src, ref pos);
            return true;
        }

        public static int WriteHostWelcome(byte[] dst, HostWelcomePacket pkt)
        {
            int pos = WriteHeader(dst, SmoothPacketKind.HostWelcome);
            WriteUInt16LE(dst, ref pos, pkt.ProtocolVersion);
            WriteUInt32LE(dst, ref pos, pkt.ServerNonce);
            dst[pos++] = pkt.Flags;
            return pos;
        }

        public static bool TryReadHostWelcome(byte[] src, int offset, int length, out HostWelcomePacket pkt)
        {
            pkt = default(HostWelcomePacket);
            if (!CheckPacket(src, offset, length, SmoothPacketKind.HostWelcome, HeaderSize + 7))
            {
                return false;
            }
            int pos = offset + HeaderSize;
            pkt.ProtocolVersion = ReadUInt16LE(src, ref pos);
            pkt.ServerNonce = ReadUInt32LE(src, ref pos);
            pkt.Flags = src[pos++];
            return true;
        }

        public static int WriteClientChefState(byte[] dst, ClientChefStatePacket pkt)
        {
            int pos = WriteHeader(dst, SmoothPacketKind.ClientChefState);
            WriteUInt32LE(dst, ref pos, pkt.ChefEntityId);
            WriteUInt32LE(dst, ref pos, pkt.Sequence);
            WriteUInt16LE(dst, ref pos, pkt.Epoch);
            dst[pos++] = (byte)pkt.Flags;
            WriteUInt32LE(dst, ref pos, pkt.ParentEntityId);
            WriteVec3(dst, ref pos, pkt.Position);
            WriteVec3(dst, ref pos, pkt.Velocity);
            WriteQuat(dst, ref pos, pkt.Rotation);
            WriteSingleLE(dst, ref pos, pkt.ClientTime);
            return pos;
        }

        public static bool TryReadClientChefState(byte[] src, int offset, int length, out ClientChefStatePacket pkt)
        {
            pkt = default(ClientChefStatePacket);
            if (!CheckPacket(src, offset, length, SmoothPacketKind.ClientChefState, HeaderSize + 59))
            {
                return false;
            }
            int pos = offset + HeaderSize;
            pkt.ChefEntityId = ReadUInt32LE(src, ref pos);
            pkt.Sequence = ReadUInt32LE(src, ref pos);
            pkt.Epoch = ReadUInt16LE(src, ref pos);
            pkt.Flags = (ChefStateFlags)src[pos++];
            pkt.ParentEntityId = ReadUInt32LE(src, ref pos);
            pkt.Position = ReadVec3(src, ref pos);
            pkt.Velocity = ReadVec3(src, ref pos);
            pkt.Rotation = ReadQuat(src, ref pos);
            pkt.ClientTime = ReadSingleLE(src, ref pos);
            return true;
        }

        public static int WriteHostEpochSync(byte[] dst, HostEpochSyncPacket pkt)
        {
            int pos = WriteHeader(dst, SmoothPacketKind.HostEpochSync);
            WriteUInt32LE(dst, ref pos, pkt.ChefEntityId);
            WriteUInt16LE(dst, ref pos, pkt.Epoch);
            dst[pos++] = (byte)pkt.Reason;
            byte bitFlags = 0;
            if (pkt.LockHostAuthority) bitFlags |= 1;
            if (pkt.HasPosition) bitFlags |= 2;
            if (pkt.HasParent) bitFlags |= 4;
            dst[pos++] = bitFlags;
            WriteUInt32LE(dst, ref pos, pkt.ParentEntityId);
            WriteVec3(dst, ref pos, pkt.Position);
            return pos;
        }

        public static bool TryReadHostEpochSync(byte[] src, int offset, int length, out HostEpochSyncPacket pkt)
        {
            pkt = default(HostEpochSyncPacket);
            if (!CheckPacket(src, offset, length, SmoothPacketKind.HostEpochSync, HeaderSize + 24))
            {
                return false;
            }
            int pos = offset + HeaderSize;
            pkt.ChefEntityId = ReadUInt32LE(src, ref pos);
            pkt.Epoch = ReadUInt16LE(src, ref pos);
            pkt.Reason = (EpochSyncReason)src[pos++];
            byte bitFlags = src[pos++];
            pkt.LockHostAuthority = (bitFlags & 1) != 0;
            pkt.HasPosition = (bitFlags & 2) != 0;
            pkt.HasParent = (bitFlags & 4) != 0;
            pkt.ParentEntityId = ReadUInt32LE(src, ref pos);
            pkt.Position = ReadVec3(src, ref pos);
            return true;
        }

        public static int WriteClientActionPose(byte[] dst, ClientActionPosePacket pkt)
        {
            int pos = WriteHeader(dst, SmoothPacketKind.ClientActionPose);
            WriteUInt32LE(dst, ref pos, pkt.ChefEntityId);
            WriteUInt16LE(dst, ref pos, pkt.Epoch);
            dst[pos++] = pkt.ChefEventType;
            WriteUInt32LE(dst, ref pos, pkt.TargetEntityId);
            dst[pos++] = pkt.HasParent ? (byte)1 : (byte)0;
            WriteUInt32LE(dst, ref pos, pkt.ParentEntityId);
            WriteVec3(dst, ref pos, pkt.Position);
            WriteQuat(dst, ref pos, pkt.Rotation);
            WriteVec3(dst, ref pos, pkt.Velocity);
            return pos;
        }

        public static bool TryReadClientActionPose(byte[] src, int offset, int length, out ClientActionPosePacket pkt)
        {
            pkt = default(ClientActionPosePacket);
            if (!CheckPacket(src, offset, length, SmoothPacketKind.ClientActionPose, HeaderSize + 56))
            {
                return false;
            }
            int pos = offset + HeaderSize;
            pkt.ChefEntityId = ReadUInt32LE(src, ref pos);
            pkt.Epoch = ReadUInt16LE(src, ref pos);
            pkt.ChefEventType = src[pos++];
            pkt.TargetEntityId = ReadUInt32LE(src, ref pos);
            pkt.HasParent = src[pos++] != 0;
            pkt.ParentEntityId = ReadUInt32LE(src, ref pos);
            pkt.Position = ReadVec3(src, ref pos);
            pkt.Rotation = ReadQuat(src, ref pos);
            pkt.Velocity = ReadVec3(src, ref pos);
            return true;
        }

        public static bool TryPeekKind(byte[] src, int offset, int length, out SmoothPacketKind kind)
        {
            kind = 0;
            if (!HasValidHeader(src, offset, length))
            {
                return false;
            }
            kind = (SmoothPacketKind)src[offset + 5];
            return true;
        }

        private static bool CheckPacket(byte[] src, int offset, int length, SmoothPacketKind expectedKind, int minSize)
        {
            if (length < minSize || !HasValidHeader(src, offset, length))
            {
                return false;
            }
            return (SmoothPacketKind)src[offset + 5] == expectedKind;
        }

        private static int WriteHeader(byte[] dst, SmoothPacketKind kind)
        {
            int pos = 0;
            dst[pos++] = CustomMessageType;
            WriteUInt32LE(dst, ref pos, Magic);
            dst[pos++] = (byte)kind;
            return pos;
        }

        private static void WriteUInt16LE(byte[] dst, ref int pos, ushort value)
        {
            dst[pos++] = (byte)(value & 0xFF);
            dst[pos++] = (byte)((value >> 8) & 0xFF);
        }

        private static ushort ReadUInt16LE(byte[] src, ref int pos)
        {
            ushort val = (ushort)(src[pos] | (src[pos + 1] << 8));
            pos += 2;
            return val;
        }

        private static void WriteUInt32LE(byte[] dst, ref int pos, uint value)
        {
            dst[pos++] = (byte)(value & 0xFF);
            dst[pos++] = (byte)((value >> 8) & 0xFF);
            dst[pos++] = (byte)((value >> 16) & 0xFF);
            dst[pos++] = (byte)((value >> 24) & 0xFF);
        }

        private static uint ReadUInt32LE(byte[] src, int pos)
        {
            return (uint)(src[pos]
                | (src[pos + 1] << 8)
                | (src[pos + 2] << 16)
                | (src[pos + 3] << 24));
        }

        private static uint ReadUInt32LE(byte[] src, ref int pos)
        {
            uint val = ReadUInt32LE(src, pos);
            pos += 4;
            return val;
        }

        private static void WriteSingleLE(byte[] dst, ref int pos, float value)
        {
            byte[] bytes = BitConverter.GetBytes(value);
            if (!BitConverter.IsLittleEndian)
            {
                Array.Reverse(bytes);
            }
            dst[pos++] = bytes[0];
            dst[pos++] = bytes[1];
            dst[pos++] = bytes[2];
            dst[pos++] = bytes[3];
        }

        private static float ReadSingleLE(byte[] src, ref int pos)
        {
            if (BitConverter.IsLittleEndian)
            {
                float val = BitConverter.ToSingle(src, pos);
                pos += 4;
                return val;
            }
            byte[] tmp = new byte[4];
            tmp[0] = src[pos + 3];
            tmp[1] = src[pos + 2];
            tmp[2] = src[pos + 1];
            tmp[3] = src[pos];
            pos += 4;
            return BitConverter.ToSingle(tmp, 0);
        }

        private static void WriteVec3(byte[] dst, ref int pos, Vec3 v)
        {
            WriteSingleLE(dst, ref pos, v.X);
            WriteSingleLE(dst, ref pos, v.Y);
            WriteSingleLE(dst, ref pos, v.Z);
        }

        private static Vec3 ReadVec3(byte[] src, ref int pos)
        {
            float x = ReadSingleLE(src, ref pos);
            float y = ReadSingleLE(src, ref pos);
            float z = ReadSingleLE(src, ref pos);
            return new Vec3(x, y, z);
        }

        private static void WriteQuat(byte[] dst, ref int pos, Quat q)
        {
            WriteSingleLE(dst, ref pos, q.X);
            WriteSingleLE(dst, ref pos, q.Y);
            WriteSingleLE(dst, ref pos, q.Z);
            WriteSingleLE(dst, ref pos, q.W);
        }

        private static Quat ReadQuat(byte[] src, ref int pos)
        {
            float x = ReadSingleLE(src, ref pos);
            float y = ReadSingleLE(src, ref pos);
            float z = ReadSingleLE(src, ref pos);
            float w = ReadSingleLE(src, ref pos);
            return new Quat(x, y, z, w);
        }
    }
}
