namespace MonoDinoAI
{
    public class Platform
    {
        public float PosX1 { get; set; }
        public float PosX2 { get; set; }
        public float TopY { get; set; }
        public float Thickness { get; set; } = 14f;

        public float Width => PosX2 - PosX1;
        public float BottomY => TopY - Thickness;

        public Platform(float initialX, float width, float topY)
        {
            PosX1 = initialX;
            PosX2 = initialX + width;
            TopY = topY;
        }
    }
}
