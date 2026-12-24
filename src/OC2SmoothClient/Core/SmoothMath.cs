using System;

namespace OC2SmoothClient.Core
{
    public struct Vec3
    {
        public float X;
        public float Y;
        public float Z;

        public Vec3(float x, float y, float z)
        {
            X = x;
            Y = y;
            Z = z;
        }

        public static Vec3 Zero
        {
            get { return new Vec3(0f, 0f, 0f); }
        }

        public bool IsFinite()
        {
            return !float.IsNaN(X) && !float.IsInfinity(X)
                && !float.IsNaN(Y) && !float.IsInfinity(Y)
                && !float.IsNaN(Z) && !float.IsInfinity(Z);
        }

        public float SqrMagnitude()
        {
            return X * X + Y * Y + Z * Z;
        }

        public float Magnitude()
        {
            return (float)Math.Sqrt(SqrMagnitude());
        }

        public static float Distance(Vec3 a, Vec3 b)
        {
            float dx = a.X - b.X;
            float dy = a.Y - b.Y;
            float dz = a.Z - b.Z;
            return (float)Math.Sqrt(dx * dx + dy * dy + dz * dz);
        }

        public static float HorizontalDistance(Vec3 a, Vec3 b)
        {
            float dx = a.X - b.X;
            float dz = a.Z - b.Z;
            return (float)Math.Sqrt(dx * dx + dz * dz);
        }

        public static Vec3 operator -(Vec3 a, Vec3 b)
        {
            return new Vec3(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
        }

        public static Vec3 operator +(Vec3 a, Vec3 b)
        {
            return new Vec3(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
        }

        public override string ToString()
        {
            return string.Format("({0:F3}, {1:F3}, {2:F3})", X, Y, Z);
        }
    }

    public struct Quat
    {
        public float X;
        public float Y;
        public float Z;
        public float W;

        public Quat(float x, float y, float z, float w)
        {
            X = x;
            Y = y;
            Z = z;
            W = w;
        }

        public static Quat Identity
        {
            get { return new Quat(0f, 0f, 0f, 1f); }
        }

        public bool IsValid()
        {
            if (float.IsNaN(X) || float.IsInfinity(X) ||
                float.IsNaN(Y) || float.IsInfinity(Y) ||
                float.IsNaN(Z) || float.IsInfinity(Z) ||
                float.IsNaN(W) || float.IsInfinity(W))
            {
                return false;
            }

            float sqr = X * X + Y * Y + Z * Z + W * W;
            return sqr > 0.0001f && sqr < 4.0f;
        }

        public Quat Normalized()
        {
            float len = (float)Math.Sqrt(X * X + Y * Y + Z * Z + W * W);
            if (len <= 0.00001f)
            {
                return Identity;
            }
            float inv = 1f / len;
            return new Quat(X * inv, Y * inv, Z * inv, W * inv);
        }
    }
}
