import argparse
import os
import random
import time
from collections import deque
from typing import Optional

import numpy as np
import torch
import torch.nn as nn
import torch.optim as optim

from shm_env import STATE_SIZE, SharedMemoryVecEnv, WorkerExitedError, find_game_executable

SCRIPT_DIR = os.path.dirname(os.path.abspath(__file__))
PROJECT_ROOT = os.path.dirname(SCRIPT_DIR)
MODELS_DIR = os.path.join(SCRIPT_DIR, "models")

ACTION_SIZE = 4  # 0: Run/Coast, 1: Jump/Double-Jump, 2: Duck/Fast-Fall, 3: Jetpack
LEARNING_RATE = 0.0005
DISCOUNT_FACTOR = 0.99

MIN_EPSILON = 0.05
DECAY_RATE = 0.9997
DECAY_FREQUENCY = 10

TRAIN_FREQUENCY = 16
TARGET_UPDATE_FREQUENCY = 2500
BATCH_SIZE = 128
MIN_REPLAY_SIZE = 2000
MAX_BUFFER_SIZE = 100000
SAVE_FREQUENCY = 5000
LOG_FREQUENCY = 2000
BEST_AVG_WINDOW = 20

device = torch.device("cuda" if torch.cuda.is_available() else "cpu")


class DQN(nn.Module):
    def __init__(self, state_size: int = STATE_SIZE, action_size: int = ACTION_SIZE):
        super().__init__()
        self.net = nn.Sequential(
            nn.Linear(state_size, 128),
            nn.ReLU(),
            nn.Linear(128, 64),
            nn.ReLU(),
            nn.Linear(64, action_size),
        )

    def forward(self, x: torch.Tensor) -> torch.Tensor:
        return self.net(x)


def checkpoint_paths(model_name: str) -> dict[str, str]:
    return {
        "latest": os.path.join(MODELS_DIR, f"{model_name}.pt"),
        "best": os.path.join(MODELS_DIR, f"{model_name}_best.pt"),
        "epsilon": os.path.join(MODELS_DIR, f"{model_name}_epsilon.txt"),
        "best_score": os.path.join(MODELS_DIR, f"{model_name}_best_score.txt"),
    }


def atomic_save_weights(model: nn.Module, path: str) -> None:
    os.makedirs(MODELS_DIR, exist_ok=True)
    tmp_path = path + ".tmp"
    torch.save(model.state_dict(), tmp_path)
    os.replace(tmp_path, path)


def atomic_save_text(value: str, path: str) -> None:
    os.makedirs(MODELS_DIR, exist_ok=True)
    tmp_path = path + ".tmp"
    with open(tmp_path, "w", encoding="utf-8") as f:
        f.write(value)
    os.replace(tmp_path, path)


def select_actions_batched(q_model: DQN, states: np.ndarray, epsilon: float) -> np.ndarray:
    num_workers = states.shape[0]
    with torch.no_grad():
        state_tensor = torch.from_numpy(states).to(device=device, dtype=torch.float32)
        q_values = q_model(state_tensor)
        actions = torch.argmax(q_values, dim=1).cpu().numpy().astype(np.int32)

    if epsilon > 0.0:
        explore_mask = np.random.random(num_workers) <= epsilon
        if np.any(explore_mask):
            actions[explore_mask] = np.random.randint(0, ACTION_SIZE, size=int(explore_mask.sum()))

    return actions


def train_step(
    q_model: DQN,
    target_model: DQN,
    optimizer: optim.Optimizer,
    loss_fn: nn.Module,
    replay_buffer: deque,
    batch_size: int,
) -> float:
    batch = random.sample(replay_buffer, batch_size)

    states = torch.tensor(np.array([x[0] for x in batch]), dtype=torch.float32, device=device)
    actions = torch.tensor([x[1] for x in batch], dtype=torch.int64, device=device).unsqueeze(1)
    rewards = torch.tensor([x[2] for x in batch], dtype=torch.float32, device=device)
    next_states = torch.tensor(np.array([x[3] for x in batch]), dtype=torch.float32, device=device)
    dones = torch.tensor([x[4] for x in batch], dtype=torch.float32, device=device)

    current_q = q_model(states).gather(1, actions).squeeze(1)
    with torch.no_grad():
        # Double DQN: online network selects best next action, target network evaluates it
        next_actions = q_model(next_states).argmax(dim=1, keepdim=True)
        next_q = target_model(next_states).gather(1, next_actions).squeeze(1)
        target_q = rewards + DISCOUNT_FACTOR * next_q * (1.0 - dones)

    loss = loss_fn(current_q, target_q)

    optimizer.zero_grad()
    loss.backward()
    torch.nn.utils.clip_grad_norm_(q_model.parameters(), max_norm=10.0)
    optimizer.step()
    return float(loss.item())


