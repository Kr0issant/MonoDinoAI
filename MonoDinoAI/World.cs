using System;
using System.Collections.Generic;

namespace MonoDinoAI
{
    public static class World
    {
        public const int StateSize = 36;

        public const int InvincibilityDuration = 300;
        public const int TimeSlowDuration = 300;
        public const int TurboDuration = 240;
        public const int MultiplierDuration = 360;
        public const int GoldRushDuration = 300;
        public const int MagnetDuration = 360;

        public static float GroundY;
        public static float GroundSurfaceY => GroundY - Player.StandingHalfHeight;
        public static float SpawnX { get; set; }
        public static float NextObstacleX { get; set; }

        public static List<Obstacle> obstacles = new List<Obstacle>();
        public static List<Platform> platforms = new List<Platform>();
        public static List<Collectible> collectibles = new List<Collectible>();

        public static int Score => (int)score;
        public static int HighScore { get; set; } = 0;
        public static bool IsGameOver { get; set; } = false;
        public static bool IsGameOverActual { get; set; } = false;
        public static bool VerboseLogging { get; set; } = false;

        // Active powerup states
        public static bool HasShield { get; private set; }
        public static int InvincibilityTimer { get; private set; }
        public static int TimeSlowTimer { get; private set; }
        public static int TurboTimer { get; private set; }
        public static int MultiplierTimer { get; private set; }
        public static int GoldRushTimer { get; private set; }
        public static int MagnetTimer { get; private set; }

        public static float BaseGameSpeed { get; private set; } = 10f;
        public static float EffectiveGameSpeed
        {
            get
            {
                float speed = BaseGameSpeed;
                if (TimeSlowTimer > 0) speed *= 0.55f;
                if (TurboTimer > 0) speed *= 1.45f;
                return speed;
            }
        }

        public static float ScoreMultiplier
        {
            get
            {
                float mult = 1f;
                if (MultiplierTimer > 0) mult *= 2f;
                if (TurboTimer > 0) mult *= 2f;
                return mult;
            }
        }

        private static float score = 0f;
        private static float[] state = new float[StateSize];

        private static float pendingEventReward = 0f;
        private static bool aerialNearby = false;

        private const float MinBaseSpeed = 10f;
        private const float MaxBaseSpeed = 20f;
        private const float MagnetRadius = 320f;
        private const float MagnetPullSpeed = 18f;

        private static Random rng = new Random();

        private static int framesSinceLastObstacle = 0;
        private static int nextObstacleDelay = 70;
        private static int framesSinceLastPlatform = 0;
        private static int nextPlatformDelay = 120;
        private static int framesSinceLastPowerup = 0;
        private static int nextPowerupDelay = 150;
        private static int framesSinceLastCoinArc = 0;
        private static int nextCoinArcDelay = 95;
        private static int goldRushSpawnCounter = 0;
        private static int framesSinceLastDeath = 0;
        private static int survivalFrames = 0;
        private const float FramesToMaxSpeed = 12000f; // ~3.3 minutes at 60 FPS (10 -> 20)

        public static void Initialize(float screenWidth, float screenHeight, int? seed = null)
        {
            float screenWidthByTwo = screenWidth / 2f;
            float screenHeightByFour = screenHeight / 4f;

            GroundY = -screenHeightByFour + 40f;
            SpawnX = screenWidthByTwo + 40f;
            rng = seed.HasValue ? new Random(seed.Value) : new Random();

            Reset();
        }

        public static void Reset()
        {
            obstacles.Clear();
            platforms.Clear();
            collectibles.Clear();

            score = 0f;
            BaseGameSpeed = MinBaseSpeed;
            IsGameOver = false;
            IsGameOverActual = false;
            pendingEventReward = 0f;

            HasShield = false;
            InvincibilityTimer = 0;
            TimeSlowTimer = 0;
            TurboTimer = 0;
            MultiplierTimer = 0;
            GoldRushTimer = 0;
            MagnetTimer = 0;

            framesSinceLastObstacle = 0;
            nextObstacleDelay = rng.Next(45, 95);
            framesSinceLastPlatform = 0;
            nextPlatformDelay = rng.Next(80, 170);
            framesSinceLastPowerup = 0;
            nextPowerupDelay = rng.Next(90, 180);
            framesSinceLastCoinArc = 0;
            nextCoinArcDelay = rng.Next(60, 130);
            goldRushSpawnCounter = 0;
            framesSinceLastDeath = 0;
            survivalFrames = 0;

            Player.Reset();
            UpdateState();
        }

