using System;
using System.Collections.Generic;

namespace MonoDinoAI
{
    internal static class Player
    {
        public const float HalfWidth = 28f;
        public const float StandingHalfHeight = 40f;
        public const float DuckingHeight = 40f;
        public const float MaxJetpackFuel = 120f;

        public static float PosX { get; set; }
        public static float PosY { get; set; }
        public static float VelocityY => verticalVelocity;
        public static bool IsGrounded { get; private set; } = true;
        public static bool IsDucking { get; private set; } = false;
        public static bool IsJetpacking { get; private set; } = false;
        public static bool CanDoubleJump { get; private set; } = true;
        public static float JetpackFuel { get; private set; } = 0f;

        public static float BottomY => PosY - StandingHalfHeight;
        public static float TopY => IsDucking ? BottomY + DuckingHeight : PosY + StandingHalfHeight;
        public static float CenterY => (BottomY + TopY) * 0.5f;

        private const float Gravity = -1.5f;
        private const float FastFallAccel = -2.5f;
        private const float JumpForce = 24f;
        private const float DoubleJumpForce = 21f;
        private const float JetpackThrust = 2.8f;
        private const float MaxJetpackRiseSpeed = 14f;
        private const float MaxFallSpeed = -30f;

        private static float verticalVelocity = 0f;
        private static bool dropThroughPlatform = false;

        public static void Reset()
        {
            PosX = 0f;
            PosY = World.GroundY;
            verticalVelocity = 0f;
            IsGrounded = true;
            IsDucking = false;
            IsJetpacking = false;
            CanDoubleJump = true;
            JetpackFuel = 0f;
            dropThroughPlatform = false;
        }

        public static void AddJetpackFuel(float amount)
        {
            JetpackFuel = Math.Min(MaxJetpackFuel, JetpackFuel + amount);
        }

        public static bool ApplyAction(int action)
        {
            IsDucking = false;
            IsJetpacking = false;
            dropThroughPlatform = false;

            switch (action)
            {
                case 1: // Jump / Double Jump
                    return TryJump();

                case 2: // Duck (ground) / Fast-Fall (air) / Drop through platform
                    if (IsGrounded)
                    {
                        if (PosY > World.GroundY + 1f)
                        {
                            dropThroughPlatform = true;
                            IsGrounded = false;
                            verticalVelocity = -6f;
                        }
                        else
                        {
                            IsDucking = true;
                        }
                    }
                    else
                    {
                        verticalVelocity = Math.Max(MaxFallSpeed, verticalVelocity + FastFallAccel);
                    }
                    return false;

                case 3: // Jetpack thrust
                    if (JetpackFuel > 0f)
                    {
                        JetpackFuel = Math.Max(0f, JetpackFuel - 1f);
                        verticalVelocity = Math.Min(MaxJetpackRiseSpeed, verticalVelocity + JetpackThrust);
                        IsGrounded = false;
                        IsJetpacking = true;
                        return true;
                    }
                    return false;

                default: // 0: Run / Coast
                    return false;
            }
        }

        private static bool TryJump()
        {
            if (IsGrounded)
            {
                verticalVelocity = JumpForce;
                IsGrounded = false;
                return true;
            }

            if (CanDoubleJump && verticalVelocity < 12f)
            {
                verticalVelocity = DoubleJumpForce;
                CanDoubleJump = false;
                return true;
            }

            return false;
        }

        public static void Update(List<Platform> platforms)
        {
            float prevBottomY = BottomY;

            if (!IsJetpacking)
            {
                verticalVelocity = Math.Max(MaxFallSpeed, verticalVelocity + Gravity);
            }

            PosY += verticalVelocity;
            IsGrounded = false;

            // Clamp ceiling so jetpack cannot fly off-screen
            float maxPosY = World.GroundY + 340f;
            if (PosY > maxPosY)
            {
                PosY = maxPosY;
                if (verticalVelocity > 0f) verticalVelocity = 0f;
            }

            // One-way elevated platform landing
            if (!dropThroughPlatform && verticalVelocity <= 0f)
            {
                float newBottomY = BottomY;
                for (int i = 0; i < platforms.Count; i++)
                {
                    Platform p = platforms[i];
                    if (PosX + HalfWidth > p.PosX1 && PosX - HalfWidth < p.PosX2)
                    {
                        if (prevBottomY >= p.TopY - 8f && newBottomY <= p.TopY)
                        {
                            PosY = p.TopY + StandingHalfHeight;
                            verticalVelocity = 0f;
                            IsGrounded = true;
                            CanDoubleJump = true;
                            break;
                        }
                    }
                }
            }

            // Ground collision
            if (PosY <= World.GroundY)
            {
                PosY = World.GroundY;
                verticalVelocity = 0f;
                IsGrounded = true;
                CanDoubleJump = true;
            }
        }
    }
}
