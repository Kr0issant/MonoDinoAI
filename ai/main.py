import argparse
import os
import time
from collections import deque
from typing import Optional

import numpy as np
import torch
import torch.nn as nn
import torch.optim as optim
from torch.distributions.categorical import Categorical

from shm_env import STATE_SIZE, SharedMemoryVecEnv, WorkerExitedError, find_game_executable

SCRIPT_DIR = os.path.dirname(os.path.abspath(__file__))
PROJECT_ROOT = os.path.dirname(SCRIPT_DIR)
MODELS_DIR = os.path.join(SCRIPT_DIR, "models")

ACTION_SIZE = 4  # 0: Run/Coast, 1: Jump/Double-Jump, 2: Duck/Fast-Fall, 3: Jetpack

# PPO Hyperparameters (CleanRL-style defaults tuned for fast 2D arcade control)
LEARNING_RATE = 3e-4
GAMMA = 0.99
GAE_LAMBDA = 0.95
ROLLOUT_STEPS = 256
PPO_EPOCHS = 4
MINIBATCH_SIZE = 256
CLIP_COEF = 0.2
VF_COEF = 0.5
ENT_COEF = 0.01
MAX_GRAD_NORM = 0.5

SAVE_EVERY_UPDATES = 10
BEST_AVG_WINDOW = 50

device = torch.device("cuda" if torch.cuda.is_available() else "cpu")


def layer_init(layer: nn.Linear, std: float = np.sqrt(2.0), bias_const: float = 0.0) -> nn.Linear:
    nn.init.orthogonal_(layer.weight, std)
    nn.init.constant_(layer.bias, bias_const)
    return layer


class ActorCritic(nn.Module):
    def __init__(self, state_size: int = STATE_SIZE, action_size: int = ACTION_SIZE):
        super().__init__()
        self.critic = nn.Sequential(
            layer_init(nn.Linear(state_size, 128)),
            nn.Tanh(),
            layer_init(nn.Linear(128, 128)),
            nn.Tanh(),
            layer_init(nn.Linear(128, 1), std=1.0),
        )
        self.actor = nn.Sequential(
            layer_init(nn.Linear(state_size, 128)),
            nn.Tanh(),
            layer_init(nn.Linear(128, 128)),
            nn.Tanh(),
            layer_init(nn.Linear(128, action_size), std=0.01),
        )

    def get_value(self, x: torch.Tensor) -> torch.Tensor:
        return self.critic(x).squeeze(-1)

    def get_action_and_value(
        self, x: torch.Tensor, action: Optional[torch.Tensor] = None
    ) -> tuple[torch.Tensor, torch.Tensor, torch.Tensor, torch.Tensor]:
        logits = self.actor(x)
        probs = Categorical(logits=logits)
        if action is None:
            action = probs.sample()
        return action, probs.log_prob(action), probs.entropy(), self.critic(x).squeeze(-1)

    def get_greedy_action(self, x: torch.Tensor) -> torch.Tensor:
        return torch.argmax(self.actor(x), dim=-1)


def checkpoint_paths(model_name: str) -> dict[str, str]:
    return {
        "latest": os.path.join(MODELS_DIR, f"{model_name}.pt"),
        "best": os.path.join(MODELS_DIR, f"{model_name}_best.pt"),
    }


def atomic_save(obj: object, path: str) -> None:
    os.makedirs(MODELS_DIR, exist_ok=True)
    tmp_path = path + ".tmp"
    torch.save(obj, tmp_path)
    os.replace(tmp_path, path)


