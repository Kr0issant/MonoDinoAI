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

                if (action == 1)
                {
                    Player.Jump();
                }

                Player.Update();
                World.Update();

                bool isDone = World.IsGameOverActual;
                float reward = World.CalculateReward(isDone);
                shmClient.SendStep(World.GetCurrentState(), reward, isDone, hasTransition: true);
            }
            else
            {
                if (keyboard.IsKeyClicked(Keys.Space))
                {
                    Player.Jump();
                }

                Player.Update();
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

        protected override void Draw(GameTime gameTime)
        {
            screen.Set();
            GraphicsDevice.Clear(Color.CornflowerBlue);

            sprites.Begin(camera, false);
            sprites.Draw(smileyTexture, null, new Vector2(8, 8), new Vector2(0, Player.PosY), 0, new Vector2(5f, 5f), Color.White);
            sprites.DrawString($"Score: {World.Score}", new Vector2(-screenWidthByTwo + 50, screenHeightByTwo - 50), Color.White);
            sprites.DrawString($"High Score: {World.HighScore}", new Vector2(-screenWidthByTwo + 50, screenHeightByTwo - 75), Color.White);
            if (World.IsGameOver) { sprites.DrawString("GAME OVER!", new Vector2(screenWidthByTwo - 150, screenHeightByTwo - 50), Color.Red); }
            sprites.End();

            shapes.Begin(camera);
            shapes.DrawRectangle(-screenWidthByTwo, -screenHeightByTwo, screen.Width, screenHeightByFour, Color.SaddleBrown);
            shapes.DrawLine(new Vector2(0, World.GroundY - 50f), new Vector2(World.NextObstacleX, World.GroundY - 50f), 5f, Color.Blue);
            foreach (Obstacle obstacle in World.obstacles)
            {
                shapes.DrawRectangle(obstacle.PosX1, World.GroundY - 40, obstacle.PosX2 - obstacle.PosX1, obstacle.Height, Color.Red);
            }
            shapes.End();

            screen.Unset();
            screen.Present(sprites);

            base.Draw(gameTime);
        }
    }
}
