using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using MonoUtils;
using MonoUtils.Graphics;
using MonoUtils.Input;
using System;
using System.Collections.Generic;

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

        private int visualTick = 0;
        private float groundScroll = 0f;

        // Subtle motion trail (shown only during high-energy states: Jetpack / Turbo / Invincible)
        private const int MaxTrailPoints = 8;
        private readonly Queue<Vector2> playerTrail = new Queue<Vector2>(MaxTrailPoints);

        // Minimalist palette
        private static readonly Color BgColor = new Color(20, 24, 32);          // #141820
        private static readonly Color GroundColor = new Color(30, 36, 48);      // #1E2430
        private static readonly Color GroundLineDefault = new Color(100, 116, 139);
        private static readonly Color TextPrimary = new Color(241, 245, 249);
        private static readonly Color TextMuted = new Color(148, 163, 184);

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

            Window.Title = shmClient != null
                ? "MonoDinoAI - Inference"
                : "MonoDinoAI (Space=Jump, Down/S=Duck, Shift/W=Jetpack)";

            if (shmClient != null)
            {
                shmClient.SendStep(World.GetCurrentState(), 0f, false, hasTransition: false);
            }

            base.Initialize();
        }

        protected override void LoadContent()
        {
            font = Content.Load<SpriteFont>("DefaultFont");
            sprites.Font = font;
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
                    manualAction = 3;
                }
                else if (keyboard.IsKeyDown(Keys.Down) || keyboard.IsKeyDown(Keys.S))
                {
                    manualAction = 2;
                }
                else if (keyboard.IsKeyClicked(Keys.Space) || keyboard.IsKeyClicked(Keys.Up))
                {
                    manualAction = 1;
                }

                Player.ApplyAction(manualAction);
                Player.Update(World.platforms);
                World.Update();
            }

            groundScroll = (groundScroll + World.EffectiveGameSpeed) % 96f;

            bool showTrail = Player.IsJetpacking || World.TurboTimer > 0 || World.InvincibilityTimer > 0;
            if (World.IsGameOver || !showTrail)
            {
                if (playerTrail.Count > 0) playerTrail.Dequeue();
            }
            else
            {
                if (playerTrail.Count >= MaxTrailPoints) playerTrail.Dequeue();
                playerTrail.Enqueue(new Vector2(Player.PosX, Player.CenterY));
            }

            base.Update(gameTime);
        }

        protected override void OnExiting(object sender, ExitingEventArgs args)
        {
            shmClient?.RequestShutdown();
            shmClient?.Dispose();
            base.OnExiting(sender, args);
        }

        private static Color WithAlpha(Color c, float alpha) => c * Math.Clamp(alpha, 0f, 1f);

        private Color GetAccentColor()
        {
            if (World.InvincibilityTimer > 0) return new Color(250, 204, 21); // Warm Gold
            if (World.TurboTimer > 0) return new Color(251, 146, 60);         // Amber
            if (World.TimeSlowTimer > 0) return new Color(56, 189, 248);      // Ice Blue
            if (World.GoldRushTimer > 0) return new Color(234, 179, 8);       // Gold
            return GroundLineDefault;
        }

        private static (Color color, Color rim, string label) GetCollectibleVisual(CollectibleType type)
        {
            return type switch
            {
                CollectibleType.Coin => (new Color(250, 204, 21), new Color(254, 240, 138), ""),
                CollectibleType.JetpackFuel => (new Color(34, 211, 238), new Color(207, 250, 254), "FUEL"),
                CollectibleType.Shield => (new Color(59, 130, 246), new Color(191, 219, 254), "SHLD"),
                CollectibleType.Invincibility => (new Color(250, 204, 21), new Color(254, 249, 195), "STAR"),
                CollectibleType.TimeSlow => (new Color(56, 189, 248), new Color(224, 242, 254), "SLOW"),
                CollectibleType.Turbo => (new Color(249, 115, 22), new Color(254, 215, 170), "FAST"),
                CollectibleType.ScoreMultiplier => (new Color(168, 85, 247), new Color(233, 213, 255), "2X"),
                CollectibleType.GoldRush => (new Color(234, 179, 8), new Color(254, 240, 138), "GOLD"),
                CollectibleType.Magnet => (new Color(244, 114, 182), new Color(252, 231, 243), "MAG"),
                _ => (Color.White, Color.White, "?")
            };
        }

        private void DrawGround()
        {
            Color accent = GetAccentColor();
            float groundHeight = screenHeightByFour;
            float groundCenterY = -screenHeightByTwo + groundHeight * 0.5f;
            float surfaceY = World.GroundSurfaceY;

            // Clean matte ground plane
            shapes.DrawRectangle(new Vector2(0f, groundCenterY), screen.Width, groundHeight, GroundColor);

            // Subtle scrolling ground ticks for sense of motion
            Color tickColor = WithAlpha(new Color(148, 163, 184), 0.14f);
            for (float x = -screenWidthByTwo - 96f; x <= screenWidthByTwo + 96f; x += 96f)
            {
                float gx = x - groundScroll;
                shapes.DrawRectangle(new Vector2(gx, surfaceY - 18f), 18f, 2f, tickColor);
                shapes.DrawRectangle(new Vector2(gx + 44f, surfaceY - 42f), 10f, 2f, WithAlpha(tickColor, 0.65f));
            }

            // Crisp single horizon line
            shapes.DrawLine(new Vector2(-screenWidthByTwo, surfaceY), new Vector2(screenWidthByTwo, surfaceY), 2.5f, accent);
        }

        private void DrawPlatforms()
        {
            foreach (Platform platform in World.platforms)
            {
                float cx = (platform.PosX1 + platform.PosX2) * 0.5f;
                float cy = (platform.BottomY + platform.TopY) * 0.5f;

                shapes.DrawRectangle(new Vector2(cx, cy), platform.Width, platform.Thickness, new Color(45, 58, 72));
                shapes.DrawLine(
                    new Vector2(platform.PosX1, platform.TopY),
                    new Vector2(platform.PosX2, platform.TopY),
                    3f,
                    new Color(52, 211, 153)
                );
            }
        }

        private void DrawObstacles()
        {
            foreach (Obstacle o in World.obstacles)
            {
                float cx = (o.PosX1 + o.PosX2) * 0.5f;
                float cy = (o.BottomY + o.TopY) * 0.5f;

                if (o.IsAerial)
                {
                    // Clean minimalist diamond drone with inner core
                    float bob = MathF.Sin(visualTick * 0.16f + o.PosX1 * 0.02f) * 2.5f;
                    var body = new Transform2D(new Vector2(cx, cy + bob), new Vector2(o.Width * 0.5f, o.Height * 0.52f), 0f);
                    shapes.DrawRegularPolygon(body, 4, new Color(139, 92, 246));
                    shapes.DrawRegularPolygon(body, 4, new Color(196, 181, 253), Shapes.FillMode.Border, 2f);
                    shapes.DrawCircle(new Vector2(cx - o.Width * 0.12f, cy + bob), 5f, new Color(250, 245, 255));
                }
                else
                {
                    // Clean faceted minimalist spikes
                    int spikeCount = Math.Max(2, (int)MathF.Round(o.Width / 34f));
                    float spikeW = o.Width / spikeCount;

                    for (int i = 0; i < spikeCount; i++)
                    {
                        float sx = o.PosX1 + spikeW * (i + 0.5f);
                        float h = o.Height * (i % 2 == 0 ? 1.0f : 0.85f);
                        Vector3 left = new Vector3(sx - spikeW * 0.46f, o.BottomY, 0f);
                        Vector3 right = new Vector3(sx + spikeW * 0.46f, o.BottomY, 0f);
                        Vector3 mid = new Vector3(sx, o.BottomY, 0f);
                        Vector3 apex = new Vector3(sx, o.BottomY + h, 0f);

                        // Left darker facet + right lighter facet (clean flat-shaded geometry)
                        shapes.DrawRectangle(left, apex, apex, mid, new Color(220, 38, 38));
                        shapes.DrawRectangle(mid, apex, apex, right, new Color(248, 113, 113));
                    }
                }
            }
        }

        private void DrawCollectibles()
        {
            foreach (Collectible c in World.collectibles)
            {
                var (color, rim, _) = GetCollectibleVisual(c.Type);
                float bob = MathF.Sin(visualTick * 0.09f + c.PosX * 0.03f) * 3f;
                Vector2 pos = new Vector2(c.PosX, c.PosY + bob);

                // Subtle magnet tether line when pulling
                if (World.MagnetTimer > 0)
                {
                    float dist = Vector2.Distance(pos, new Vector2(Player.PosX, Player.CenterY));
                    if (dist < 320f)
                    {
                        shapes.DrawLine(new Vector2(Player.PosX, Player.CenterY), pos, 1.5f, WithAlpha(new Color(244, 114, 182), 0.35f));
                    }
                }

                if (c.Type == CollectibleType.Coin)
                {
                    float spinWidth = Math.Max(0.32f, MathF.Abs(MathF.Cos(visualTick * 0.09f + c.PosX * 0.02f)));
                    var coinTf = new Transform2D(pos, new Vector2(c.Radius * spinWidth, c.Radius), 0f);
                    shapes.DrawRegularPolygon(coinTf, 8, color);
                    shapes.DrawRegularPolygon(coinTf, 8, rim, Shapes.FillMode.Border, 1.5f);
                    continue;
                }

                // Clean circular powerup badge
                shapes.DrawCircle(pos, c.Radius, new Color(24, 30, 42));
                shapes.DrawCircle(pos, c.Radius, color, Shapes.FillMode.Border, 2.5f);

                switch (c.Type)
                {
                    case CollectibleType.JetpackFuel:
                        shapes.DrawRegularPolygon(new Transform2D(pos + new Vector2(0f, 1.5f), 8f, 0f), 3, rim);
                        break;

                    case CollectibleType.Shield:
                        shapes.DrawRegularPolygon(new Transform2D(pos, 9f, 0f), 6, WithAlpha(color, 0.45f));
                        shapes.DrawRegularPolygon(new Transform2D(pos, 9f, 0f), 6, rim, Shapes.FillMode.Border, 1.8f);
                        break;

                    case CollectibleType.Invincibility:
                        float starAngle = visualTick * 0.05f;
                        shapes.DrawRegularPolygon(new Transform2D(pos, 9.5f, starAngle), 3, rim);
                        shapes.DrawRegularPolygon(new Transform2D(pos, 9.5f, starAngle + MathHelper.Pi), 3, color);
                        break;

                    case CollectibleType.TimeSlow:
                        shapes.DrawCircle(pos, 8f, rim, Shapes.FillMode.Border, 1.8f);
                        shapes.DrawLine(pos, pos + new Vector2(0f, 5f), 1.8f, rim);
                        shapes.DrawLine(pos, pos + new Vector2(4f, 0.5f), 1.8f, color);
                        break;

                    case CollectibleType.Turbo:
                        shapes.DrawLine(pos + new Vector2(-6f, 4.5f), pos + new Vector2(-1f, 0f), 2.2f, rim);
                        shapes.DrawLine(pos + new Vector2(-6f, -4.5f), pos + new Vector2(-1f, 0f), 2.2f, rim);
                        shapes.DrawLine(pos + new Vector2(1f, 4.5f), pos + new Vector2(6f, 0f), 2.2f, rim);
                        shapes.DrawLine(pos + new Vector2(1f, -4.5f), pos + new Vector2(6f, 0f), 2.2f, rim);
                        break;

                    case CollectibleType.ScoreMultiplier:
                        shapes.DrawRegularPolygon(new Transform2D(pos, 8.5f, 0f), 4, color);
                        shapes.DrawRegularPolygon(new Transform2D(pos, 8.5f, 0f), 4, rim, Shapes.FillMode.Border, 1.8f);
                        break;

                    case CollectibleType.GoldRush:
                        shapes.DrawCircle(pos + new Vector2(-4.5f, -2.5f), 4f, color);
                        shapes.DrawCircle(pos + new Vector2(4.5f, -2.5f), 4f, color);
                        shapes.DrawCircle(pos + new Vector2(0f, 4.5f), 4f, rim);
                        break;

                    case CollectibleType.Magnet:
                        shapes.DrawLine(pos + new Vector2(-5.5f, 5.5f), pos + new Vector2(-5.5f, -4.5f), 2.5f, color);
                        shapes.DrawLine(pos + new Vector2(-5.5f, -4.5f), pos + new Vector2(5.5f, -4.5f), 2.5f, color);
                        shapes.DrawLine(pos + new Vector2(5.5f, -4.5f), pos + new Vector2(5.5f, 5.5f), 2.5f, color);
                        shapes.DrawRectangle(pos + new Vector2(-5.5f, 6.5f), 3.5f, 3.5f, rim);
                        shapes.DrawRectangle(pos + new Vector2(5.5f, 6.5f), 3.5f, 3.5f, rim);
                        break;
                }
            }
        }

        private void DrawPlayer()
        {
            Color accent = GetAccentColor();

            // Subtle grounded contact shadow (shrinks with altitude for clean depth cue)
            float heightAboveGround = Math.Max(0f, Player.BottomY - World.GroundSurfaceY);
            float shadowScale = Math.Clamp(1f - heightAboveGround / 280f, 0.25f, 1f);
            shapes.DrawRectangle(
                new Vector2(Player.PosX, World.GroundSurfaceY - 2f),
                52f * shadowScale,
                5f * shadowScale,
                WithAlpha(Color.Black, 0.35f * shadowScale)
            );

            // Subtle energy trail (only during Jetpack / Turbo / Invincibility)
            int idx = 0;
            int total = playerTrail.Count;
            foreach (Vector2 pt in playerTrail)
            {
                float t = (float)(idx + 1) / Math.Max(1, total);
                float offsetX = -(total - idx) * (World.EffectiveGameSpeed * 0.45f);
                shapes.DrawCircle(new Vector2(pt.X + offsetX, pt.Y), 4f + t * 10f, WithAlpha(accent, t * 0.24f));
                idx++;
            }

            // Jetpack flame
            if (Player.IsJetpacking)
            {
                float flicker = MathF.Sin(visualTick * 0.7f) * 5f;
                Vector2 nozzle = new Vector2(Player.PosX, Player.BottomY - 3f);
                var outer = new Transform2D(nozzle + new Vector2(0f, -12f - flicker * 0.3f), new Vector2(12f, 18f + flicker * 0.4f), MathHelper.Pi);
                var inner = new Transform2D(nozzle + new Vector2(0f, -8f - flicker * 0.2f), new Vector2(6.5f, 11f + flicker * 0.25f), MathHelper.Pi);
                shapes.DrawRegularPolygon(outer, 3, new Color(249, 115, 22));
                shapes.DrawRegularPolygon(inner, 3, new Color(254, 240, 138));
            }

            // Clean geometric character body (matches vector world seamlessly!)
            Vector2 center = new Vector2(Player.PosX, Player.CenterY);
            float rx = Player.IsDucking ? 34f : 28f;
            float ry = Player.IsDucking ? 20f : 38f;
            float tilt = Player.IsGrounded ? 0f : Math.Clamp(-Player.VelocityY * 0.01f, -0.22f, 0.22f);

            Color bodyColor = World.InvincibilityTimer > 0
                ? new Color(254, 240, 138)
                : new Color(241, 245, 249);
            Color outlineColor = World.InvincibilityTimer > 0
                ? new Color(234, 179, 8)
                : new Color(51, 65, 85);

            var bodyTf = new Transform2D(center, new Vector2(rx, ry), tilt);
            shapes.DrawRegularPolygon(bodyTf, 24, bodyColor);
            shapes.DrawRegularPolygon(bodyTf, 24, outlineColor, Shapes.FillMode.Border, 2.5f);

            // Expressive eyes (looking forward; narrow slightly when ducking/fast)
            float eyeY = center.Y + (Player.IsDucking ? 3f : 8f);
            float eyeH = Player.IsDucking ? 2.5f : 5.5f;
            Color eyeColor = new Color(15, 23, 42);
            shapes.DrawRectangle(new Vector2(center.X + 7f, eyeY), 4.5f, eyeH, eyeColor);
            shapes.DrawRectangle(new Vector2(center.X + 17f, eyeY), 4.5f, eyeH, eyeColor);

            // Clean shield halo
            if (World.HasShield)
            {
                float r = Player.IsDucking ? 38f : 46f;
                shapes.DrawCircle(center, r, WithAlpha(new Color(59, 130, 246), 0.14f));
                shapes.DrawCircle(center, r, new Color(96, 165, 250), Shapes.FillMode.Border, 2.2f);
            }

            // Clean invincibility golden ring
            if (World.InvincibilityTimer > 0)
            {
                float r = 48f + MathF.Sin(visualTick * 0.2f) * 3f;
                shapes.DrawCircle(center, r, WithAlpha(new Color(250, 204, 21), 0.85f), Shapes.FillMode.Border, 2.5f);
            }

            // Subtle magnet pulse ring
            if (World.MagnetTimer > 0)
            {
                float r = 52f + MathF.Sin(visualTick * 0.14f) * 4f;
                shapes.DrawCircle(center, r, WithAlpha(new Color(244, 114, 182), 0.45f), Shapes.FillMode.Border, 1.5f);
            }
        }

        private void DrawHudShapes(List<(string label, float ratio, Color color)> activeTimers)
        {
            // Slim Jetpack fuel bar (top-left, below text)
            if (Player.JetpackFuel > 0f)
            {
                float barW = 140f;
                float barH = 8f;
                float barLeft = -screenWidthByTwo + 32f;
                float barY = screenHeightByTwo - 108f;
                float fillW = (Player.JetpackFuel / Player.MaxJetpackFuel) * barW;

                shapes.DrawRectangle(new Vector2(barLeft + barW * 0.5f, barY), barW, barH, new Color(30, 41, 59));
                if (fillW > 1f)
                {
                    shapes.DrawRectangle(new Vector2(barLeft + fillW * 0.5f, barY), fillW, barH, new Color(34, 211, 238));
                }
            }

            // Top-right clean slim progress bars (text sits cleanly above each bar)
            float barRightX = screenWidthByTwo - 32f;
            float barWidth = 170f;
            float barHeight = 6f;
            float rowTopY = screenHeightByTwo - 32f;

            for (int i = 0; i < activeTimers.Count; i++)
            {
                var (_, ratio, col) = activeTimers[i];
                float barY = rowTopY - 22f;
                float barLeft = barRightX - barWidth;
                float fillW = Math.Clamp(ratio, 0f, 1f) * barWidth;

                shapes.DrawRectangle(new Vector2(barLeft + barWidth * 0.5f, barY), barWidth, barHeight, new Color(30, 41, 59));
                if (fillW > 1f)
                {
                    shapes.DrawRectangle(new Vector2(barLeft + fillW * 0.5f, barY), fillW, barHeight, col);
                }

                rowTopY -= 40f;
            }
        }

        private List<(string label, float ratio, Color color)> CollectActiveTimers()
        {
            var list = new List<(string, float, Color)>();
            if (World.HasShield) list.Add(("SHIELD", 1f, new Color(59, 130, 246)));
            if (World.InvincibilityTimer > 0) list.Add(($"STAR  {World.InvincibilityTimer / 60f:F1}s", (float)World.InvincibilityTimer / World.InvincibilityDuration, new Color(250, 204, 21)));
            if (World.TimeSlowTimer > 0) list.Add(($"SLOW  {World.TimeSlowTimer / 60f:F1}s", (float)World.TimeSlowTimer / World.TimeSlowDuration, new Color(56, 189, 248)));
            if (World.TurboTimer > 0) list.Add(($"FAST 2x  {World.TurboTimer / 60f:F1}s", (float)World.TurboTimer / World.TurboDuration, new Color(249, 115, 22)));
            if (World.MultiplierTimer > 0) list.Add(($"2X  {World.MultiplierTimer / 60f:F1}s", (float)World.MultiplierTimer / World.MultiplierDuration, new Color(168, 85, 247)));
            if (World.GoldRushTimer > 0) list.Add(($"GOLD RUSH  {World.GoldRushTimer / 60f:F1}s", (float)World.GoldRushTimer / World.GoldRushDuration, new Color(234, 179, 8)));
            if (World.MagnetTimer > 0) list.Add(($"MAGNET  {World.MagnetTimer / 60f:F1}s", (float)World.MagnetTimer / World.MagnetDuration, new Color(244, 114, 182)));
            return list;
        }

        private void DrawTextCentered(string text, Vector2 centerPos, Color color, float scale = 1f)
        {
            Vector2 size = font.MeasureString(text) * scale;
            // In MonoUtils Y-up Sprites, DrawString draws upward from Y (bottom-left anchor)
            Vector2 pos = new Vector2(centerPos.X - size.X * 0.5f, centerPos.Y - size.Y * 0.5f);
            sprites.DrawString(text, pos, color, scale);
        }

        private void DrawTextRightAligned(string text, float rightX, float bottomY, Color color, float scale = 1f)
        {
            Vector2 size = font.MeasureString(text) * scale;
            sprites.DrawString(text, new Vector2(rightX - size.X, bottomY), color, scale);
        }

        protected override void Draw(GameTime gameTime)
        {
            screen.Set();
            GraphicsDevice.Clear(BgColor);

            var activeTimers = CollectActiveTimers();

            // 1. Vector shapes layer
            GraphicsDevice.BlendState = BlendState.AlphaBlend;
            shapes.Begin(camera);
            DrawGround();
            DrawPlatforms();
            DrawObstacles();
            DrawCollectibles();
            DrawPlayer();
            DrawHudShapes(activeTimers);
            shapes.End();

            // 2. Clean typography layer
            sprites.Begin(camera, false);

            // Powerup labels centered neatly above each orb
            foreach (Collectible c in World.collectibles)
            {
                var (_, rim, label) = GetCollectibleVisual(c.Type);
                if (!string.IsNullOrEmpty(label))
                {
                    float bob = MathF.Sin(visualTick * 0.09f + c.PosX * 0.03f) * 3f;
                    DrawTextCentered(label, new Vector2(c.PosX, c.PosY + bob + c.Radius + 14f), rim, 0.72f);
                }
            }

            // Top-left clean minimalist HUD (no boxes)
            float leftX = -screenWidthByTwo + 32f;
            float topY = screenHeightByTwo - 46f;
            string multSuffix = World.ScoreMultiplier > 1f ? $"  {World.ScoreMultiplier:0}x" : "";
            sprites.DrawString($"SCORE {World.Score}{multSuffix}", new Vector2(leftX, topY), TextPrimary, 0.95f);
            sprites.DrawString($"BEST {World.HighScore}   SPD {World.EffectiveGameSpeed:F0}", new Vector2(leftX, topY - 26f), TextMuted, 0.78f);

            if (Player.JetpackFuel > 0f)
            {
                sprites.DrawString("FUEL", new Vector2(leftX, topY - 50f), new Color(34, 211, 238), 0.7f);
            }

            // Top-right right-aligned timer labels sitting cleanly above their slim bars
            float barRightX = screenWidthByTwo - 32f;
            float rowTopY = screenHeightByTwo - 32f;
            for (int i = 0; i < activeTimers.Count; i++)
            {
                var (label, _, col) = activeTimers[i];
                DrawTextRightAligned(label, barRightX, rowTopY - 14f, col, 0.75f);
                rowTopY -= 40f;
            }

            if (World.IsGameOver)
            {
                DrawTextCentered("GAME OVER", new Vector2(0f, 95f), new Color(248, 113, 113), 1.35f);
            }

            sprites.End();

            screen.Unset();
            screen.Present(sprites);

            base.Draw(gameTime);
        }
    }
}