def run_training(
    exe_path: str,
    model_name: str,
    num_workers: int,
    max_steps: Optional[int],
    fresh: bool,
) -> None:
    paths = checkpoint_paths(model_name)

    agent = ActorCritic().to(device)
    optimizer = optim.Adam(agent.parameters(), lr=LEARNING_RATE, eps=1e-5)

    env_steps = 0
    updates = 0
    best_avg_reward = float("-inf")

    if not fresh and os.path.exists(paths["latest"]):
        print(f"Loading PPO checkpoint from {paths['latest']}...")
        ckpt = torch.load(paths["latest"], map_location=device, weights_only=False)
        agent.load_state_dict(ckpt["model"])
        if "optimizer" in ckpt:
            optimizer.load_state_dict(ckpt["optimizer"])
        env_steps = int(ckpt.get("env_steps", 0))
        updates = int(ckpt.get("updates", 0))
        best_avg_reward = float(ckpt.get("best_avg_reward", float("-inf")))
        print(
            f"Resumed PPO (env_steps={env_steps}, updates={updates}, "
            f"best_avg_reward={best_avg_reward:.2f})."
        )
    else:
        print("Starting fresh PPO training.")

    # Rollout storage tensors: (ROLLOUT_STEPS, num_workers, ...)
    obs_buf = torch.zeros((ROLLOUT_STEPS, num_workers, STATE_SIZE), dtype=torch.float32, device=device)
    actions_buf = torch.zeros((ROLLOUT_STEPS, num_workers), dtype=torch.int64, device=device)
    logprobs_buf = torch.zeros((ROLLOUT_STEPS, num_workers), dtype=torch.float32, device=device)
    rewards_buf = torch.zeros((ROLLOUT_STEPS, num_workers), dtype=torch.float32, device=device)
    dones_buf = torch.zeros((ROLLOUT_STEPS, num_workers), dtype=torch.float32, device=device)
    values_buf = torch.zeros((ROLLOUT_STEPS, num_workers), dtype=torch.float32, device=device)

    episode_rewards = np.zeros(num_workers, dtype=np.float32)
    recent_episode_rewards: deque[float] = deque(maxlen=BEST_AVG_WINDOW)
    completed_episodes = 0

    batch_size = ROLLOUT_STEPS * num_workers
    minibatch_size = min(MINIBATCH_SIZE, batch_size)

    print(
        f"Starting headless PPO training: workers={num_workers}, rollout={ROLLOUT_STEPS} "
        f"(batch={batch_size}), model={model_name}, device={device}, exe={exe_path}"
    )

    with SharedMemoryVecEnv(exe_path=exe_path, num_workers=num_workers, headless=True) as env:
        next_obs = torch.from_numpy(env.reset()).to(device=device, dtype=torch.float32)
        next_done = torch.zeros(num_workers, dtype=torch.float32, device=device)
        start_time = time.perf_counter()

        try:
            while max_steps is None or env_steps < max_steps:
                rollout_start = time.perf_counter()

                # 1. Collect rollout across all N headless workers
                for step in range(ROLLOUT_STEPS):
                    obs_buf[step] = next_obs
                    dones_buf[step] = next_done

                    with torch.no_grad():
                        action, logprob, _, value = agent.get_action_and_value(next_obs)

                    values_buf[step] = value
                    actions_buf[step] = action
                    logprobs_buf[step] = logprob

                    next_obs_np, rewards_np, dones_np = env.step(action.cpu().numpy())
                    rewards_buf[step] = torch.from_numpy(rewards_np).to(device=device, dtype=torch.float32)
                    next_obs = torch.from_numpy(next_obs_np).to(device=device, dtype=torch.float32)
                    next_done = torch.from_numpy(dones_np.astype(np.float32)).to(device=device)

                    episode_rewards += rewards_np
                    for i in range(num_workers):
                        if dones_np[i]:
                            recent_episode_rewards.append(float(episode_rewards[i]))
                            episode_rewards[i] = 0.0
                            completed_episodes += 1

                    env_steps += num_workers

                # 2. Compute GAE advantages & returns
                with torch.no_grad():
                    next_value = agent.get_value(next_obs)
                    advantages = torch.zeros_like(rewards_buf)
                    last_gae_lam = torch.zeros(num_workers, dtype=torch.float32, device=device)

                    for t in reversed(range(ROLLOUT_STEPS)):
                        if t == ROLLOUT_STEPS - 1:
                            next_nonterminal = 1.0 - next_done
                            next_values = next_value
                        else:
                            next_nonterminal = 1.0 - dones_buf[t + 1]
                            next_values = values_buf[t + 1]

                        delta = rewards_buf[t] + GAMMA * next_values * next_nonterminal - values_buf[t]
                        last_gae_lam = delta + GAMMA * GAE_LAMBDA * next_nonterminal * last_gae_lam
                        advantages[t] = last_gae_lam

                    returns = advantages + values_buf

                # 3. Flatten rollout & run PPO clipped optimization epochs
                b_obs = obs_buf.reshape(-1, STATE_SIZE)
                b_actions = actions_buf.reshape(-1)
                b_logprobs = logprobs_buf.reshape(-1)
                b_advantages = advantages.reshape(-1)
                b_returns = returns.reshape(-1)

                b_inds = np.arange(batch_size)
                pg_loss_val = 0.0
                v_loss_val = 0.0
                ent_val = 0.0
                approx_kl = 0.0

                for _ in range(PPO_EPOCHS):
                    np.random.shuffle(b_inds)
                    for start in range(0, batch_size, minibatch_size):
                        mb_inds = b_inds[start : start + minibatch_size]

                        _, new_logprob, entropy, new_value = agent.get_action_and_value(
                            b_obs[mb_inds], b_actions[mb_inds]
                        )
                        logratio = new_logprob - b_logprobs[mb_inds]
                        ratio = logratio.exp()

                        with torch.no_grad():
                            approx_kl = float(((ratio - 1.0) - logratio).mean().item())

                        mb_adv = b_advantages[mb_inds]
                        mb_adv = (mb_adv - mb_adv.mean()) / (mb_adv.std() + 1e-8)

                        pg_loss1 = -mb_adv * ratio
                        pg_loss2 = -mb_adv * torch.clamp(ratio, 1.0 - CLIP_COEF, 1.0 + CLIP_COEF)
                        pg_loss = torch.max(pg_loss1, pg_loss2).mean()

                        v_loss = 0.5 * ((new_value - b_returns[mb_inds]) ** 2).mean()
                        entropy_loss = entropy.mean()

                        loss = pg_loss - ENT_COEF * entropy_loss + VF_COEF * v_loss

                        optimizer.zero_grad()
                        loss.backward()
                        nn.utils.clip_grad_norm_(agent.parameters(), MAX_GRAD_NORM)
                        optimizer.step()

                        pg_loss_val = float(pg_loss.item())
                        v_loss_val = float(v_loss.item())
                        ent_val = float(entropy_loss.item())

                updates += 1
                sps = batch_size / max(time.perf_counter() - rollout_start, 1e-6)
                avg_r = float(np.mean(recent_episode_rewards)) if recent_episode_rewards else 0.0

                if len(recent_episode_rewards) >= BEST_AVG_WINDOW and avg_r > best_avg_reward:
                    best_avg_reward = avg_r
                    atomic_save(agent.state_dict(), paths["best"])
                    print(
                        f"*** New best PPO model saved! avg_reward({BEST_AVG_WINDOW})="
                        f"{best_avg_reward:.2f} at {env_steps} steps ***"
                    )

                if updates % SAVE_EVERY_UPDATES == 0:
                    atomic_save(
                        {
                            "model": agent.state_dict(),
                            "optimizer": optimizer.state_dict(),
                            "env_steps": env_steps,
                            "updates": updates,
                            "best_avg_reward": best_avg_reward,
                        },
                        paths["latest"],
                    )

                print(
                    f"upd={updates:>4d} | steps={env_steps:>8d} | sps={sps:>6.0f} | "
                    f"ep={completed_episodes:>5d} | avg_r={avg_r:>6.2f} | best={best_avg_reward:>6.2f} | "
                    f"pg={pg_loss_val:+.4f} | vf={v_loss_val:.4f} | ent={ent_val:.3f} | kl={approx_kl:.4f}"
                )

        except KeyboardInterrupt:
            print("\nTraining interrupted by user. Saving final checkpoint...")
        except WorkerExitedError as e:
            print(f"\nWorker exited unexpectedly ({e}). Saving checkpoint...")
        finally:
            atomic_save(
                {
                    "model": agent.state_dict(),
                    "optimizer": optimizer.state_dict(),
                    "env_steps": env_steps,
                    "updates": updates,
                    "best_avg_reward": best_avg_reward,
                },
                paths["latest"],
            )
            if not os.path.exists(paths["best"]):
                atomic_save(agent.state_dict(), paths["best"])
            elapsed = time.perf_counter() - start_time
            print(
                f"Saved PPO checkpoint to {paths['latest']} "
                f"(total_steps={env_steps}, updates={updates}, elapsed={elapsed:.1f}s)."
            )


