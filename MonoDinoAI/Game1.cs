using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using MonoUtils;
using MonoUtils.Graphics;
using MonoUtils.Input;
using MonoUtils.Utility;
using System;

namespace MonoDinoAI
{
    public class Game1 : Game
    {
        private readonly GraphicsDeviceManager graphics;
        private Sprites sprites;
        private SpriteFont font;
        private Shapes shapes;
        private Camera camera;
        private Screen screen;
        private readonly UtilsKeyboard keyboard = new UtilsKeyboard();
        private readonly UtilsMouse mouse = new UtilsMouse();

        private float screenWidthByTwo;
        private float screenHeightByTwo;
        private float screenHeightByFour;

        private readonly SharedMemoryClient shmClient;
        private Texture2D smileyTexture;
        private int visualTick = 0;

        public Game1(SharedMemoryClient shmClient = null)
        {
            this.shmClient = shmClient;
            graphics = new GraphicsDeviceManager(this);
            graphics.SynchronizeWithVerticalRetrace = true;
            Content.RootDirectory = "Content";
            IsMouseVisible = true;
            IsFixedTimeStep = true;
        }

        protected override void Initialize()
        {
            graphics.PreferredBackBufferWidth = 1280;
            graphics.PreferredBackBufferHeight = 720;
            graphics.ApplyChanges();

            sprites = new Sprites(this);
            shapes = new Shapes(this);
            screen = new Screen(this, 1280, 720);
            camera = new Camera(screen);

            screenWidthByTwo = screen.Width / 2f;
            screenHeightByTwo = screen.Height / 2f;
            screenHeightByFour = screen.Height / 4f;

            World.Initialize(screen.Width, screen.Height);

            if (shmClient != null)
            {
                Window.Title = "MonoDinoAI - Inference";
                shmClient.SendStep(World.GetCurrentState(), 0f, false, hasTransition: false);
            }
            else
            {
                Window.Title = "MonoDinoAI - Manual Play (Space=Jump, Down/S=Duck, Shift/W=Jetpack)";
            }

            base.Initialize();
        }

        protected override void LoadContent()
        {
            font = Content.Load<SpriteFont>("DefaultFont");
            sprites.Font = font;
            smileyTexture = Content.Load<Texture2D>("smiley");
        }

        protected override void Update(GameTime gameTime)
        {
            visualTick++;
            keyboard.Update();
            mouse.Update();

            if (keyboard.IsKeyClicked(Keys.Escape))
            {
                this.Exit();
                return;
            }
            if (keyboard.IsKeyClicked(Keys.F))
            {
                this.screen.ToggleFullScreen(this.graphics);
            }

            if (shmClient != null)
            {
                if (!shmClient.WaitForAction(out int action))
                {
                    this.Exit();
                    return;
                }

                bool actionSucceeded = Player.ApplyAction(action);
                Player.Update(World.platforms);
                World.Update();

                bool isDone = World.IsGameOverActual;
                float reward = World.CalculateReward(isDone, action, actionSucceeded);
                shmClient.SendStep(World.GetCurrentState(), reward, isDone, hasTransition: true);
            }
            else
            {
                int manualAction = 0;
                if (keyboard.IsKeyDown(Keys.LeftShift) || keyboard.IsKeyDown(Keys.RightShift) || keyboard.IsKeyDown(Keys.W))
                {
                    manualAction = 3; // Jetpack
                }
                else if (keyboard.IsKeyDown(Keys.Down) || keyboard.IsKeyDown(Keys.S))
                {
                    manualAction = 2; // Duck / Fast-fall
                }
                else if (keyboard.IsKeyClicked(Keys.Space) || keyboard.IsKeyClicked(Keys.Up))
                {
                    manualAction = 1; // Jump / Double-jump
                }

                Player.ApplyAction(manualAction);
                Player.Update(World.platforms);
                World.Update();
            }

            base.Update(gameTime);
        }

        protected override void OnExiting(object sender, ExitingEventArgs args)
        {
            shmClient?.RequestShutdown();
            shmClient?.Dispose();
            base.OnExiting(sender, args);
        }

