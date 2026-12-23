# MonoDinoAI

A Chrome-Dino-style runner built with **MonoGame (.NET 9)** trained using **PyTorch PPO (Proximal Policy Optimization)** over **cross-platform Shared Memory (file-backed `mmap`)**.

The project uses a game-agnostic, multi-process vectorized environment architecture (`SubprocVecEnv`-style): Python spawns $N$ isolated headless game processes, steps them in lockstep through zero-copy shared memory, and trains a single batched PyTorch policy. It has **no OS-specific dependencies** and works on **Windows, Linux, and macOS**.

---

## Architecture

```text
                  ┌──────────────────────────────────────┐
                  │         Python (ai/main.py)          │
                  │  PyTorch PPO Actor-Critic + GAE      │
                  └──────────────────┬───────────────────┘
                                     │
                  ┌──────────────────▼───────────────────┐
                  │   SharedMemoryVecEnv (ai/shm_env.py) │
                  │   Cross-Platform File-Backed mmap    │
                  └──────┬───────────┬────────────┬──────┘
                         │           │            │
             ┌───────────▼──┐  ┌─────▼────────┐  ┌▼─────────────┐
             │ Worker 0     │  │ Worker 1     │  │ Worker N-1   │
             │ MonoDinoAI   │  │ MonoDinoAI   │  │ MonoDinoAI   │
             │ (--headless) │  │ (--headless) │  │ (--headless) │
             └──────────────┘  └──────────────┘  └──────────────┘
```

- **Training workflow:** Spawns $N$ headless `MonoDinoAI` worker processes (no window or GPU context) running at uncapped CPU speed, batched into a single PyTorch forward pass per tick.
- **Inference workflow:** Spawns 1 regular 60 FPS visual `MonoDinoAI` window connected over the same shared-memory interface, running pure greedy inference ($\epsilon = 0$) with the best saved weights.
- **Manual play:** Running `MonoDinoAI` directly without `--shm` launches a normal playable game (`Space`/`Up` = Jump & Double-Jump, `Down`/`S` = Duck / Fast-Fall / Drop through platform, `Shift`/`W` = Jetpack, `F` = fullscreen, `Esc` = exit).

---

## Prerequisites

- **.NET SDK:** .NET 9.0+
- **Python:** Python 3.10+ with `torch` and `numpy`

### Setup

1. **Build the C# game (Release recommended for fastest headless training):**
   ```bash
   dotnet build MonoDinoAI/MonoDinoAI.csproj -c Release
   ```

2. **Set up the Python environment:**
   ```bash
   # Windows (PowerShell)
   uv venv ai\.venv --python 3.10
   uv pip install --python ai\.venv\Scripts\python.exe numpy torch --index-url https://download.pytorch.org/whl/cpu

   # Linux / macOS
   uv venv ai/.venv --python 3.10
   uv pip install --python ai/.venv/bin/python numpy torch --index-url https://download.pytorch.org/whl/cpu
   ```
   *(CPU PyTorch is recommended here: for a small `6 → 32 → 16 → 2` MLP, CPU avoids GPU kernel launch and transfer overhead.)*

---

## Usage

### 1. Training Workflow (Parallel Headless)

Runs $N$ headless game processes in parallel, trains the DQN, and saves both the latest checkpoint and the best-performing weights (tracked by rolling 20-episode average reward).

```bash
# Windows
.\ai\.venv\Scripts\python.exe ai\main.py --train --workers 10

# Linux / macOS
./ai/.venv/bin/python ai/main.py --train --workers 10

# Start fresh (ignore any saved checkpoint) and stop after 200,000 env steps
python ai/main.py --train --workers 10 --steps 200000 --fresh

# Train under a custom model name
python ai/main.py --train --workers 16 --model dino_v3
```

Press `Ctrl+C` at any time to cleanly shut down all worker processes and save the latest checkpoint.

#### Saved Artifacts (`ai/models/`)
| File | Description |
| :--- | :--- |
| `<model>.pt` | Full PPO checkpoint (actor-critic weights, optimizer state, step count, best score) for resuming training |
| `<model>_best.pt` | Best actor-critic weights by 50-episode rolling average reward (used by `--infer`) |

### 2. Inference Workflow (Visual 60 FPS)