def run_inference(exe_path: str, model_name: str, weights_path: Optional[str], stochastic: bool) -> None:
    paths = checkpoint_paths(model_name)

    if weights_path:
        selected_weights = weights_path
    elif os.path.exists(paths["best"]):
        selected_weights = paths["best"]
    elif os.path.exists(paths["latest"]):
        selected_weights = paths["latest"]
        print(f"Best weights not found; falling back to latest checkpoint: {selected_weights}")
    else:
        raise FileNotFoundError(
            f"No trained weights found for '{model_name}' in {MODELS_DIR}. "
            "Run training first: python ai/main.py --train"
        )

    agent = ActorCritic().to(device)
    loaded = torch.load(selected_weights, map_location=device, weights_only=False)
    state_dict = loaded["model"] if isinstance(loaded, dict) and "model" in loaded else loaded
    agent.load_state_dict(state_dict)
    agent.eval()

    policy_mode = "stochastic" if stochastic else "greedy"
    print(f"Starting PPO inference ({policy_mode}): weights={selected_weights}, device={device}")
    print("Close the game window or press Escape / Ctrl+C to stop.")

    episode_reward = 0.0
    episodes = 0

    with SharedMemoryVecEnv(exe_path=exe_path, num_workers=1, headless=False) as env:
        try:
            obs = torch.from_numpy(env.reset()).to(device=device, dtype=torch.float32)
            while True:
                with torch.no_grad():
                    if stochastic:
                        action, _, _, _ = agent.get_action_and_value(obs)
                    else:
                        action = agent.get_greedy_action(obs)

                next_obs_np, rewards_np, dones_np = env.step(action.cpu().numpy())
                obs = torch.from_numpy(next_obs_np).to(device=device, dtype=torch.float32)
                episode_reward += float(rewards_np[0])

                if dones_np[0]:
                    episodes += 1
                    print(f"[Inference] Episode {episodes} finished | total_reward={episode_reward:.2f}")
                    episode_reward = 0.0
        except (KeyboardInterrupt, WorkerExitedError):
            print("\nInference stopped.")