        private Color GetSkyColor()
        {
            if (World.InvincibilityTimer > 0)
            {
                return (visualTick / 6) % 2 == 0 ? new Color(75, 45, 120) : new Color(110, 50, 110);
            }
            if (World.TurboTimer > 0) return new Color(140, 75, 65);
            if (World.TimeSlowTimer > 0) return new Color(65, 115, 155);
            if (World.GoldRushTimer > 0) return new Color(120, 105, 55);
            return Color.CornflowerBlue;
        }

        private static (Color color, string label) GetCollectibleVisual(CollectibleType type)
        {
            return type switch
            {
                CollectibleType.Coin => (Color.Gold, ""),
                CollectibleType.JetpackFuel => (Color.Cyan, "FUEL"),
                CollectibleType.Shield => (Color.DodgerBlue, "SHLD"),
                CollectibleType.Invincibility => (Color.Magenta, "STAR"),
                CollectibleType.TimeSlow => (Color.LightSkyBlue, "SLOW"),
                CollectibleType.Turbo => (Color.OrangeRed, "FAST"),
                CollectibleType.ScoreMultiplier => (Color.MediumPurple, "2X"),
                CollectibleType.GoldRush => (Color.Yellow, "GOLD"),
                CollectibleType.Magnet => (Color.HotPink, "MAG"),
                _ => (Color.White, "?")
            };
        }