        public static void Update()
        {
            if (IsGameOver)
            {
                framesSinceLastDeath++;
                if (framesSinceLastDeath > 50 && !IsGameOverActual)
                {
                    IsGameOver = false;
                    framesSinceLastDeath = 0;
                }
            }

            // Tick active powerup timers
            if (InvincibilityTimer > 0) InvincibilityTimer--;
            if (TimeSlowTimer > 0) TimeSlowTimer--;
            if (TurboTimer > 0) TurboTimer--;
            if (MultiplierTimer > 0) MultiplierTimer--;
            if (GoldRushTimer > 0) GoldRushTimer--;
            if (MagnetTimer > 0) MagnetTimer--;

            // Ramp base speed very gradually with survival time (~3.3 min to reach max speed)
            survivalFrames++;
            float speedProgress = Math.Clamp(survivalFrames / FramesToMaxSpeed, 0f, 1f);
            BaseGameSpeed = MinBaseSpeed + (MaxBaseSpeed - MinBaseSpeed) * speedProgress;
            float speed = EffectiveGameSpeed;
            float mult = ScoreMultiplier;

            score += 0.015f * mult;

            // Spawning
            framesSinceLastObstacle++;
            if (framesSinceLastObstacle >= nextObstacleDelay)
            {
                SpawnObstacle();
                framesSinceLastObstacle = 0;
                float speedScale = MinBaseSpeed / Math.Max(MinBaseSpeed, BaseGameSpeed);
                int minDelay = Math.Max(34, (int)(52 * speedScale));
                int maxDelay = Math.Max(75, (int)(135 * speedScale));
                nextObstacleDelay = rng.Next(minDelay, maxDelay);
            }

            framesSinceLastPlatform++;
            if (framesSinceLastPlatform >= nextPlatformDelay)
            {
                SpawnPlatform();
                framesSinceLastPlatform = 0;
                nextPlatformDelay = rng.Next(110, 220);
            }

            framesSinceLastPowerup++;
            if (framesSinceLastPowerup >= nextPowerupDelay)
            {
                SpawnRandomPowerup();
                framesSinceLastPowerup = 0;
                nextPowerupDelay = rng.Next(130, 260);
            }

            if (GoldRushTimer > 0)
            {
                goldRushSpawnCounter++;
                if (goldRushSpawnCounter >= 12)
                {
                    SpawnCoinArc(count: 4);
                    goldRushSpawnCounter = 0;
                }
            }
            else
            {
                framesSinceLastCoinArc++;
                if (framesSinceLastCoinArc >= nextCoinArcDelay)
                {
                    SpawnCoinArc(count: rng.Next(3, 6));
                    framesSinceLastCoinArc = 0;
                    nextCoinArcDelay = rng.Next(90, 175);
                }
            }

            // Move platforms & prune offscreen
            for (int i = platforms.Count - 1; i >= 0; i--)
            {
                platforms[i].PosX1 -= speed;
                platforms[i].PosX2 -= speed;
                if (platforms[i].PosX2 < -SpawnX - 100f)
                {
                    platforms.RemoveAt(i);
                }
            }

            // Move & check collectibles (with Magnet pull)
            float pX = Player.PosX;
            float pY = Player.CenterY;
            float pLeft = pX - Player.HalfWidth;
            float pRight = pX + Player.HalfWidth;
            float pBottom = Player.BottomY;
            float pTop = Player.TopY;

            for (int i = collectibles.Count - 1; i >= 0; i--)
            {
                Collectible c = collectibles[i];
                c.PosX -= speed;

                if (MagnetTimer > 0)
                {
                    float dx = pX - c.PosX;
                    float dy = pY - c.PosY;
                    float distSq = dx * dx + dy * dy;
                    if (distSq < MagnetRadius * MagnetRadius && distSq > 1f)
                    {
                        float dist = MathF.Sqrt(distSq);
                        c.PosX += (dx / dist) * MagnetPullSpeed;
                        c.PosY += (dy / dist) * MagnetPullSpeed;
                    }
                }

                // Circle vs Player AABB overlap
                float closestX = Math.Clamp(c.PosX, pLeft, pRight);
                float closestY = Math.Clamp(c.PosY, pBottom, pTop);
                float ddx = c.PosX - closestX;
                float ddy = c.PosY - closestY;

                if (ddx * ddx + ddy * ddy <= c.Radius * c.Radius)
                {
                    ApplyCollectible(c.Type, mult);
                    collectibles.RemoveAt(i);
                    continue;
                }

                if (c.PosX < -SpawnX - 60f)
                {
                    collectibles.RemoveAt(i);
                }
            }

            // Move & check obstacles
            bool died = false;
            for (int i = obstacles.Count - 1; i >= 0; i--)
            {
                Obstacle o = obstacles[i];

                bool overlapX = pRight > o.PosX1 && pLeft < o.PosX2;
                bool overlapY = pTop > o.BottomY && pBottom < o.TopY;

                if (overlapX && overlapY)
                {
                    if (InvincibilityTimer > 0)
                    {
                        // Smash obstacle for bonus higher than normal clear!
                        pendingEventReward += 1.00f;
                        score += 5f * mult;
                        obstacles.RemoveAt(i);
                        continue;
                    }

                    if (HasShield)
                    {
                        HasShield = false;
                        pendingEventReward += 0.20f;
                        obstacles.RemoveAt(i);
                        continue;
                    }

                    // Fatal collision
                    if (Score > HighScore) { HighScore = Score; }
                    ResetEpisodeOnDeath();
                    died = true;
                    break;
                }

                o.PosX1 -= speed;
                o.PosX2 -= speed;

                if (!o.Passed && o.PosX2 <= pLeft)
                {
                    o.Passed = true;
                    pendingEventReward += 0.80f;
                    score += 2f * mult;
                }

                if (o.PosX2 < -SpawnX - 100f)
                {
                    obstacles.RemoveAt(i);
                }
            }

            if (!died)
            {
                UpdateState();
            }
        }