def run_training(
    exe_path: str,
    model_name: str,
    num_workers: int,
    max_steps: Optional[int],
    fresh: bool,
) -> None:
    paths = checkpoint_paths(model_name)

    q_model = DQN().to(device)
    target_model = DQN().to(device)
    optimizer = optim.Adam(q_model.parameters(), lr=LEARNING_RATE)
    loss_fn = nn.SmoothL1Loss()
    replay_buffer: deque = deque(maxlen=MAX_BUFFER_SIZE)

    epsilon = 1.0
    best_avg_reward = float("-inf")

    if not fresh and os.path.exists(paths["latest"]):
        print(f"Loading checkpoint from {paths['latest']}...")
        state_dict = torch.load(paths["latest"], map_location=device, weights_only=True)
        q_model.load_state_dict(state_dict)

        if os.path.exists(paths["epsilon"]):
            try:
                with open(paths["epsilon"], "r", encoding="utf-8") as f:
                    epsilon = float(f.read().strip())
            except (OSError, ValueError):
                pass

        if os.path.exists(paths["best_score"]):
            try:
                with open(paths["best_score"], "r", encoding="utf-8") as f:
                    best_avg_reward = float(f.read().strip())
            except (OSError, ValueError):
                pass

        print(f"Resumed (epsilon={epsilon:.4f}, best_avg_reward={best_avg_reward:.2f}).")
    else:
        print("Starting fresh training.")

    target_model.load_state_dict(q_model.state_dict())
    target_model.eval()

    episode_rewards = np.zeros(num_workers, dtype=np.float32)
    recent_episode_rewards: deque[float] = deque(maxlen=BEST_AVG_WINDOW)
    completed_episodes = 0

    env_steps = 0
    grad_steps = 0
    last_loss = 0.0
    last_log_step = 0
    last_save_step = 0
    last_target_step = 0
    last_decay_step = 0
    last_train_step = 0

    print(
        f"Starting headless training: workers={num_workers}, model={model_name}, "
        f"device={device}, exe={exe_path}"
    )

    with SharedMemoryVecEnv(exe_path=exe_path, num_workers=num_workers, headless=True) as env:
        states = env.reset()
        start_time = time.perf_counter()
        last_log_time = start_time

        try:
            while max_steps is None or env_steps < max_steps:
                actions = select_actions_batched(q_model, states, epsilon)
                next_states, rewards, dones = env.step(actions)

                for i in range(num_workers):
                    replay_buffer.append(
                        (states[i], int(actions[i]), float(rewards[i]), next_states[i], bool(dones[i]))
                    )
                    episode_rewards[i] += rewards[i]
                    if dones[i]:
                        recent_episode_rewards.append(float(episode_rewards[i]))
                        episode_rewards[i] = 0.0
                        completed_episodes += 1

                        if len(recent_episode_rewards) >= BEST_AVG_WINDOW:
                            avg_r = float(np.mean(recent_episode_rewards))
                            if avg_r > best_avg_reward:
                                best_avg_reward = avg_r
                                atomic_save_weights(q_model, paths["best"])
                                atomic_save_text(f"{best_avg_reward:.4f}", paths["best_score"])
                                print(
                                    f"*** New best model saved! avg_reward({BEST_AVG_WINDOW})="
                                    f"{best_avg_reward:.2f} at {env_steps} steps ***"
                                )

                states = next_states
                env_steps += num_workers

                if env_steps - last_decay_step >= DECAY_FREQUENCY and epsilon > MIN_EPSILON:
                    decays = (env_steps - last_decay_step) // DECAY_FREQUENCY
                    epsilon = max(MIN_EPSILON, epsilon * (DECAY_RATE ** decays))
                    last_decay_step += decays * DECAY_FREQUENCY

                if len(replay_buffer) >= MIN_REPLAY_SIZE and env_steps - last_train_step >= TRAIN_FREQUENCY:
                    updates = (env_steps - last_train_step) // TRAIN_FREQUENCY
                    for _ in range(updates):
                        last_loss = train_step(
                            q_model, target_model, optimizer, loss_fn, replay_buffer, BATCH_SIZE
                        )
                        grad_steps += 1
                    last_train_step += updates * TRAIN_FREQUENCY

                if env_steps - last_target_step >= TARGET_UPDATE_FREQUENCY:
                    target_model.load_state_dict(q_model.state_dict())
                    last_target_step = env_steps

                if env_steps - last_save_step >= SAVE_FREQUENCY:
                    atomic_save_weights(q_model, paths["latest"])
                    atomic_save_text(str(epsilon), paths["epsilon"])
                    last_save_step = env_steps

                if env_steps - last_log_step >= LOG_FREQUENCY:
                    now = time.perf_counter()
                    sps = (env_steps - last_log_step) / max(now - last_log_time, 1e-6)
                    avg_r = float(np.mean(recent_episode_rewards)) if recent_episode_rewards else 0.0
                    print(
                        f"steps={env_steps:>8d} | sps={sps:>7.0f} | eps={epsilon:.4f} | "
                        f"episodes={completed_episodes:>5d} | avg_r={avg_r:>7.2f} | "
                        f"best_r={best_avg_reward:>7.2f} | loss={last_loss:.4f} | grad={grad_steps}"
                    )
                    last_log_step = env_steps
                    last_log_time = now

        except KeyboardInterrupt:
            print("\nTraining interrupted by user. Saving final checkpoint...")
        except WorkerExitedError as e:
            print(f"\nWorker exited unexpectedly ({e}). Saving checkpoint...")
        finally:
            atomic_save_weights(q_model, paths["latest"])
            atomic_save_text(str(epsilon), paths["epsilon"])
            if not os.path.exists(paths["best"]):
                atomic_save_weights(q_model, paths["best"])
            elapsed = time.perf_counter() - start_time
            print(
                f"Saved latest weights to {paths['latest']} "
                f"(total_steps={env_steps}, elapsed={elapsed:.1f}s)."
            )


