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
        private Texture2D smileyTexture;

        private int visualTick = 0;
        private float bgScroll = 0f;
        private float groundScroll = 0f;

        // Visual trail & background starfield
        private const int MaxTrailPoints = 12;
        private readonly Queue<Vector2> playerTrail = new Queue<Vector2>(MaxTrailPoints);
        private readonly Vector2[] stars = new Vector2[42];
        private readonly float[] starSizes = new float[42];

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

            var starRng = new Random(1337);
            for (int i = 0; i < stars.Length; i++)
            {
                stars[i] = new Vector2(
                    (float)(starRng.NextDouble() * screen.Width - screenWidthByTwo),
                    (float)(starRng.NextDouble() * (screenHeightByTwo + 120f) - 100f)
                );
                starSizes[i] = 1.2f + (float)starRng.NextDouble() * 2.2f;
            }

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

            // Update parallax scroll & player trail
            float spd = World.EffectiveGameSpeed;
            bgScroll += spd * 0.18f;
            groundScroll = (groundScroll + spd) % 80f;

            if (World.IsGameOver)
            {
                playerTrail.Clear();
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

        private Color GetSkyColor()
        {
            if (World.InvincibilityTimer > 0)
            {
                return (visualTick / 8) % 2 == 0 ? new Color(28, 16, 52) : new Color(42, 18, 56);
            }
            if (World.TurboTimer > 0) return new Color(42, 18, 28);
            if (World.TimeSlowTimer > 0) return new Color(14, 34, 52);
            if (World.GoldRushTimer > 0) return new Color(40, 34, 16);
            return new Color(15, 20, 36);
        }

        private Color GetAccentColor()
        {
            if (World.InvincibilityTimer > 0) return (visualTick / 5) % 2 == 0 ? Color.Gold : Color.Magenta;
            if (World.TurboTimer > 0) return Color.OrangeRed;
            if (World.TimeSlowTimer > 0) return Color.DeepSkyBlue;
            if (World.GoldRushTimer > 0) return Color.Gold;
            return new Color(56, 189, 248);
        }

        private static (Color color, Color rim, string label) GetCollectibleVisual(CollectibleType type)
        {
            return type switch
            {
                CollectibleType.Coin => (new Color(250, 204, 21), new Color(254, 240, 138), ""),
                CollectibleType.JetpackFuel => (new Color(6, 182, 212), new Color(165, 243, 252), "FUEL"),
                CollectibleType.Shield => (new Color(37, 99, 235), new Color(147, 197, 253), "SHLD"),
                CollectibleType.Invincibility => (new Color(217, 70, 239), new Color(253, 224, 71), "STAR"),
                CollectibleType.TimeSlow => (new Color(56, 189, 248), new Color(224, 242, 254), "SLOW"),
                CollectibleType.Turbo => (new Color(249, 115, 22), new Color(254, 215, 170), "FAST"),
                CollectibleType.ScoreMultiplier => (new Color(147, 51, 234), new Color(233, 213, 255), "2X"),
                CollectibleType.GoldRush => (new Color(234, 179, 8), new Color(254, 249, 195), "GOLD"),
                CollectibleType.Magnet => (new Color(236, 72, 153), new Color(251, 207, 232), "MAG"),
                _ => (Color.White, Color.White, "?")
            };
        }

        private static Color WithAlpha(Color c, float alpha) => c * Math.Clamp(alpha, 0f, 1f);

        private void DrawBackground()
        {
            Color accent = GetAccentColor();
            float horizonY = World.GroundSurfaceY;

            // Subtle horizon glow sun (concentric circles)
            Vector2 sunPos = new Vector2(220f, horizonY + 115f);
            float pulse = MathF.Sin(visualTick * 0.04f) * 4f;
            shapes.DrawCircle(sunPos, 118f + pulse, WithAlpha(accent, 0.08f));
            shapes.DrawCircle(sunPos, 86f + pulse * 0.6f, WithAlpha(accent, 0.14f));
            shapes.DrawCircle(sunPos, 56f, WithAlpha(accent, 0.24f));

            // Twinkling starfield
            for (int i = 0; i < stars.Length; i++)
            {
                float sx = stars[i].X - (bgScroll * 0.25f) % screen.Width;
                if (sx < -screenWidthByTwo) sx += screen.Width;
                float alpha = 0.45f + MathF.Sin(visualTick * 0.06f + i) * 0.28f;
                shapes.DrawCircle(new Vector2(sx, stars[i].Y), starSizes[i], WithAlpha(new Color(220, 235, 255), alpha));
            }

            // Far parallax mountain range (triangular peaks)
            float farStep = 260f;
            float farOffset = (bgScroll * 0.45f) % farStep;
            Color farColor = new Color(24, 32, 56);
            for (float x = -screenWidthByTwo - farStep; x <= screenWidthByTwo + farStep; x += farStep)
            {
                float peakX = x - farOffset;
                float peakH = 120f + MathF.Abs(MathF.Sin(MathF.Round(x / farStep) * 1.7f)) * 70f;
                var tri = new Transform2D(new Vector2(peakX, horizonY + peakH * 0.32f), new Vector2(165f, peakH), 0f);
                shapes.DrawRegularPolygon(tri, 3, farColor);
            }

            // Near parallax hills
            float nearStep = 200f;
            float nearOffset = (bgScroll * 0.9f) % nearStep;
            Color nearColor = new Color(30, 41, 68);
            for (float x = -screenWidthByTwo - nearStep; x <= screenWidthByTwo + nearStep; x += nearStep)
            {
                float peakX = x - nearOffset;
                float peakH = 68f + MathF.Abs(MathF.Cos(MathF.Round(x / nearStep) * 2.3f)) * 45f;
                var tri = new Transform2D(new Vector2(peakX, horizonY + peakH * 0.28f), new Vector2(130f, peakH), 0f);
                shapes.DrawRegularPolygon(tri, 3, nearColor);
            }

            // Speed streaks during Turbo or high speed
            if (World.TurboTimer > 0 || World.EffectiveGameSpeed > 15f)
            {
                int streakCount = World.TurboTimer > 0 ? 10 : 4;
                Color streakColor = World.TurboTimer > 0
                    ? new Color(255, 140, 60, 85)
                    : new Color(200, 230, 255, 45);
                for (int i = 0; i < streakCount; i++)
                {
                    float sy = horizonY + 45f + ((i * 73) % 390);
                    float sx = screenWidthByTwo - ((visualTick * 28f + i * 197f) % (screen.Width + 240f)) + 120f;
                    shapes.DrawLine(new Vector2(sx, sy), new Vector2(sx + 85f, sy), 2f, streakColor);
                }
            }
        }

        private void DrawGround()
        {
            Color accent = GetAccentColor();
            float groundHeight = screenHeightByFour;
            float groundCenterY = -screenHeightByTwo + groundHeight * 0.5f;
            float surfaceY = World.GroundSurfaceY;

            // Main dark slate ground body
            shapes.DrawRectangle(new Vector2(0f, groundCenterY), screen.Width, groundHeight, new Color(18, 24, 38));

            // Horizontal depth grid lines
            shapes.DrawLine(new Vector2(-screenWidthByTwo, surfaceY - 28f), new Vector2(screenWidthByTwo, surfaceY - 28f), 1.5f, WithAlpha(accent, 0.16f));
            shapes.DrawLine(new Vector2(-screenWidthByTwo, surfaceY - 70f), new Vector2(screenWidthByTwo, surfaceY - 70f), 1.5f, WithAlpha(accent, 0.11f));
            shapes.DrawLine(new Vector2(-screenWidthByTwo, surfaceY - 125f), new Vector2(screenWidthByTwo, surfaceY - 125f), 1.5f, WithAlpha(accent, 0.07f));

            // Scrolling perspective ticks on ground
            for (float x = -screenWidthByTwo - 80f; x <= screenWidthByTwo + 80f; x += 80f)
            {
                float gx = x - groundScroll;
                shapes.DrawLine(
                    new Vector2(gx, surfaceY),
                    new Vector2(gx - 55f, -screenHeightByTwo),
                    1.5f,
                    WithAlpha(accent, 0.16f)
                );
            }

            // Glowing neon surface horizon line
            shapes.DrawLine(new Vector2(-screenWidthByTwo, surfaceY), new Vector2(screenWidthByTwo, surfaceY), 4f, accent);
            shapes.DrawLine(new Vector2(-screenWidthByTwo, surfaceY + 2f), new Vector2(screenWidthByTwo, surfaceY + 2f), 1.5f, Color.White);
        }

        private void DrawPlatforms()
        {
            foreach (Platform platform in World.platforms)
            {
                float cx = (platform.PosX1 + platform.PosX2) * 0.5f;
                float cy = (platform.BottomY + platform.TopY) * 0.5f;

                // Dark metallic base + emerald top trim + crisp border
                shapes.DrawRectangle(new Vector2(cx, cy), platform.Width, platform.Thickness, new Color(20, 48, 42));
                shapes.DrawRectangle(new Vector2(cx, cy), platform.Width, platform.Thickness, new Color(16, 185, 129), Shapes.FillMode.Border, 2f);
                shapes.DrawLine(new Vector2(platform.PosX1 + 2f, platform.TopY), new Vector2(platform.PosX2 - 2f, platform.TopY), 3.5f, new Color(52, 211, 153));

                // Underside tech lights
                int dots = Math.Max(2, (int)(platform.Width / 55f));
                float step = platform.Width / (dots + 1);
                for (int i = 1; i <= dots; i++)
                {
                    shapes.DrawCircle(new Vector2(platform.PosX1 + step * i, cy), 2.5f, new Color(110, 231, 183));
                }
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
                    // Sleek cyber-drone: diamond chassis + flapping wing triangles + glowing eye core
                    float flap = MathF.Sin(visualTick * 0.25f + o.PosX1 * 0.02f) * 6f;
                    var body = new Transform2D(new Vector2(cx, cy), new Vector2(o.Width * 0.52f, o.Height * 0.55f), 0f);
                    shapes.DrawRegularPolygon(body, 4, new Color(126, 34, 206));
                    shapes.DrawRegularPolygon(body, 4, new Color(232, 121, 249), Shapes.FillMode.Border, 2.5f);

                    // Top & bottom wing fins
                    shapes.DrawLine(new Vector2(o.PosX1 + 4f, cy + flap), new Vector2(o.PosX2 - 4f, cy - flap), 3f, new Color(192, 132, 252));

                    // Glowing scanner eye
                    float eyePulse = 7f + MathF.Sin(visualTick * 0.2f) * 2f;
                    shapes.DrawCircle(new Vector2(cx - o.Width * 0.14f, cy), eyePulse, new Color(244, 63, 94));
                    shapes.DrawCircle(new Vector2(cx - o.Width * 0.14f, cy), 3.5f, Color.White);
                }
                else
                {
                    // Crystalline hazard spikes spanning the obstacle width
                    int spikeCount = Math.Max(2, (int)MathF.Round(o.Width / 34f));
                    float spikeW = o.Width / spikeCount;

                    // Dark armored base plate
                    float baseH = Math.Min(12f, o.Height * 0.28f);
                    shapes.DrawRectangle(new Vector2(cx, o.BottomY + baseH * 0.5f), o.Width, baseH, new Color(95, 16, 30));

                    for (int i = 0; i < spikeCount; i++)
                    {
                        float sx = o.PosX1 + spikeW * (i + 0.5f);
                        float h = o.Height * (i % 2 == 0 ? 1.0f : 0.84f);
                        Vector3 left = new Vector3(sx - spikeW * 0.48f, o.BottomY, 0f);
                        Vector3 right = new Vector3(sx + spikeW * 0.48f, o.BottomY, 0f);
                        Vector3 apex = new Vector3(sx, o.BottomY + h, 0f);

                        // Filled crimson shard (degenerate quad = clean triangle without Triangulator)
                        shapes.DrawRectangle(left, apex, apex, right, new Color(220, 38, 38));
                        // Bright inner highlight facet
                        Vector3 midBase = new Vector3(sx, o.BottomY, 0f);
                        shapes.DrawRectangle(midBase, apex, apex, right, new Color(248, 113, 113, 150));
                        // Crisp glowing edge outline
                        shapes.DrawLine(left, apex, 2f, new Color(254, 202, 202));
                        shapes.DrawLine(apex, right, 2f, new Color(254, 202, 202));
                    }
                }
            }
        }

        private void DrawCollectibles()
        {
            foreach (Collectible c in World.collectibles)
            {
                var (color, rim, _) = GetCollectibleVisual(c.Type);
                float bob = MathF.Sin(visualTick * 0.1f + c.PosX * 0.03f) * 4f;
                Vector2 pos = new Vector2(c.PosX, c.PosY + bob);

                // Magnet energy tether line to player when in range
                if (World.MagnetTimer > 0)
                {
                    float dist = Vector2.Distance(pos, new Vector2(Player.PosX, Player.CenterY));
                    if (dist < 320f)
                    {
                        shapes.DrawLine(new Vector2(Player.PosX, Player.CenterY), pos, 2f, new Color(244, 114, 182, 130));
                    }
                }

                if (c.Type == CollectibleType.Coin)
                {
                    // Spinning golden coin with inner shine
                    float spinWidth = Math.Max(0.35f, MathF.Abs(MathF.Cos(visualTick * 0.1f + c.PosX * 0.02f)));
                    var coinTf = new Transform2D(pos, new Vector2(c.Radius * spinWidth, c.Radius), 0f);
                    shapes.DrawRegularPolygon(coinTf, 8, color);
                    shapes.DrawRegularPolygon(coinTf, 8, rim, Shapes.FillMode.Border, 2f);

                    var innerTf = new Transform2D(pos, new Vector2(c.Radius * 0.45f * spinWidth, c.Radius * 0.45f), 0f);
                    shapes.DrawRegularPolygon(innerTf, 4, rim);
                    continue;
                }

                // Powerup glowing orb + rotating outer ring
                float pulse = 1f + MathF.Sin(visualTick * 0.12f) * 0.08f;
                shapes.DrawCircle(pos, c.Radius * 1.25f * pulse, WithAlpha(color, 0.2f));
                shapes.DrawCircle(pos, c.Radius * 0.92f, WithAlpha(new Color(15, 23, 42), 0.88f));
                shapes.DrawCircle(pos, c.Radius * 0.92f, color, Shapes.FillMode.Border, 2.8f);

                var outerHex = new Transform2D(pos, c.Radius * 1.12f, visualTick * 0.04f);
                shapes.DrawRegularPolygon(outerHex, 6, rim, Shapes.FillMode.Border, 1.5f);

                // Distinct geometric icon inside each powerup orb
                switch (c.Type)
                {
                    case CollectibleType.JetpackFuel:
                        // Upward thruster triangle
                        shapes.DrawRegularPolygon(new Transform2D(pos + new Vector2(0, 2f), 9f, 0f), 3, rim);
                        shapes.DrawLine(pos + new Vector2(-5f, -7f), pos + new Vector2(5f, -7f), 2.5f, color);
                        break;

                    case CollectibleType.Shield:
                        // Nested shield hexagon
                        shapes.DrawRegularPolygon(new Transform2D(pos, 10f, 0f), 6, color);
                        shapes.DrawRegularPolygon(new Transform2D(pos, 10f, 0f), 6, rim, Shapes.FillMode.Border, 2f);
                        break;

                    case CollectibleType.Invincibility:
                        // 6-point rotating star (two opposing triangles)
                        float starAngle = visualTick * 0.07f;
                        shapes.DrawRegularPolygon(new Transform2D(pos, 11f, starAngle), 3, rim);
                        shapes.DrawRegularPolygon(new Transform2D(pos, 11f, starAngle + MathHelper.Pi), 3, color);
                        break;

                    case CollectibleType.TimeSlow:
                        // Clock face + hands
                        shapes.DrawCircle(pos, 9f, rim, Shapes.FillMode.Border, 2f);
                        shapes.DrawLine(pos, pos + new Vector2(0f, 6f), 2f, rim);
                        shapes.DrawLine(pos, pos + new Vector2(5f, 1f), 2f, color);
                        break;

                    case CollectibleType.Turbo:
                        // Forward double chevron arrows (>>)
                        shapes.DrawLine(pos + new Vector2(-7f, 5f), pos + new Vector2(-1f, 0f), 2.5f, rim);
                        shapes.DrawLine(pos + new Vector2(-7f, -5f), pos + new Vector2(-1f, 0f), 2.5f, rim);
                        shapes.DrawLine(pos + new Vector2(1f, 5f), pos + new Vector2(7f, 0f), 2.5f, rim);
                        shapes.DrawLine(pos + new Vector2(1f, -5f), pos + new Vector2(7f, 0f), 2.5f, rim);
                        break;

                    case CollectibleType.ScoreMultiplier:
                        // Spinning diamond core
                        shapes.DrawRegularPolygon(new Transform2D(pos, 10f, visualTick * 0.05f), 4, color);
                        shapes.DrawRegularPolygon(new Transform2D(pos, 10f, visualTick * 0.05f), 4, rim, Shapes.FillMode.Border, 2f);
                        break;

                    case CollectibleType.GoldRush:
                        // Trio of mini gold coins
                        shapes.DrawCircle(pos + new Vector2(-5f, -3f), 4.5f, color);
                        shapes.DrawCircle(pos + new Vector2(5f, -3f), 4.5f, color);
                        shapes.DrawCircle(pos + new Vector2(0f, 5f), 4.5f, rim);
                        break;

                    case CollectibleType.Magnet:
                        // U-shaped magnet
                        shapes.DrawLine(pos + new Vector2(-6f, 6f), pos + new Vector2(-6f, -5f), 3f, color);
                        shapes.DrawLine(pos + new Vector2(-6f, -5f), pos + new Vector2(6f, -5f), 3f, color);
                        shapes.DrawLine(pos + new Vector2(6f, -5f), pos + new Vector2(6f, 6f), 3f, color);
                        shapes.DrawRectangle(pos + new Vector2(-6f, 7f), 4f, 4f, rim);
                        shapes.DrawRectangle(pos + new Vector2(6f, 7f), 4f, 4f, rim);
                        break;
                }
            }
        }

        private void DrawPlayerEffects()
        {
            Color accent = GetAccentColor();

            // Motion trail behind player
            int idx = 0;
            int total = playerTrail.Count;
            foreach (Vector2 pt in playerTrail)
            {
                float t = (float)(idx + 1) / Math.Max(1, total);
                float offsetX = -(total - idx) * (World.EffectiveGameSpeed * 0.55f);
                float radius = 6f + t * 14f;
                shapes.DrawCircle(new Vector2(pt.X + offsetX, pt.Y), radius, WithAlpha(accent, t * 0.32f));
                idx++;
            }

            // Jetpack layered thruster flames + sparks
            if (Player.IsJetpacking)
            {
                float flicker = MathF.Sin(visualTick * 0.8f) * 7f;
                Vector2 nozzle = new Vector2(Player.PosX, Player.BottomY - 4f);

                var outerFlame = new Transform2D(nozzle + new Vector2(0f, -14f - flicker * 0.4f), new Vector2(16f, 22f + flicker * 0.5f), MathHelper.Pi);
                shapes.DrawRegularPolygon(outerFlame, 3, new Color(249, 115, 22, 230));

                var innerFlame = new Transform2D(nozzle + new Vector2(0f, -9f - flicker * 0.2f), new Vector2(9f, 14f + flicker * 0.3f), MathHelper.Pi);
                shapes.DrawRegularPolygon(innerFlame, 3, new Color(254, 240, 138));

                // Exhaust spark dots
                for (int i = 0; i < 3; i++)
                {
                    float sx = nozzle.X - 8f + ((visualTick * 7 + i * 11) % 17);
                    float sy = nozzle.Y - 26f - ((visualTick * 5 + i * 9) % 22);
                    shapes.DrawCircle(new Vector2(sx, sy), 2.5f, new Color(56, 189, 248, 190));
                }
            }

            // Magnet active field ring
            if (World.MagnetTimer > 0)
            {
                float fieldR = 54f + MathF.Sin(visualTick * 0.15f) * 6f;
                shapes.DrawCircle(new Vector2(Player.PosX, Player.CenterY), fieldR, new Color(236, 72, 153, 140), Shapes.FillMode.Border, 2f);
            }

            // Shield energy sphere
            if (World.HasShield)
            {
                Vector2 center = new Vector2(Player.PosX, Player.CenterY);
                float r = Player.IsDucking ? 36f : 48f;
                shapes.DrawCircle(center, r, new Color(59, 130, 246, 55));
                shapes.DrawCircle(center, r, new Color(96, 165, 250, 220), Shapes.FillMode.Border, 3f);
                shapes.DrawRegularPolygon(new Transform2D(center, r + 4f, visualTick * 0.03f), 6, new Color(191, 219, 254, 130), Shapes.FillMode.Border, 1.5f);
            }

            // Invincibility rotating star aura
            if (World.InvincibilityTimer > 0)
            {
                Vector2 center = new Vector2(Player.PosX, Player.CenterY);
                float r = 52f + MathF.Sin(visualTick * 0.25f) * 4f;
                Color starCol = (visualTick / 4) % 2 == 0 ? Color.Gold : Color.Magenta;
                shapes.DrawRegularPolygon(new Transform2D(center, r, visualTick * 0.08f), 3, starCol, Shapes.FillMode.Border, 2.5f);
                shapes.DrawRegularPolygon(new Transform2D(center, r, visualTick * 0.08f + MathHelper.Pi), 3, Color.White, Shapes.FillMode.Border, 2f);
            }
        }

        private void DrawHudShapes(List<(string label, float ratio, Color color)> activeTimers)
        {
            Color accent = GetAccentColor();

            // Top-left Score/Speed/Fuel HUD card
            float cardW = 240f;
            float cardH = Player.JetpackFuel > 0f ? 122f : 96f;
            Vector2 cardCenter = new Vector2(-screenWidthByTwo + 24f + cardW * 0.5f, screenHeightByTwo - 22f - cardH * 0.5f);
            shapes.DrawRectangle(cardCenter, cardW, cardH, WithAlpha(new Color(10, 15, 28), 0.78f));
            shapes.DrawRectangle(cardCenter, cardW, cardH, WithAlpha(accent, 0.65f), Shapes.FillMode.Border, 2f);

            // Jetpack Fuel progress bar inside card
            if (Player.JetpackFuel > 0f)
            {
                float barW = cardW - 32f;
                float barH = 12f;
                float barLeft = cardCenter.X - barW * 0.5f;
                float barY = cardCenter.Y - cardH * 0.5f + 16f;
                float fillW = (Player.JetpackFuel / Player.MaxJetpackFuel) * barW;

                shapes.DrawRectangle(new Vector2(cardCenter.X, barY), barW, barH, new Color(15, 23, 42, 230));
                if (fillW > 1f)
                {
                    shapes.DrawRectangle(new Vector2(barLeft + fillW * 0.5f, barY), fillW, barH, Color.Cyan);
                }
                shapes.DrawRectangle(new Vector2(cardCenter.X, barY), barW, barH, new Color(165, 243, 252), Shapes.FillMode.Border, 1.5f);
            }

            // Top-right Active Powerup timer bars
            float pillW = 210f;
            float pillH = 26f;
            float pillRightX = screenWidthByTwo - 24f;
            float pillY = screenHeightByTwo - 36f;

            for (int i = 0; i < activeTimers.Count; i++)
            {
                var (_, ratio, col) = activeTimers[i];
                Vector2 center = new Vector2(pillRightX - pillW * 0.5f, pillY);
                float fillW = Math.Clamp(ratio, 0f, 1f) * pillW;

                shapes.DrawRectangle(center, pillW, pillH, WithAlpha(new Color(10, 15, 28), 0.78f));
                if (fillW > 1f)
                {
                    shapes.DrawRectangle(new Vector2(pillRightX - pillW + fillW * 0.5f, pillY), fillW, pillH, WithAlpha(col, 0.42f));
                }
                shapes.DrawRectangle(center, pillW, pillH, col, Shapes.FillMode.Border, 1.8f);
                pillY -= 32f;
            }

            // Game Over banner card
            if (World.IsGameOver)
            {
                Vector2 bannerCenter = new Vector2(0f, 110f);
                shapes.DrawRectangle(bannerCenter, 280f, 58f, new Color(30, 10, 18, 220));
                shapes.DrawRectangle(bannerCenter, 280f, 58f, new Color(244, 63, 94), Shapes.FillMode.Border, 2.5f);
            }
        }

        private List<(string label, float ratio, Color color)> CollectActiveTimers()
        {
            var list = new List<(string, float, Color)>();
            if (World.HasShield) list.Add(("SHIELD READY", 1f, new Color(59, 130, 246)));
            if (World.InvincibilityTimer > 0) list.Add(($"STAR  {World.InvincibilityTimer / 60f:F1}s", (float)World.InvincibilityTimer / World.InvincibilityDuration, Color.Magenta));
            if (World.TimeSlowTimer > 0) list.Add(($"SLOW  {World.TimeSlowTimer / 60f:F1}s", (float)World.TimeSlowTimer / World.TimeSlowDuration, Color.DeepSkyBlue));
            if (World.TurboTimer > 0) list.Add(($"FAST 2x  {World.TurboTimer / 60f:F1}s", (float)World.TurboTimer / World.TurboDuration, Color.OrangeRed));
            if (World.MultiplierTimer > 0) list.Add(($"2X SCORE  {World.MultiplierTimer / 60f:F1}s", (float)World.MultiplierTimer / World.MultiplierDuration, new Color(168, 85, 247)));
            if (World.GoldRushTimer > 0) list.Add(($"GOLD RUSH  {World.GoldRushTimer / 60f:F1}s", (float)World.GoldRushTimer / World.GoldRushDuration, Color.Gold));
            if (World.MagnetTimer > 0) list.Add(($"MAGNET  {World.MagnetTimer / 60f:F1}s", (float)World.MagnetTimer / World.MagnetDuration, Color.HotPink));
            return list;
        }

        protected override void Draw(GameTime gameTime)
        {
            screen.Set();
            GraphicsDevice.Clear(GetSkyColor());

            var activeTimers = CollectActiveTimers();

            // 1. Vector shapes layer (background, ground, platforms, obstacles, collectibles, effects, HUD panels)
            GraphicsDevice.BlendState = BlendState.AlphaBlend;
            shapes.Begin(camera);
            DrawBackground();
            DrawGround();
            DrawPlatforms();
            DrawObstacles();
            DrawCollectibles();
            DrawPlayerEffects();
            DrawHudShapes(activeTimers);
            shapes.End();

            // 2. Sprites & HUD text layer
            sprites.Begin(camera, false);

            Color playerTint = Color.White;
            if (World.InvincibilityTimer > 0)
            {
                playerTint = (visualTick / 4) % 2 == 0 ? Color.Gold : Color.Magenta;
            }
            else if (World.TurboTimer > 0)
            {
                playerTint = new Color(255, 210, 160);
            }

            Vector2 playerScale = Player.IsDucking ? new Vector2(5.5f, 2.5f) : new Vector2(5f, 5f);
            float drawY = Player.IsDucking ? Player.BottomY + 20f : Player.PosY;
            float tilt = Player.IsGrounded ? 0f : Math.Clamp(-Player.VelocityY * 0.012f, -0.25f, 0.25f);
            sprites.Draw(smileyTexture, null, new Vector2(8, 8), new Vector2(Player.PosX, drawY), tilt, playerScale, playerTint);

            // Powerup floating labels
            foreach (Collectible c in World.collectibles)
            {
                var (_, rim, label) = GetCollectibleVisual(c.Type);
                if (!string.IsNullOrEmpty(label))
                {
                    float bob = MathF.Sin(visualTick * 0.1f + c.PosX * 0.03f) * 4f;
                    sprites.DrawString(label, new Vector2(c.PosX - 20f, c.PosY + bob + c.Radius + 22f), rim, 0.78f);
                }
            }

            // Top-left HUD text
            float textX = -screenWidthByTwo + 40f;
            string multSuffix = World.ScoreMultiplier > 1f ? $"  ({World.ScoreMultiplier:0}x)" : "";
            sprites.DrawString($"SCORE: {World.Score}{multSuffix}", new Vector2(textX, screenHeightByTwo - 36f), Color.White, 0.92f);
            sprites.DrawString($"BEST:  {World.HighScore}", new Vector2(textX, screenHeightByTwo - 60f), new Color(148, 163, 184), 0.88f);
            sprites.DrawString($"SPEED: {World.EffectiveGameSpeed:F1}", new Vector2(textX, screenHeightByTwo - 84f), GetAccentColor(), 0.85f);

            // Top-right active powerup labels
            float pillLeftX = screenWidthByTwo - 224f;
            float pillTextY = screenHeightByTwo - 28f;
            for (int i = 0; i < activeTimers.Count; i++)
            {
                sprites.DrawString(activeTimers[i].label, new Vector2(pillLeftX, pillTextY), Color.White, 0.8f);
                pillTextY -= 32f;
            }

            if (World.IsGameOver)
            {
                sprites.DrawString("GAME OVER", new Vector2(-82f, 122f), new Color(254, 202, 202), 1.3f);
            }

            sprites.End();

            screen.Unset();
            screen.Present(sprites);

            base.Draw(gameTime);
        }
    }
}