        protected override void Draw(GameTime gameTime)
        {
            screen.Set();
            GraphicsDevice.Clear(GetSkyColor());

            // 1. Draw world geometry (ground, platforms, obstacles, collectibles, effects)
            shapes.Begin(camera);

            // Ground
            shapes.DrawRectangle(-screenWidthByTwo, -screenHeightByTwo, screen.Width, screenHeightByFour, Color.SaddleBrown);

            // Distance indicator line to next obstacle
            shapes.DrawLine(new Vector2(0, World.GroundY - 50f), new Vector2(World.NextObstacleX, World.GroundY - 50f), 4f, Color.Blue);

            // Elevated platforms
            foreach (Platform platform in World.platforms)
            {
                shapes.DrawRectangle(platform.PosX1, platform.BottomY, platform.Width, platform.Thickness, Color.ForestGreen);
            }

            // Obstacles (Red = ground, Purple = aerial drone)
            foreach (Obstacle obstacle in World.obstacles)
            {
                Color obsColor = obstacle.IsAerial ? Color.MediumVioletRed : Color.Crimson;
                shapes.DrawRectangle(obstacle.PosX1, obstacle.BottomY, obstacle.Width, obstacle.Height, obsColor);
            }

            // Collectibles
            foreach (Collectible c in World.collectibles)
            {
                var (color, _) = GetCollectibleVisual(c.Type);
                float size = c.Radius * 2f;
                shapes.DrawRectangle(c.PosX - c.Radius, c.PosY - c.Radius, size, size, color);
            }

            // Jetpack flame beneath player
            if (Player.IsJetpacking)
            {
                float flameH = 20f + (visualTick % 3) * 8f;
                shapes.DrawRectangle(Player.PosX - 12f, Player.BottomY - flameH, 24f, flameH, Color.Orange);
                shapes.DrawRectangle(Player.PosX - 6f, Player.BottomY - flameH * 0.6f, 12f, flameH * 0.6f, Color.Yellow);
            }

            // Shield aura around player
            if (World.HasShield)
            {
                float pad = 8f;
                float h = (Player.TopY - Player.BottomY) + pad * 2f;
                shapes.DrawRectangle(Player.PosX - Player.HalfWidth - pad, Player.BottomY - pad, (Player.HalfWidth + pad) * 2f, h, new Color(30, 144, 255, 110));
            }

            // HUD Jetpack fuel bar (top-left below High Score)
            if (Player.JetpackFuel > 0f)
            {
                float barX = -screenWidthByTwo + 50f;
                float barY = screenHeightByTwo - 120f;
                float fill = (Player.JetpackFuel / Player.MaxJetpackFuel) * 140f;
                shapes.DrawRectangle(barX, barY, 140f, 14f, new Color(0, 0, 0, 140));
                shapes.DrawRectangle(barX, barY, fill, 14f, Color.Cyan);
            }

            shapes.End();

            // 2. Draw player sprite & text HUD
            sprites.Begin(camera, false);

            Color playerTint = Color.White;
            if (World.InvincibilityTimer > 0)
            {
                playerTint = (visualTick / 4) % 2 == 0 ? Color.Gold : Color.Magenta;
            }
            else if (World.TurboTimer > 0)
            {
                playerTint = Color.Orange;
            }

            Vector2 playerScale = Player.IsDucking ? new Vector2(5.5f, 2.5f) : new Vector2(5f, 5f);
            float drawY = Player.IsDucking ? Player.BottomY + 20f : Player.PosY;
            sprites.Draw(smileyTexture, null, new Vector2(8, 8), new Vector2(Player.PosX, drawY), 0, playerScale, playerTint);

            // Powerup labels
            foreach (Collectible c in World.collectibles)
            {
                var (_, label) = GetCollectibleVisual(c.Type);
                if (!string.IsNullOrEmpty(label))
                {
                    sprites.DrawString(label, new Vector2(c.PosX - 20f, c.PosY + c.Radius + 18f), Color.White);
                }
            }

            // Score / Speed / Multiplier HUD
            string multSuffix = World.ScoreMultiplier > 1f ? $"  ({World.ScoreMultiplier:0}x!)" : "";
            sprites.DrawString($"Score: {World.Score}{multSuffix}", new Vector2(-screenWidthByTwo + 50, screenHeightByTwo - 45), Color.White);
            sprites.DrawString($"High Score: {World.HighScore}", new Vector2(-screenWidthByTwo + 50, screenHeightByTwo - 70), Color.White);
            sprites.DrawString($"Speed: {World.EffectiveGameSpeed:F1}", new Vector2(-screenWidthByTwo + 50, screenHeightByTwo - 95), Color.White);

            // Active powerup timers (top-right)
            float hudY = screenHeightByTwo - 45f;
            float hudX = screenWidthByTwo - 210f;
            if (World.IsGameOver) { sprites.DrawString("GAME OVER!", new Vector2(hudX, hudY), Color.Red); hudY -= 24f; }
            if (World.HasShield) { sprites.DrawString("SHIELD READY", new Vector2(hudX, hudY), Color.DeepSkyBlue); hudY -= 22f; }
            if (World.InvincibilityTimer > 0) { sprites.DrawString($"STAR: {World.InvincibilityTimer / 60f:F1}s", new Vector2(hudX, hudY), Color.Magenta); hudY -= 22f; }
            if (World.TimeSlowTimer > 0) { sprites.DrawString($"SLOW: {World.TimeSlowTimer / 60f:F1}s", new Vector2(hudX, hudY), Color.LightSkyBlue); hudY -= 22f; }
            if (World.TurboTimer > 0) { sprites.DrawString($"FAST 2x: {World.TurboTimer / 60f:F1}s", new Vector2(hudX, hudY), Color.Orange); hudY -= 22f; }
            if (World.MultiplierTimer > 0) { sprites.DrawString($"2X SCORE: {World.MultiplierTimer / 60f:F1}s", new Vector2(hudX, hudY), Color.Violet); hudY -= 22f; }
            if (World.GoldRushTimer > 0) { sprites.DrawString($"GOLD RUSH: {World.GoldRushTimer / 60f:F1}s", new Vector2(hudX, hudY), Color.Gold); hudY -= 22f; }
            if (World.MagnetTimer > 0) { sprites.DrawString($"MAGNET: {World.MagnetTimer / 60f:F1}s", new Vector2(hudX, hudY), Color.HotPink); }

            sprites.End();

            screen.Unset();
            screen.Present(sprites);

            base.Draw(gameTime);
        }
    }
}
