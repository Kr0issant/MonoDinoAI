# MonoDinoAI

A Chrome-Dino-style runner built with **MonoGame (.NET 9)** trained using a **PyTorch Deep Q-Network (DQN)** over **OS-level Windows Shared Memory (Memory-Mapped Files + Win32 Named Events)**.

The project uses a game-agnostic, multi-process vectorized environment architecture (`SubprocVecEnv`-style): Python spawns $N$ isolated headless game processes, steps them in lockstep through zero-copy shared memory, and trains a single batched PyTorch policy.

---

## Architecture

```text
                  ┌──────────────────────────────────────┐
                  │         Python (ai/main.py)          │
                  │  PyTorch DQN + Replay Buffer (CPU)   │
                  └──────────────────┬───────────────────┘
                                     │
                  ┌──────────────────▼───────────────────┐
                  │   SharedMemoryVecEnv (ai/shm_env.py) │
                  │   Windows MMF + Win32 Named Events   │
                  └──────┬───────────┬────────────┬──────┘
                         │           │            │
             ┌───────────▼──┐  ┌─────▼────────┐  ┌▼─────────────┐
             │ Worker 0     │  │ Worker 1     │  │ Worker N-1   │
             │ MonoDinoAI   │  │ MonoDinoAI   │  │ MonoDinoAI   │
             │ (--headless) │  │ (--headless) │  │ (--headless) │
             └──────────────┘  └──────────────┘  └──────────────┘
```

- **Training workflow:** Spawns $N$ headless `MonoDinoAI.exe` worker processes (no window or GPU context) running at uncapped CPU speed (~4,000+ env steps/sec with 10 workers), batched into a single PyTorch forward pass per tick.
- **Inference workflow:** Spawns 1 regular 60 FPS visual `MonoDinoAI.exe` window connected over the same shared-memory interface, running pure greedy inference ($\epsilon = 0$) with the best saved weights.
- **Manual play:** Running `MonoDinoAI.exe` directly without `--shm` launches a normal playable game (`Space` to jump, `F` for fullscreen, `Esc` to exit).

---

## Prerequisites

- **OS:** Windows (uses Windows Named Memory-Mapped Files and Win32 Events)
- **.NET SDK:** .NET 9.0+
- **Python:** Python 3.10+ with `torch` and `numpy`

### Setup

1. **Build the C# game (Release recommended for fastest headless training):**
   ```powershell
   dotnet build MonoDinoAI/MonoDinoAI.csproj -c Release
   ```

2. **Set up the Python environment (if not already created):**
   ```powershell
   uv venv ai\.venv --python 3.10
   uv pip install --python ai\.venv\Scripts\python.exe numpy torch --index-url https://download.pytorch.org/whl/cpu
   ```
   *(CPU PyTorch is recommended here: for a small `6 → 32 → 16 → 2` MLP, CPU avoids GPU kernel launch and transfer overhead.)*

---

## Usage

### 1. Training Workflow (Parallel Headless)

Runs $N$ headless game processes in parallel, trains the DQN, and saves both the latest checkpoint and the best-performing weights (tracked by rolling 20-episode average reward).

```powershell
# Train with 10 parallel headless workers (default)
.\ai\.venv\Scripts\python.exe ai\main.py --train --workers 10

# Start fresh (ignore any saved checkpoint) and stop after 200,000 env steps
.\ai\.venv\Scripts\python.exe ai\main.py --train --workers 10 --steps 200000 --fresh

# Train under a custom model name
.\ai\.venv\Scripts\python.exe ai\main.py --train --workers 16 --model dino_v3
```

Press `Ctrl+C` at any time to cleanly shut down all worker processes and save the latest checkpoint.

#### Saved Artifacts (`ai/models/`)
| File | Description |
| :--- | :--- |
| `<model>.pt` | Latest model weights (saved periodically & on shutdown; used to resume training) |
| `<model>_best.pt` | Best model weights by 20-episode rolling average reward (used by `--infer`) |
| `<model>_epsilon.txt` | Current exploration rate $\epsilon$ for resuming training |
| `<model>_best_score.txt` | Best rolling average reward recorded so far |

### 2. Inference Workflow (Visual 60 FPS)

Launches a single regular game window and plays using `<model>_best.pt` (falling back to `<model>.pt` if no best checkpoint exists yet) with $\epsilon = 0$ and no weight updates.

```powershell
# Watch the best weights play
.\ai\.venv\Scripts\python.exe ai\main.py --infer

# Watch a specific model or explicit weights file
.\ai\.venv\Scripts\python.exe ai\main.py --infer --model dino_v3
.\ai\.venv\Scripts\python.exe ai\main.py --infer --weights ai\models\dummy_v2_best.pt
```

Close the game window or press `Esc` / `Ctrl+C` to stop.

### CLI Options (`ai/main.py`)

