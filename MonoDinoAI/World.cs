using System;
using System.Collections.Generic;

namespace MonoDinoAI
{
    public static class World
    {
        public static float GroundY;
        public static List<Obstacle> obstacles = new List<Obstacle>();
        public static int Score { get { return (int)score; } }
        public static int HighScore { get; set; } = 0;
        public static bool IsGameOver { get; set; } = false;
        public static bool IsGameOverActual { get; set; } = false;
        public static float SpawnX { get; set; }
        public static float NextObstacleX { get; set; }
        public static bool VerboseLogging { get; set; } = false;

        private static float score = 0f;
        private static float[] state = new float[6] { 1f, 0f, 0f, 0.5f, 0f, 0.5f };

        private static bool crossedOverObstacle = false;

        private static readonly float spawnWidthMin = 100f;
        private static readonly float spawnWidthMax = 161f;
        private static readonly float spawnHeightMin = 20f;
        private static readonly float spawnHeightMax = 61f;

        private static float gameSpeed = 10f;
        private static readonly float maxGameSpeed = 20f;

        private static Random rng = new Random();

        private static int framesSinceLastSpawn = 0;
        private static int framesSinceLastDeath = 0;

        public static void Initialize(float screenWidth, float screenHeight, int? seed = null)
        {
            float screenWidthByTwo = screenWidth / 2f;
            float screenHeightByFour = screenHeight / 4f;

            GroundY = -screenHeightByFour + 40f;
            SpawnX = screenWidthByTwo + 20f;
            rng = seed.HasValue ? new Random(seed.Value) : new Random();

            Reset();
        }

        public static void Reset()
        {
            obstacles.Clear();
            score = 0f;
            IsGameOver = false;
            IsGameOverActual = false;
            crossedOverObstacle = false;
            framesSinceLastSpawn = 0;
            framesSinceLastDeath = 0;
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

            score += 0.01f;
            if (obstacles.Count > 10)
            {
                obstacles.RemoveAt(0);
            }
            if (framesSinceLastSpawn > rng.Next(40, 250))
            {
                SpawnObstacle();
                framesSinceLastSpawn = 0;
            }

            foreach (Obstacle obstacle in obstacles)
            {
                if (obstacle.PosX1 < Player.PosX && obstacle.PosX2 > Player.PosX)
                {
                    if (Player.PosY <= GroundY + obstacle.Height)
                    {
                        if (Score > HighScore) { HighScore = Score; }
                        score = 0f;
                        obstacles.Clear();
                        crossedOverObstacle = false;
                        framesSinceLastSpawn = 0;
                        IsGameOver = true;
                        IsGameOverActual = true;
                        Player.Reset();
                        break;
                    }
                }

                obstacle.PosX1 -= gameSpeed;
                obstacle.PosX2 -= gameSpeed;

                if (!obstacle.Passed && obstacle.PosX2 <= Player.PosX)
                {
                    obstacle.Passed = true;
                    crossedOverObstacle = true;
                }
            }
            framesSinceLastSpawn++;

            UpdateState();
        }

        private static void UpdateState()
        {
            float normalizedVelY = Math.Clamp((Player.VelocityY + 27f) / 54f, 0f, 1f);
            float normalizedPosY = Math.Clamp((Player.PosY - GroundY) / 210f, 0f, 1f);
            float normalizedSpeed = Math.Clamp(gameSpeed / maxGameSpeed, 0f, 1f);

            state = new float[6] { 1f, 0f, 0f, normalizedVelY, normalizedPosY, normalizedSpeed };
            NextObstacleX = SpawnX;

            for (int i = 0; i < obstacles.Count; i++)
            {
                if (obstacles[i].PosX2 > Player.PosX)
                {
                    state[0] = Math.Clamp(obstacles[i].PosX1 / (SpawnX + spawnWidthMin), 0f, 1f);
                    state[1] = Math.Clamp(obstacles[i].Width / spawnWidthMax, 0f, 1f);
                    state[2] = Math.Clamp(obstacles[i].Height / spawnHeightMax, 0f, 1f);
                    NextObstacleX = obstacles[i].PosX1;
                    break;
                }
            }
        }

        public static void SpawnObstacle()
        {
            obstacles.Add(new Obstacle(
                rng.Next((int)SpawnX, (int)(SpawnX + spawnWidthMin)),
                rng.Next((int)spawnWidthMin, (int)spawnWidthMax),
                rng.Next((int)spawnHeightMin, (int)spawnHeightMax)
            ));
        }

        public static float[] GetCurrentState()
        {
            return (float[])state.Clone();
        }

        public static float CalculateReward(bool isGameOver, int action, bool didJump)
        {
            if (isGameOver)
            {
                IsGameOverActual = false;
                crossedOverObstacle = false;
                if (VerboseLogging) Console.WriteLine("Reward: -1.0");
                return -1.0f;
            }

            float reward = 0.01f;

            if (crossedOverObstacle)
            {
                reward += 1.0f;
                crossedOverObstacle = false;
            }

            if (didJump)
            {
                reward -= 0.03f;
            }
            else if (action == 1)
            {
                reward -= 0.005f;
            }

            if (VerboseLogging) Console.WriteLine($"Reward: {reward}");
            return reward;
        }
    }
}