Launches a single regular game window and plays using `<model>_best.pt` (falling back to `<model>.pt` if no best checkpoint exists yet) with $\epsilon = 0$ and no weight updates.

```bash
# Windows
.\ai\.venv\Scripts\python.exe ai\main.py --infer

# Linux / macOS
./ai/.venv/bin/python ai/main.py --infer

# Watch a specific model or explicit weights file
python ai/main.py --infer --model dino_v3
python ai/main.py --infer --weights ai/models/dummy_v2_best.pt
```

Close the game window or press `Esc` / `Ctrl+C` to stop.

### CLI Options (`ai/main.py`)

| Flag | Default | Description |
| :--- | :--- | :--- |
| `--train` | *(default)* | Run parallel headless training workflow |
| `--infer` | `false` | Run single-window visual inference workflow |
| `--workers N` | `10` | Number of parallel headless game processes (training only) |
| `--model NAME` | `dino_ppo` | Checkpoint filename prefix under `ai/models/` |
| `--weights PATH` | `None` | Explicit `.pt` file path for `--infer` |
| `--stochastic` | `false` | Sample actions stochastically during `--infer` (default is greedy `argmax`) |
| `--steps N` | `None` | Stop training after `N` total environment steps (unlimited if omitted) |
| `--fresh` | `false` | Ignore existing checkpoint and start training from scratch |
| `--exe PATH` | *(auto)* | Path to `MonoDinoAI` executable or `.dll` (auto-detects `Release`, then `Debug`) |

---

## Environment Specification

### Observation Space (`float32[36]`, normalized to `[0, 1]`)
| Indices | Group | Features |
| :--- | :--- | :--- |
| `0..6` | Player (7) | `posY`, `velY`, `isGrounded`, `isDucking`, `canDoubleJump`, `jetpackFuel`, `hasShield` |
| `7..12` | Active Timers (6) | `invincibility`, `timeSlow`, `turbo`, `scoreMultiplier`, `goldRush`, `magnet` |
| `13..16` | Nearest Obstacle (4) | `distX`, `bottomY` (ground vs. aerial), `width`, `height` |
| `17..20` | 2nd Obstacle (4) | `distX`, `bottomY`, `width`, `height` (lookahead for high-speed planning) |
| `21..23` | Next Platform (3) | `distX`, `topY`, `width` |
| `24..34` | Next Collectible (11) | `distX`, `posY` + 9 one-hot type flags (`Coin`, `JetpackFuel`, `Shield`, `Invincibility`, `TimeSlow`, `Turbo`, `ScoreMultiplier`, `GoldRush`, `Magnet`) |
| `35` | World (1) | `effectiveGameSpeed` |

### Action Space (`int32`, 4 discrete actions)
- `0` — Run / Coast
- `1` — Jump (ground, platform, or 1 mid-air Double-Jump)
- `2` — Duck (on ground to slide under aerial hazards) / Fast-Fall (in air) / Drop through platform
- `3` — Jetpack Thrust (when fuel `> 0`)

### Obstacles, Platforms & Powerups
- **Obstacles:** Ground blocks (red) and head-height aerial drones (purple).
- **Elevated Platforms (green):** One-way ledges you can jump up through and land on.
- **8 Powerups + Gold Coins:**
  1. **Jetpack Fuel (`FUEL`)** — Refills temporary jetpack thrust fuel (+90 frames)
  2. **Shield (`SHLD`)** — Absorbs 1 fatal collision
  3. **Invincibility (`STAR`)** — 5s immunity; smashing obstacles awards `+0.5` bonus
  4. **Time Slow (`SLOW`)** — 5s bullet-time (`0.55×` world speed)
  5. **Turbo Surge (`FAST`)** — 4s `1.45×` world speed + `2×` score & reward
  6. **Score Multiplier (`2X`)** — 6s `2×` score & reward (stacks with Turbo)
  7. **Gold Rush (`GOLD`)** — 5s wave of golden coin arcs
  8. **Coin Magnet (`MAG`)** — 6s auto-pull of nearby coins and powerups