def run_inference(exe_path: str, model_name: str, weights_path: Optional[str]) -> None:
    paths = checkpoint_paths(model_name)

    if weights_path:
        selected_weights = weights_path
    elif os.path.exists(paths["best"]):
        selected_weights = paths["best"]
    elif os.path.exists(paths["latest"]):
        selected_weights = paths["latest"]
        print(f"Best weights not found; falling back to latest weights: {selected_weights}")
    else:
        raise FileNotFoundError(
            f"No trained weights found for '{model_name}' in {MODELS_DIR}. "
            "Run training first: python ai/main.py --train"
        )

    q_model = DQN().to(device)
    state_dict = torch.load(selected_weights, map_location=device, weights_only=True)
    q_model.load_state_dict(state_dict)
    q_model.eval()

    print(f"Starting inference workflow: weights={selected_weights}, device={device}")
    print("Close the game window or press Escape / Ctrl+C to stop.")

    episode_reward = 0.0
    episodes = 0

    with SharedMemoryVecEnv(exe_path=exe_path, num_workers=1, headless=False) as env:
        try:
            states = env.reset()
            while True:
                actions = select_actions_batched(q_model, states, epsilon=0.0)
                states, rewards, dones = env.step(actions)
                episode_reward += float(rewards[0])

                if dones[0]:
                    episodes += 1
                    print(f"[Inference] Episode {episodes} finished | total_reward={episode_reward:.2f}")
                    episode_reward = 0.0
        except (KeyboardInterrupt, WorkerExitedError):
            print("\nInference stopped.")


def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser(description="MonoDinoAI PyTorch DQN (Shared Memory IPC)")
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--train", action="store_true", help="Run parallel headless training (default)")
    mode.add_argument("--infer", action="store_true", help="Run visual inference with best weights")

    parser.add_argument("--workers", type=int, default=10, help="Number of parallel headless workers (default: 10)")
    parser.add_argument("--model", type=str, default="dino_v3", help="Model name prefix (default: dino_v3)")
    parser.add_argument("--weights", type=str, default=None, help="Explicit .pt weights path for --infer")
    parser.add_argument("--steps", type=int, default=None, help="Stop training after N total env steps")
    parser.add_argument("--fresh", action="store_true", help="Ignore existing checkpoint and train from scratch")
    parser.add_argument("--exe", type=str, default=None, help="Path to MonoDinoAI.exe (auto-detected if omitted)")
    return parser.parse_args()


if __name__ == "__main__":
    args = parse_args()
    exe_path = args.exe or find_game_executable(PROJECT_ROOT)

    if args.infer:
        run_inference(exe_path=exe_path, model_name=args.model, weights_path=args.weights)
    else:
        run_training(
            exe_path=exe_path,
            model_name=args.model,
            num_workers=args.workers,
            max_steps=args.steps,
            fresh=args.fresh,
        )
