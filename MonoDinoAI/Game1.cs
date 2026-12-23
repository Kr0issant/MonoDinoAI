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

        private const int MaxTrailPoints = 10;
        private readonly Queue<Vector2> playerTrail = new Queue<Vector2>(MaxTrailPoints);
        private readonly Vector2[] stars = new Vector2[36];
        private readonly float[] starSizes = new float[36];

        // Unified Synthwave Palette (every element uses dark fill + bright neon rim)
        private static readonly Color SkyBase = new Color(14, 13, 30);
        private static readonly Color GroundFill = new Color(16, 14, 34);
        private static readonly Color CardFill = new Color(14, 13, 28);
        private static readonly Color EntityDarkFill = new Color(20, 18, 40);
        private static readonly Color TextPrimary = new Color(244, 244, 255);
        private static readonly Color TextMuted = new Color(160, 165, 200);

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
                    (float)(starRng.NextDouble() * (screenHeightByTwo + 80f) - 40f)
                );
                starSizes[i] = 1.0f + (float)starRng.NextDouble() * 1.6f;
            }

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

            float spd = World.EffectiveGameSpeed;
            bgScroll += spd * 0.14f;
            groundScroll = (groundScroll + spd) % 90f;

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
            if (World.InvincibilityTimer > 0) return new Color(250, 204, 21); // Neon Gold
            if (World.TurboTimer > 0) return new Color(255, 115, 70);         // Sunset Coral
            if (World.TimeSlowTimer > 0) return new Color(56, 189, 248);      // Ice Cyan
            if (World.GoldRushTimer > 0) return new Color(245, 195, 45);      // Gold
            return new Color(236, 72, 153);                                   // Classic Synthwave Pink
        }

        private static (Color color, Color rim, string label) GetCollectibleVisual(CollectibleType type)
        {
            return type switch
            {
                CollectibleType.Coin => (new Color(250, 204, 21), new Color(254, 243, 199), ""),
                CollectibleType.JetpackFuel => (new Color(34, 211, 238), new Color(207, 250, 254), "FUEL"),
                CollectibleType.Shield => (new Color(59, 130, 246), new Color(191, 219, 254), "SHLD"),
                CollectibleType.Invincibility => (new Color(250, 204, 21), new Color(254, 249, 195), "STAR"),
                CollectibleType.TimeSlow => (new Color(56, 189, 248), new Color(224, 242, 254), "SLOW"),
                CollectibleType.Turbo => (new Color(251, 113, 133), new Color(255, 228, 230), "FAST"),
                CollectibleType.ScoreMultiplier => (new Color(192, 132, 252), new Color(243, 232, 255), "2X"),
                CollectibleType.GoldRush => (new Color(245, 158, 11), new Color(254, 243, 199), "GOLD"),
                CollectibleType.Magnet => (new Color(244, 114, 182), new Color(252, 231, 243), "MAG"),
                _ => (Color.White, Color.White, "?")
            };
        }

        private void DrawBackground()
        {
            float horizonY = World.GroundSurfaceY;
            Color accent = GetAccentColor();

            // Subtle horizon glow band
            shapes.DrawRectangle(new Vector2(0f, horizonY + 55f), screen.Width, 110f, WithAlpha(accent, 0.06f));
            shapes.DrawRectangle(new Vector2(0f, horizonY + 24f), screen.Width, 48f, WithAlpha(accent, 0.08f));

            // Twinkling stars in upper sky
            for (int i = 0; i < stars.Length; i++)
            {
                float sx = stars[i].X - (bgScroll * 0.2f) % screen.Width;
                if (sx < -screenWidthByTwo) sx += screen.Width;
                float alpha = 0.25f + MathF.Sin(visualTick * 0.05f + i) * 0.18f;
                shapes.DrawCircle(new Vector2(sx, stars[i].Y), starSizes[i], WithAlpha(new Color(224, 231, 255), alpha));
            }

            // Classic synthwave sliced sunset disc on horizon
            Vector2 sunPos = new Vector2(260f, horizonY + 78f);
            shapes.DrawCircle(sunPos, 92f, WithAlpha(new Color(236, 72, 153), 0.10f));
            shapes.DrawCircle(sunPos, 68f, new Color(244, 114, 182));
            shapes.DrawCircle(sunPos + new Vector2(0f, 10f), 58f, new Color(251, 146, 60));
            shapes.DrawCircle(sunPos + new Vector2(0f, 20f), 44f, new Color(253, 224, 71));
            // Classic retro horizontal sky slices across lower half of sun
            for (int i = 0; i < 4; i++)
            {
                float sliceY = sunPos.Y - 12f - i * 14f;
                float sliceH = 2.5f + i * 1.4f;
                shapes.DrawRectangle(new Vector2(sunPos.X, sliceY), 145f, sliceH, SkyBase);
            }

            // Distant low-contrast mountain silhouettes (varied widths & gentle heights)
            float farStep = 320f;
            float farOffset = (bgScroll * 0.35f) % farStep;
            Color farMountain = new Color(22, 19, 44);
            for (int idx = -3; idx <= 3; idx++)
            {
                float px = idx * farStep - farOffset;
                float h = 75f + ((Math.Abs(idx * 37) % 5) * 14f);
                Vector3 l = new Vector3(px - 190f, horizonY, 0f);
                Vector3 r = new Vector3(px + 190f, horizonY, 0f);
                Vector3 apex = new Vector3(px, horizonY + h, 0f);
                shapes.DrawRectangle(l, apex, apex, r, farMountain);
            }

            // Closer darker ridge silhouette
            float nearStep = 240f;
            float nearOffset = (bgScroll * 0.65f) % nearStep;
            Color nearMountain = new Color(18, 16, 36);
            for (int idx = -4; idx <= 4; idx++)
            {
                float px = idx * nearStep - nearOffset;
                float h = 42f + ((Math.Abs(idx * 53) % 4) * 12f);
                Vector3 l = new Vector3(px - 140f, horizonY, 0f);
                Vector3 r = new Vector3(px + 140f, horizonY, 0f);
                Vector3 apex = new Vector3(px, horizonY + h, 0f);
                shapes.DrawRectangle(l, apex, apex, r, nearMountain);
            }
        }

        private void DrawGround()
        {
            Color accent = GetAccentColor();
            float groundHeight = screenHeightByFour;
            float groundCenterY = -screenHeightByTwo + groundHeight * 0.5f;
            float surfaceY = World.GroundSurfaceY;

            // Dark synthwave floor
            shapes.DrawRectangle(new Vector2(0f, groundCenterY), screen.Width, groundHeight, GroundFill);

            // Perspective grid (subtle, clean, unified with accent)
            Color gridColor = WithAlpha(accent, 0.22f);
            shapes.DrawLine(new Vector2(-screenWidthByTwo, surfaceY - 24f), new Vector2(screenWidthByTwo, surfaceY - 24f), 1.5f, WithAlpha(accent, 0.24f));
            shapes.DrawLine(new Vector2(-screenWidthByTwo, surfaceY - 58f), new Vector2(screenWidthByTwo, surfaceY - 58f), 1.5f, WithAlpha(accent, 0.17f));
            shapes.DrawLine(new Vector2(-screenWidthByTwo, surfaceY - 104f), new Vector2(screenWidthByTwo, surfaceY - 104f), 1.5f, WithAlpha(accent, 0.11f));

            for (float x = -screenWidthByTwo - 90f; x <= screenWidthByTwo + 90f; x += 90f)
            {
                float gx = x - groundScroll;
                shapes.DrawLine(new Vector2(gx, surfaceY), new Vector2(gx - 65f, -screenHeightByTwo), 1.5f, gridColor);
            }

            // Crisp neon horizon line
            shapes.DrawLine(new Vector2(-screenWidthByTwo, surfaceY), new Vector2(screenWidthByTwo, surfaceY), 3f, accent);
            shapes.DrawLine(new Vector2(-screenWidthByTwo, surfaceY + 1.5f), new Vector2(screenWidthByTwo, surfaceY + 1.5f), 1f, WithAlpha(Color.White, 0.7f));
        }

        private void DrawPlatforms()
        {
            Color rim = new Color(45, 212, 191); // Neon teal
            foreach (Platform platform in World.platforms)
            {
                float cx = (platform.PosX1 + platform.PosX2) * 0.5f;
                float cy = (platform.BottomY + platform.TopY) * 0.5f;

                // Same dark-fill + neon-rim language as every other game object
                shapes.DrawRectangle(new Vector2(cx, cy), platform.Width, platform.Thickness, EntityDarkFill);
                shapes.DrawRectangle(new Vector2(cx, cy), platform.Width, platform.Thickness, rim, Shapes.FillMode.Border, 2f);
                shapes.DrawLine(new Vector2(platform.PosX1 + 2f, platform.TopY), new Vector2(platform.PosX2 - 2f, platform.TopY), 2.5f, new Color(153, 246, 228));
            }
        }

        private void DrawObstacles()
        {
            Color spikeFill = new Color(48, 16, 36);
            Color spikeRim = new Color(251, 55, 105);

            Color droneFill = new Color(36, 18, 62);
            Color droneRim = new Color(192, 132, 252);

            foreach (Obstacle o in World.obstacles)
            {
                float cx = (o.PosX1 + o.PosX2) * 0.5f;
                float cy = (o.BottomY + o.TopY) * 0.5f;

                if (o.IsAerial)
                {
                    float bob = MathF.Sin(visualTick * 0.16f + o.PosX1 * 0.02f) * 2.5f;
                    var body = new Transform2D(new Vector2(cx, cy + bob), new Vector2(o.Width * 0.5f, o.Height * 0.52f), 0f);
                    shapes.DrawRegularPolygon(body, 4, droneFill);
                    shapes.DrawRegularPolygon(body, 4, droneRim, Shapes.FillMode.Border, 2.2f);
                    shapes.DrawRegularPolygon(new Transform2D(new Vector2(cx - o.Width * 0.12f, cy + bob), 6f, 0f), 4, spikeRim);
                }
                else
                {
                    int spikeCount = Math.Max(2, (int)MathF.Round(o.Width / 34f));
                    float spikeW = o.Width / spikeCount;

                    for (int i = 0; i < spikeCount; i++)
                    {
                        float sx = o.PosX1 + spikeW * (i + 0.5f);
                        float h = o.Height * (i % 2 == 0 ? 1.0f : 0.85f);
                        Vector3 left = new Vector3(sx - spikeW * 0.46f, o.BottomY, 0f);
                        Vector3 right = new Vector3(sx + spikeW * 0.46f, o.BottomY, 0f);
                        Vector3 apex = new Vector3(sx, o.BottomY + h, 0f);

                        // Dark interior + crisp neon border (unified with drones/platforms/orbs)
                        shapes.DrawRectangle(left, apex, apex, right, spikeFill);
                        shapes.DrawLine(left, apex, 2.2f, spikeRim);
                        shapes.DrawLine(apex, right, 2.2f, spikeRim);
                        shapes.DrawLine(left, right, 1.5f, WithAlpha(spikeRim, 0.5f));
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

                if (World.MagnetTimer > 0)
                {
                    float dist = Vector2.Distance(pos, new Vector2(Player.PosX, Player.CenterY));
                    if (dist < 320f)
                    {
                        shapes.DrawLine(new Vector2(Player.PosX, Player.CenterY), pos, 1.5f, WithAlpha(new Color(244, 114, 182), 0.4f));
                    }
                }

                if (c.Type == CollectibleType.Coin)
                {
                    float spinWidth = Math.Max(0.32f, MathF.Abs(MathF.Cos(visualTick * 0.09f + c.PosX * 0.02f)));
                    var coinTf = new Transform2D(pos, new Vector2(c.Radius * spinWidth, c.Radius), 0f);
                    shapes.DrawRegularPolygon(coinTf, 8, color);
                    shapes.DrawRegularPolygon(coinTf, 8, rim, Shapes.FillMode.Border, 1.8f);
                    continue;
                }

                // Unified dark-fill + neon-rim powerup orb
                shapes.DrawCircle(pos, c.Radius * 1.18f, WithAlpha(color, 0.14f));
                shapes.DrawCircle(pos, c.Radius, EntityDarkFill);
                shapes.DrawCircle(pos, c.Radius, color, Shapes.FillMode.Border, 2.4f);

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

        private void DrawPlayerEffects()
        {
            Color accent = GetAccentColor();
            Vector2 center = new Vector2(Player.PosX, Player.CenterY);

            // Grounded shadow beneath smiley
            float heightAboveGround = Math.Max(0f, Player.BottomY - World.GroundSurfaceY);
            float shadowScale = Math.Clamp(1f - heightAboveGround / 280f, 0.25f, 1f);
            shapes.DrawRectangle(
                new Vector2(Player.PosX, World.GroundSurfaceY - 2f),
                56f * shadowScale,
                5f * shadowScale,
                WithAlpha(Color.Black, 0.45f * shadowScale)
            );

            // Clean connected ribbon trail (only during Jetpack / Turbo / Invincible)
            if (playerTrail.Count >= 2)
            {
                Vector2[] pts = playerTrail.ToArray();
                int total = pts.Length;
                for (int i = 1; i < total; i++)
                {
                    float t = (float)i / total;
                    Vector2 a = new Vector2(pts[i - 1].X - (total - (i - 1)) * (World.EffectiveGameSpeed * 0.45f), pts[i - 1].Y);
                    Vector2 b = new Vector2(pts[i].X - (total - i) * (World.EffectiveGameSpeed * 0.45f), pts[i].Y);
                    shapes.DrawLine(a, b, 2f + t * 8f, WithAlpha(accent, t * 0.35f));
                }
            }

            // Jetpack flame beneath smiley
            if (Player.IsJetpacking)
            {
                float flicker = MathF.Sin(visualTick * 0.7f) * 5f;
                Vector2 nozzle = new Vector2(Player.PosX, Player.BottomY - 2f);
                var outer = new Transform2D(nozzle + new Vector2(0f, -12f - flicker * 0.3f), new Vector2(13f, 19f + flicker * 0.4f), MathHelper.Pi);
                var inner = new Transform2D(nozzle + new Vector2(0f, -8f - flicker * 0.2f), new Vector2(7f, 11f + flicker * 0.25f), MathHelper.Pi);
                shapes.DrawRegularPolygon(outer, 3, new Color(249, 115, 22));
                shapes.DrawRegularPolygon(inner, 3, new Color(254, 240, 138));
            }

            // Shield ring around smiley
            if (World.HasShield)
            {
                float r = Player.IsDucking ? 38f : 48f;
                shapes.DrawCircle(center, r, WithAlpha(new Color(59, 130, 246), 0.14f));
                shapes.DrawCircle(center, r, new Color(96, 165, 250), Shapes.FillMode.Border, 2.4f);
            }

            // Smooth golden invincibility halo around smiley (no jagged triangles)
            if (World.InvincibilityTimer > 0)
            {
                float r = 49f + MathF.Sin(visualTick * 0.2f) * 3f;
                shapes.DrawCircle(center, r, WithAlpha(new Color(250, 204, 21), 0.16f));
                shapes.DrawCircle(center, r, new Color(250, 204, 21), Shapes.FillMode.Border, 2.6f);
            }

            // Magnet pulse ring
            if (World.MagnetTimer > 0)
            {
                float r = 54f + MathF.Sin(visualTick * 0.14f) * 4f;
                shapes.DrawCircle(center, r, WithAlpha(new Color(244, 114, 182), 0.45f), Shapes.FillMode.Border, 1.5f);
            }
        }

        private void DrawHudShapes(List<(string label, float ratio, Color color)> activeTimers)
        {
            Color accent = GetAccentColor();

            // Compact, properly fitted top-left HUD card
            float cardW = 220f;
            float cardH = Player.JetpackFuel > 0f ? 92f : 68f;
            float cardLeft = -screenWidthByTwo + 24f;
            float cardTop = screenHeightByTwo - 22f;
            Vector2 cardCenter = new Vector2(cardLeft + cardW * 0.5f, cardTop - cardH * 0.5f);

            shapes.DrawRectangle(cardCenter, cardW, cardH, WithAlpha(CardFill, 0.82f));
            shapes.DrawRectangle(cardCenter, cardW, cardH, WithAlpha(accent, 0.65f), Shapes.FillMode.Border, 1.8f);

            if (Player.JetpackFuel > 0f)
            {
                float barW = cardW - 28f;
                float barH = 7f;
                float barLeft = cardLeft + 14f;
                float barY = cardTop - cardH + 13f;
                float fillW = (Player.JetpackFuel / Player.MaxJetpackFuel) * barW;

                shapes.DrawRectangle(new Vector2(barLeft + barW * 0.5f, barY), barW, barH, new Color(30, 28, 56));
                if (fillW > 1f)
                {
                    shapes.DrawRectangle(new Vector2(barLeft + fillW * 0.5f, barY), fillW, barH, new Color(34, 211, 238));
                }
            }

            // Top-right clean slim neon progress bars (text sits cleanly above each bar)
            float barRightX = screenWidthByTwo - 28f;
            float barWidth = 170f;
            float barHeight = 6f;
            float rowTopY = screenHeightByTwo - 26f;

            for (int i = 0; i < activeTimers.Count; i++)
            {
                var (_, ratio, col) = activeTimers[i];
                float barY = rowTopY - 22f;
                float barLeft = barRightX - barWidth;
                float fillW = Math.Clamp(ratio, 0f, 1f) * barWidth;

                shapes.DrawRectangle(new Vector2(barLeft + barWidth * 0.5f, barY), barWidth, barHeight, new Color(30, 28, 56));
                if (fillW > 1f)
                {
                    shapes.DrawRectangle(new Vector2(barLeft + fillW * 0.5f, barY), fillW, barHeight, col);
                }

                rowTopY -= 40f;
            }

            if (World.IsGameOver)
            {
                Vector2 banner = new Vector2(0f, 100f);
                shapes.DrawRectangle(banner, 240f, 52f, WithAlpha(CardFill, 0.9f));
                shapes.DrawRectangle(banner, 240f, 52f, new Color(251, 55, 105), Shapes.FillMode.Border, 2f);
            }
        }

        private List<(string label, float ratio, Color color)> CollectActiveTimers()
        {
            var list = new List<(string, float, Color)>();
            if (World.HasShield) list.Add(("SHIELD", 1f, new Color(59, 130, 246)));
            if (World.InvincibilityTimer > 0) list.Add(($"STAR  {World.InvincibilityTimer / 60f:F1}s", (float)World.InvincibilityTimer / World.InvincibilityDuration, new Color(250, 204, 21)));
            if (World.TimeSlowTimer > 0) list.Add(($"SLOW  {World.TimeSlowTimer / 60f:F1}s", (float)World.TimeSlowTimer / World.TimeSlowDuration, new Color(56, 189, 248)));
            if (World.TurboTimer > 0) list.Add(($"FAST 2x  {World.TurboTimer / 60f:F1}s", (float)World.TurboTimer / World.TurboDuration, new Color(251, 113, 133)));
            if (World.MultiplierTimer > 0) list.Add(($"2X  {World.MultiplierTimer / 60f:F1}s", (float)World.MultiplierTimer / World.MultiplierDuration, new Color(192, 132, 252)));
            if (World.GoldRushTimer > 0) list.Add(($"GOLD RUSH  {World.GoldRushTimer / 60f:F1}s", (float)World.GoldRushTimer / World.GoldRushDuration, new Color(245, 158, 11)));
            if (World.MagnetTimer > 0) list.Add(($"MAGNET  {World.MagnetTimer / 60f:F1}s", (float)World.MagnetTimer / World.MagnetDuration, new Color(244, 114, 182)));
            return list;
        }

        private void DrawTextCentered(string text, Vector2 centerPos, Color color, float scale = 1f)
        {
            Vector2 size = font.MeasureString(text) * scale;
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
            GraphicsDevice.Clear(SkyBase);

            var activeTimers = CollectActiveTimers();

            // 1. Vector shapes layer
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

            // 2. Smiley sprite & typography layer
            sprites.Begin(camera, false);

            Color smileyTint = Color.White;
            if (World.InvincibilityTimer > 0)
            {
                smileyTint = new Color(254, 240, 138);
            }
            else if (World.TurboTimer > 0)
            {
                smileyTint = new Color(255, 220, 195);
            }

            Vector2 playerScale = Player.IsDucking ? new Vector2(5.5f, 2.5f) : new Vector2(5f, 5f);
            float drawY = Player.IsDucking ? Player.BottomY + 20f : Player.PosY;
            float tilt = Player.IsGrounded ? 0f : Math.Clamp(-Player.VelocityY * 0.01f, -0.22f, 0.22f);
            sprites.Draw(smileyTexture, null, new Vector2(8, 8), new Vector2(Player.PosX, drawY), tilt, playerScale, smileyTint);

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

            // Top-left HUD text cleanly fitted inside the card
            float textX = -screenWidthByTwo + 38f;
            float cardTop = screenHeightByTwo - 22f;
            string multSuffix = World.ScoreMultiplier > 1f ? $" ({World.ScoreMultiplier:0}x)" : "";
            sprites.DrawString($"SCORE {World.Score}{multSuffix}", new Vector2(textX, cardTop - 28f), TextPrimary, 0.9f);
            sprites.DrawString($"BEST {World.HighScore}  SPD {World.EffectiveGameSpeed:F0}", new Vector2(textX, cardTop - 52f), TextMuted, 0.76f);

            // Top-right timer labels sitting cleanly above their slim bars
            float barRightX = screenWidthByTwo - 28f;
            float rowTopY = screenHeightByTwo - 26f;
            for (int i = 0; i < activeTimers.Count; i++)
            {
                var (label, _, col) = activeTimers[i];
                DrawTextRightAligned(label, barRightX, rowTopY - 14f, col, 0.75f);
                rowTopY -= 40f;
            }

            if (World.IsGameOver)
            {
                DrawTextCentered("GAME OVER", new Vector2(0f, 100f), new Color(255, 228, 230), 1.15f);
            }

            sprites.End();

            screen.Unset();
            screen.Present(sprites);

            base.Draw(gameTime);
        }
    }
}