def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser(description="MonoDinoAI PyTorch PPO (Cross-Platform Shared Memory IPC)")
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--train", action="store_true", help="Run parallel headless PPO training (default)")
    mode.add_argument("--infer", action="store_true", help="Run visual inference with best weights")

    parser.add_argument("--workers", type=int, default=10, help="Number of parallel headless workers (default: 10)")
    parser.add_argument("--model", type=str, default="dino_ppo", help="Model name prefix (default: dino_ppo)")
    parser.add_argument("--weights", type=str, default=None, help="Explicit .pt weights path for --infer")
    parser.add_argument("--stochastic", action="store_true", help="Sample actions stochastically during --infer")
    parser.add_argument("--steps", type=int, default=None, help="Stop training after N total env steps")
    parser.add_argument("--fresh", action="store_true", help="Ignore existing checkpoint and train from scratch")
    parser.add_argument("--exe", type=str, default=None, help="Path to MonoDinoAI executable (auto-detected if omitted)")
    return parser.parse_args()


if __name__ == "__main__":
    args = parse_args()
    exe_path = args.exe or find_game_executable(PROJECT_ROOT)

    if args.infer:
        run_inference(
            exe_path=exe_path,
            model_name=args.model,
            weights_path=args.weights,
            stochastic=args.stochastic,
        )
    else:
        run_training(
            exe_path=exe_path,
            model_name=args.model,
            num_workers=args.workers,
            max_steps=args.steps,
            fresh=args.fresh,
        )