| Flag | Default | Description |
| :--- | :--- | :--- |
| `--train` | *(default)* | Run parallel headless training workflow |
| `--infer` | `false` | Run single-window visual inference workflow |
| `--workers N` | `10` | Number of parallel headless game processes (training only) |
| `--model NAME` | `dummy_v2` | Checkpoint filename prefix under `ai/models/` |
| `--weights PATH` | `None` | Explicit `.pt` file path for `--infer` |
| `--steps N` | `None` | Stop training after `N` total environment steps (unlimited if omitted) |
| `--fresh` | `false` | Ignore existing checkpoint and start training from scratch |
| `--exe PATH` | *(auto)* | Path to `MonoDinoAI.exe` (auto-detects `Release`, then `Debug`) |

---

## Environment Specification

### Observation Space (`float32[6]`, normalized to `[0, 1]`)
| Index | Feature | Normalization |
| :--- | :--- | :--- |
| `0` | Distance to next obstacle (`PosX1`) | `clamp(PosX1 / (SpawnX + spawnWidthMin), 0, 1)` (`1.0` if none ahead) |
| `1` | Next obstacle width | `clamp(Width / spawnWidthMax, 0, 1)` (`0.0` if none ahead) |
| `2` | Next obstacle height | `clamp(Height / spawnHeightMax, 0, 1)` (`0.0` if none ahead) |
| `3` | Player vertical velocity (`VelocityY`) | `clamp((VelocityY + 27) / 54, 0, 1)` |
| `4` | Player height above ground | `clamp((PosY - GroundY) / 210, 0, 1)` |
| `5` | Game speed | `clamp(gameSpeed / maxGameSpeed, 0, 1)` |

### Action Space (`int32`, discrete)
- `0` — Do nothing
- `1` — Jump (effective when on the ground)

### Rewards
- `+0.05` per surviving frame
- `+9.90` bonus when passing an obstacle
- `-100.0` on collision (resets episode)

---

## Shared Memory IPC Protocol

This protocol is game-agnostic and can be reused to connect any other Windows game or simulator to `ai/shm_env.py`.

### Memory Layout (Little-Endian)
Total size: `16 + 64 * num_workers` bytes.

**Header (16 bytes, offset `0`):**
| Offset | Type | Field | Notes |
| :--- | :--- | :--- | :--- |
| `0` | `uint32` | `magic` | `0x4D444149` (`"MDAI"`) |
| `4` | `uint32` | `version` | `1` |
| `8` | `uint32` | `num_workers` | Number of worker slots ($N$) |
| `12` | `int32` | `global_command` | `0 = RUN`, `1 = SHUTDOWN` |

**Worker Slot $i$ (64 bytes, offset `16 + i * 64`, cache-line aligned):**
| Rel. Offset | Type | Field | Writer |
| :--- | :--- | :--- | :--- |
| `0..23` | `float32[6]` | `state` | Worker $i$ |
| `24..27` | `float32` | `reward` | Worker $i$ |
| `28` | `uint8` | `done` | Worker $i$ |
| `29` | `uint8` | `has_transition` | Worker $i$ (`0` on reset, `1` on step) |
| `30..31` | `uint8[2]` | padding | — |
| `32..35` | `int32` | `action` | Python |
| `36..39` | `int32` | `command` | Python (`0 = RUN`, `1 = SHUTDOWN`) |
| `40..63` | `uint8[24]` | padding | — |

### Synchronization Handshake
For each worker $i$, two auto-reset Win32 Named Events are created:
- `<shm_name>_StepReady_<i>` — signaled by Worker $i$ after writing `state`, `reward`, and `done`.
- `<shm_name>_ActionReady_<i>` — signaled by Python after writing `action` and `command`.

1. Python creates the named Memory-Mapped File and events, then spawns $N$ workers with `--shm <shm_name> --worker-id <i> --num-workers <N>` (plus `--headless` when training).
2. Each worker writes its initial state and signals `StepReady_<i>`.
3. Python waits on all `StepReady` events via `WaitForMultipleObjects(..., bWaitAll=True)`, runs batched inference, writes all $N$ actions, and signals all `ActionReady` events.
4. Each worker wakes up, steps the game by 1 frame, writes `(next_state, reward, done)`, and signals `StepReady_<i>`.

---

## Project Structure

```text
MonoDinoAI/
├── MonoDinoAI/
│   ├── Program.cs              # Entry point: CLI parsing, headless worker loop, or visual Game1
│   ├── Game1.cs                # MonoGame visual loop (inference via SHM or manual play)
│   ├── SharedMemoryClient.cs   # Windows MemoryMappedFile + EventWaitHandle worker client
│   ├── World.cs                # Physics, obstacle spawning, collision, normalization, rewards
│   ├── Player.cs               # Jump & gravity mechanics
│   └── Obstacle.cs             # Obstacle geometry & passed-state tracking
├── ai/
│   ├── main.py                 # PyTorch DQN training (--train) and visual inference (--infer)
│   ├── shm_env.py              # SharedMemoryVecEnv: Windows MMF/Win32 Events + process manager
│   └── models/                 # Saved .pt checkpoints and epsilon/score metadata
└── README.md
```
