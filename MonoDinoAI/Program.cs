using System;
using MonoDinoAI;

bool headless = false;
string shmPath = null;
int workerId = 0;
int numWorkers = 1;

for (int i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--headless":
            headless = true;
            break;
        case "--shm" when i + 1 < args.Length:
            shmPath = args[++i];
            break;
        case "--worker-id" when i + 1 < args.Length:
            workerId = int.Parse(args[++i]);
            break;
        case "--num-workers" when i + 1 < args.Length:
            numWorkers = int.Parse(args[++i]);
            break;
    }
}

if (headless)
{
    if (string.IsNullOrEmpty(shmPath))
    {
        Console.Error.WriteLine("Headless mode requires --shm <path>.");
        return 1;
    }

    int seed = HashCode.Combine(Environment.TickCount, Environment.ProcessId, workerId);
    World.Initialize(1280f, 720f, seed);

    using var client = new SharedMemoryClient(shmPath, workerId, numWorkers);
    client.SendStep(World.GetCurrentState(), 0f, false, hasTransition: false);

    while (client.WaitForAction(out int action))
    {
        bool actionSucceeded = Player.ApplyAction(action);
        Player.Update(World.platforms);
        World.Update();

        bool isDone = World.IsGameOverActual;
        float reward = World.CalculateReward(isDone, action, actionSucceeded);
        client.SendStep(World.GetCurrentState(), reward, isDone, hasTransition: true);
    }

    return 0;
}

SharedMemoryClient visualClient = !string.IsNullOrEmpty(shmPath)
    ? new SharedMemoryClient(shmPath, workerId, numWorkers)
    : null;

using var game = new Game1(visualClient);
game.Run();
return 0;