### Rewards
*(Game HUD score is multiplied by `2X` / `Turbo`, while RL rewards stay unmultiplied for stable value estimation.)*
- `+0.01` per surviving frame
- `+0.80` when passing an obstacle
- `+1.00` when smashing an obstacle while Invincible (`+0.20` when Shield absorbs a hit)
- `+0.15` per Gold Coin, `+0.20..0.30` per Powerup
- `-2.00` on fatal collision (resets episode)
- Small action penalties (`-0.015` jump, `-0.005` mid-air jump, `-0.004` jetpack, `-0.008` empty jetpack, `-0.003` unnecessary duck) to discourage button mashing

---

## Shared Memory IPC Protocol

This protocol is OS-independent and game-agnostic, and can be reused to connect any Windows, Linux, or macOS game/simulator to `ai/shm_env.py`.

- **Backing file:** Created automatically in `/dev/shm` on Linux (RAM-backed tmpfs) or the OS temp directory (`tempfile.gettempdir()`) on Windows/macOS, mapped into RAM via `mmap`, and unlinked on clean shutdown.

### Memory Layout (Little-Endian)
Total size: `16 + 192 * num_workers` bytes.

**Header (16 bytes, offset `0`):**
| Offset | Type | Field | Notes |
| :--- | :--- | :--- | :--- |
| `0` | `uint32` | `magic` | `0x4D444149` (`"MDAI"`) |
| `4` | `uint32` | `version` | `4` |
| `8` | `uint32` | `num_workers` | Number of worker slots ($N$) |
| `12` | `int32` | `global_command` | `0 = RUN`, `1 = SHUTDOWN` |

**Worker Slot $i$ (192 bytes, offset `16 + i * 192`, cache-line aligned):**
| Rel. Offset | Type | Field | Writer |
| :--- | :--- | :--- | :--- |
| `0..143` | `float32[36]` | `state` | Worker $i$ |
| `144..147` | `float32` | `reward` | Worker $i$ |
| `148` | `uint8` | `done` | Worker $i$ |
| `149` | `uint8` | `has_transition` | Worker $i$ (`0` on reset, `1` on step) |
| `150..151` | `uint8[2]` | padding | — |
| `152..155` | `int32` | `action` | Python |
| `156..159` | `int32` | `command` | Python (`0 = RUN`, `1 = SHUTDOWN`) |
| `160..191` | `uint8[32]` | padding | — |

### Synchronization Handshake
Synchronization uses standard anonymous OS pipes (`stdin`/`stdout`, 1-byte doorbells) alongside the zero-copy `mmap` buffer—giving kernel-level wakeups, 0% idle CPU usage, and instant EOF detection if a worker exits, with zero OS-specific APIs:

1. Python creates the file-backed `mmap` and spawns $N$ workers with piped `stdin`/`stdout` (`--shm <path> --worker-id <i> --num-workers <N>`, plus `--headless` when training).
2. Each worker reserves raw `stdout` for 1-byte IPC doorbells (routing `Console.Out` to `stderr`), writes its initial state to `mmap`, executes a memory barrier, and writes `0x01` to `stdout`.
3. Python reads 1 byte from each worker's `stdout`, reads all $N$ states directly from the zero-copy NumPy `mmap` view, runs batched inference, writes all $N$ actions to `mmap`, and writes `0x01` to each worker's `stdin`.
4. Each worker wakes up on `stdin.Read(1)`, steps the game by 1 frame, writes `(next_state, reward, done)` to `mmap`, and writes `0x01` to `stdout`.

---

## Project Structure

```text
MonoDinoAI/
├── MonoDinoAI/
│   ├── Program.cs              # Entry point: CLI parsing, headless worker loop, or visual Game1
│   ├── Game1.cs                # MonoGame visual loop (inference via SHM or manual play)
│   ├── SharedMemoryClient.cs   # Cross-platform file-backed MemoryMappedFile worker client
│   ├── World.cs                # Physics, obstacle spawning, collision, normalization, rewards
│   ├── Player.cs               # Jump & gravity mechanics
│   └── Obstacle.cs             # Obstacle geometry & passed-state tracking
├── ai/
│   ├── main.py                 # PyTorch DQN training (--train) and visual inference (--infer)
│   ├── shm_env.py              # SharedMemoryVecEnv: cross-platform mmap + process manager
│   └── models/                 # Saved .pt checkpoints and epsilon/score metadata
└── README.md
```
