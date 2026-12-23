namespace MonoDinoAI
{
    public class Obstacle
    {
        public float PosX1 { get; set; }
        public float PosX2 { get; set; }
        public float BottomY { get; set; }
        public float Height { get; set; }
        public bool IsAerial { get; set; }
        public bool Passed { get; set; } = false;

        public float Width => PosX2 - PosX1;
        public float TopY => BottomY + Height;

        public Obstacle(float initialX, float width, float bottomY, float height, bool isAerial = false)
        {
            PosX1 = initialX;
            PosX2 = initialX + width;
            BottomY = bottomY;
            Height = height;
            IsAerial = isAerial;
        }
    }
}
