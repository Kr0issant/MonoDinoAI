namespace MonoDinoAI
{
    public enum CollectibleType
    {
        Coin = 0,
        JetpackFuel = 1,
        Shield = 2,
        Invincibility = 3,
        TimeSlow = 4,
        Turbo = 5,
        ScoreMultiplier = 6,
        GoldRush = 7,
        Magnet = 8,
    }

    public class Collectible
    {
        public float PosX { get; set; }
        public float PosY { get; set; }
        public float Radius { get; set; }
        public CollectibleType Type { get; set; }

        public Collectible(float posX, float posY, CollectibleType type)
        {
            PosX = posX;
            PosY = posY;
            Type = type;
            Radius = type == CollectibleType.Coin ? 13f : 20f;
        }
    }
}