        private static void ResetEpisodeOnDeath()
        {
            obstacles.Clear();
            platforms.Clear();
            collectibles.Clear();

            score = 0f;
            BaseGameSpeed = MinBaseSpeed;
            pendingEventReward = 0f;

            HasShield = false;
            InvincibilityTimer = 0;
            TimeSlowTimer = 0;
            TurboTimer = 0;
            MultiplierTimer = 0;
            GoldRushTimer = 0;
            MagnetTimer = 0;

            framesSinceLastObstacle = 0;
            nextObstacleDelay = rng.Next(45, 95);
            framesSinceLastPlatform = 0;
            nextPlatformDelay = rng.Next(80, 170);
            framesSinceLastPowerup = 0;
            nextPowerupDelay = rng.Next(90, 180);
            framesSinceLastCoinArc = 0;
            nextCoinArcDelay = rng.Next(60, 130);
            goldRushSpawnCounter = 0;
            survivalFrames = 0;

            IsGameOver = true;
            IsGameOverActual = true;
            Player.Reset();
            UpdateState();
        }

        private static void ApplyCollectible(CollectibleType type, float mult)
        {
            switch (type)
            {
                case CollectibleType.Coin:
                    pendingEventReward += 0.15f;
                    score += 3f * mult;
                    break;

                case CollectibleType.JetpackFuel:
                    Player.AddJetpackFuel(90f);
                    pendingEventReward += 0.25f;
                    score += 5f * mult;
                    break;

                case CollectibleType.Shield:
                    HasShield = true;
                    pendingEventReward += 0.25f;
                    score += 5f * mult;
                    break;

                case CollectibleType.Invincibility:
                    InvincibilityTimer = InvincibilityDuration;
                    pendingEventReward += 0.30f;
                    score += 5f * mult;
                    break;

                case CollectibleType.TimeSlow:
                    TimeSlowTimer = TimeSlowDuration;
                    pendingEventReward += 0.20f;
                    score += 5f * mult;
                    break;

                case CollectibleType.Turbo:
                    TurboTimer = TurboDuration;
                    pendingEventReward += 0.25f;
                    score += 5f * mult;
                    break;

                case CollectibleType.ScoreMultiplier:
                    MultiplierTimer = MultiplierDuration;
                    pendingEventReward += 0.25f;
                    score += 5f * mult;
                    break;

                case CollectibleType.GoldRush:
                    GoldRushTimer = GoldRushDuration;
                    goldRushSpawnCounter = 0;
                    pendingEventReward += 0.30f;
                    score += 5f * mult;
                    break;

                case CollectibleType.Magnet:
                    MagnetTimer = MagnetDuration;
                    pendingEventReward += 0.25f;
                    score += 5f * mult;
                    break;
            }
        }

