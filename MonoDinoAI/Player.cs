namespace MonoDinoAI
{
    internal static class Player
    {
        public static float PosX { get; set; }
        public static float PosY { get; set; }
        public static float VelocityY { get { return verticalVelocity; } }

        private const float gravity = -1.5f;
        private const float jumpForce = 25f;
        private static float verticalVelocity = 0f;

        public static void Reset()
        {
            PosX = 0f;
            PosY = World.GroundY;
            verticalVelocity = 0f;
        }

        public static void Update()
        {
            verticalVelocity += gravity;
            PosY += verticalVelocity;

            if (PosY <= World.GroundY)
            {
                PosY = World.GroundY;
                verticalVelocity = 0f;
            }
        }

        public static bool Jump()
        {
            if (PosY <= World.GroundY)
            {
                verticalVelocity = jumpForce;
                return true;
            }
            return false;
        }
    }
}
