# MonoDinoAI

A Chrome-Dino-style runner built with **MonoGame (.NET 9)** trained using a **PyTorch Deep Q-Network (DQN)** over **cross-platform Shared Memory (file-backed `mmap`)**.

The project uses a game-agnostic, multi-process vectorized environment architecture (`SubprocVecEnv`-style): Python spawns $N$ isolated headless game processes, steps them in lockstep through zero-copy shared memory, and trains a single batched PyTorch policy. It has **no OS-specific dependencies** and works on **Windows, Linux, and macOS**.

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
- **Manual play:** Running `MonoDinoAI` directly without `--shm` launches a normal playable game (`Space` to jump, `F` for fullscreen, `Esc` to exit).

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
| `<model>.pt` | Latest model weights (saved periodically & on shutdown; used to resume training) |
| `<model>_best.pt` | Best model weights by 20-episode rolling average reward (used by `--infer`) |
| `<model>_epsilon.txt` | Current exploration rate $\epsilon$ for resuming training |
| `<model>_best_score.txt` | Best rolling average reward recorded so far |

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
| `--model NAME` | `dummy_v2` | Checkpoint filename prefix under `ai/models/` |
| `--weights PATH` | `None` | Explicit `.pt` file path for `--infer` |
| `--steps N` | `None` | Stop training after `N` total environment steps (unlimited if omitted) |
| `--fresh` | `false` | Ignore existing checkpoint and start training from scratch |
| `--exe PATH` | *(auto)* | Path to `MonoDinoAI` executable or `.dll` (auto-detects `Release`, then `Debug`) |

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
- `+0.01` per surviving frame
- `+1.00` bonus when passing an obstacle
- `-1.00` on collision (resets episode)
- `-0.03` when initiating a jump from the ground (prevents unnecessary bunny-hopping)
- `-0.005` when outputting Jump while airborne (discourages mid-air button mashing)

---

## Shared Memory IPC Protocol

This protocol is OS-independent and game-agnostic, and can be reused to connect any Windows, Linux, or macOS game/simulator to `ai/shm_env.py`.

- **Backing file:** Created automatically in `/dev/shm` on Linux (RAM-backed tmpfs) or the OS temp directory (`tempfile.gettempdir()`) on Windows/macOS, mapped into RAM via `mmap`, and unlinked on clean shutdown.

### Memory Layout (Little-Endian)
Total size: `16 + 64 * num_workers` bytes.

**Header (16 bytes, offset `0`):**
| Offset | Type | Field | Notes |
| :--- | :--- | :--- | :--- |
| `0` | `uint32` | `magic` | `0x4D444149` (`"MDAI"`) |
| `4` | `uint32` | `version` | `2` |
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