        private static void SpawnObstacle()
        {
            float spawnX = SpawnX + rng.Next(0, 60);
            bool spawnAerial = rng.NextDouble() < 0.35;

            if (spawnAerial)
            {
                float width = rng.Next(65, 115);
                float height = rng.Next(34, 52);
                // 50px above ground surface: ducking player (height 40) fits cleanly underneath
                float bottomY = GroundSurfaceY + rng.Next(48, 72);
                obstacles.Add(new Obstacle(spawnX, width, bottomY, height, isAerial: true));
            }
            else
            {
                float width = rng.Next(60, 145);
                float height = rng.Next(26, 76);
                obstacles.Add(new Obstacle(spawnX, width, GroundSurfaceY, height, isAerial: false));
            }
        }

        private static void SpawnPlatform()
        {
            float spawnX = SpawnX + rng.Next(20, 100);
            float width = rng.Next(150, 270);
            float topY = GroundSurfaceY + rng.Next(95, 165);
            platforms.Add(new Platform(spawnX, width, topY));

            // Place a line of coins on top of the platform half the time
            if (rng.NextDouble() < 0.65)
            {
                int coins = 3;
                float spacing = width / (coins + 1);
                for (int i = 1; i <= coins; i++)
                {
                    collectibles.Add(new Collectible(spawnX + spacing * i, topY + 26f, CollectibleType.Coin));
                }
            }
        }

        private static void SpawnRandomPowerup()
        {
            // Powerups are enum values 1..8
            var type = (CollectibleType)rng.Next(1, 9);
            float spawnX = SpawnX + rng.Next(20, 100);
            float posY = GroundSurfaceY + rng.Next(45, 210);
            collectibles.Add(new Collectible(spawnX, posY, type));
        }

        private static void SpawnCoinArc(int count)
        {
            float startX = SpawnX + rng.Next(10, 60);
            float baseY = GroundSurfaceY + rng.Next(45, 180);
            float arcHeight = rng.Next(0, 55);

            for (int i = 0; i < count; i++)
            {
                float t = count > 1 ? (float)i / (count - 1) : 0.5f;
                float yOffset = MathF.Sin(t * MathF.PI) * arcHeight;
                collectibles.Add(new Collectible(startX + i * 38f, baseY + yOffset, CollectibleType.Coin));
            }
        }

        private static void UpdateState()
        {
            float maxDist = SpawnX + 120f;
            float groundSurface = GroundSurfaceY;

            // Player features (0..6)
            state[0] = Math.Clamp((Player.PosY - GroundY) / 340f, 0f, 1f);
            state[1] = Math.Clamp((Player.VelocityY + 30f) / 60f, 0f, 1f);
            state[2] = Player.IsGrounded ? 1f : 0f;
            state[3] = Player.IsDucking ? 1f : 0f;
            state[4] = Player.CanDoubleJump ? 1f : 0f;
            state[5] = Math.Clamp(Player.JetpackFuel / Player.MaxJetpackFuel, 0f, 1f);
            state[6] = HasShield ? 1f : 0f;

            // Active timed powerups (7..12)
            state[7] = (float)InvincibilityTimer / InvincibilityDuration;
            state[8] = (float)TimeSlowTimer / TimeSlowDuration;
            state[9] = (float)TurboTimer / TurboDuration;
            state[10] = (float)MultiplierTimer / MultiplierDuration;
            state[11] = (float)GoldRushTimer / GoldRushDuration;
            state[12] = (float)MagnetTimer / MagnetDuration;

            // Next 2 Obstacles (13..16 = nearest, 17..20 = 2nd nearest)
            state[13] = 1f; state[14] = 0f; state[15] = 0f; state[16] = 0f;
            state[17] = 1f; state[18] = 0f; state[19] = 0f; state[20] = 0f;
            NextObstacleX = SpawnX;
            aerialNearby = false;

            Obstacle firstObs = null;
            Obstacle secondObs = null;
            float firstDist = float.MaxValue;
            float secondDist = float.MaxValue;
            for (int i = 0; i < obstacles.Count; i++)
            {
                Obstacle o = obstacles[i];
                if (o.PosX2 <= Player.PosX - Player.HalfWidth) continue;

                if (o.PosX1 < firstDist)
                {
                    secondObs = firstObs;
                    secondDist = firstDist;
                    firstObs = o;
                    firstDist = o.PosX1;
                }
                else if (o.PosX1 < secondDist)
                {
                    secondObs = o;
                    secondDist = o.PosX1;
                }
            }
            if (firstObs != null)
            {
                state[13] = Math.Clamp(firstObs.PosX1 / maxDist, 0f, 1f);
                state[14] = Math.Clamp((firstObs.BottomY - groundSurface) / 120f, 0f, 1f);
                state[15] = Math.Clamp(firstObs.Width / 160f, 0f, 1f);
                state[16] = Math.Clamp(firstObs.Height / 85f, 0f, 1f);
                NextObstacleX = firstObs.PosX1;
                aerialNearby = firstObs.IsAerial && firstObs.PosX1 < 220f;
            }
            if (secondObs != null)
            {
                state[17] = Math.Clamp(secondObs.PosX1 / maxDist, 0f, 1f);
                state[18] = Math.Clamp((secondObs.BottomY - groundSurface) / 120f, 0f, 1f);
                state[19] = Math.Clamp(secondObs.Width / 160f, 0f, 1f);
                state[20] = Math.Clamp(secondObs.Height / 85f, 0f, 1f);
            }

            // Next Platform (21..23)
            state[21] = 1f;
            state[22] = 0f;
            state[23] = 0f;

            Platform nearestPlatform = null;
            float bestPlatDist = float.MaxValue;
            for (int i = 0; i < platforms.Count; i++)
            {
                Platform p = platforms[i];
                if (p.PosX2 > Player.PosX - Player.HalfWidth && p.PosX1 < bestPlatDist)
                {
                    bestPlatDist = p.PosX1;
                    nearestPlatform = p;
                }
            }
            if (nearestPlatform != null)
            {
                state[21] = Math.Clamp(nearestPlatform.PosX1 / maxDist, 0f, 1f);
                state[22] = Math.Clamp((nearestPlatform.TopY - groundSurface) / 200f, 0f, 1f);
                state[23] = Math.Clamp(nearestPlatform.Width / 280f, 0f, 1f);
            }

            // Next Collectible (24..34: posX, posY + 9 one-hot type flags)
            state[24] = 1f;
            state[25] = 0f;
            for (int k = 26; k <= 34; k++) state[k] = 0f;

            Collectible nearestCollectible = null;
            float bestColDist = float.MaxValue;
            for (int i = 0; i < collectibles.Count; i++)
            {
                Collectible c = collectibles[i];
                if (c.PosX + c.Radius > Player.PosX - Player.HalfWidth && c.PosX < bestColDist)
                {
                    bestColDist = c.PosX;
                    nearestCollectible = c;
                }
            }
            if (nearestCollectible != null)
            {
                state[24] = Math.Clamp(nearestCollectible.PosX / maxDist, 0f, 1f);
                state[25] = Math.Clamp((nearestCollectible.PosY - groundSurface) / 300f, 0f, 1f);
                state[26 + (int)nearestCollectible.Type] = 1f;
            }

            // Effective game speed (35)
            state[35] = Math.Clamp(EffectiveGameSpeed / 30f, 0f, 1f);
        }

        public static float[] GetCurrentState()
        {
            return (float[])state.Clone();
        }

        public static float CalculateReward(bool isGameOver, int action, bool actionSucceeded)
        {
            if (isGameOver)
            {
                IsGameOverActual = false;
                pendingEventReward = 0f;
                if (VerboseLogging) Console.WriteLine("Reward: -2.0");
                return -2.0f;
            }

            float reward = 0.01f + pendingEventReward;
            pendingEventReward = 0f;

            // Gentle action shaping to discourage button mashing
            if (action == 1)
            {
                reward -= actionSucceeded ? 0.015f : 0.005f;
            }
            else if (action == 2 && Player.IsDucking && !aerialNearby)
            {
                reward -= 0.003f;
            }
            else if (action == 3)
            {
                reward -= actionSucceeded ? 0.004f : 0.008f;
            }

            if (VerboseLogging) Console.WriteLine($"Reward: {reward:F3}");
            return reward;
        }
    }
}
