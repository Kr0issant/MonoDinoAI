import mmap
import os
import struct
import subprocess
import sys
import tempfile
import time
from typing import Optional

import numpy as np

MAGIC = 0x4D444149  # "MDAI"
VERSION = 3
HEADER_SIZE = 16
SLOT_SIZE = 192
STATE_SIZE = 32

CMD_RUN = 0
CMD_SHUTDOWN = 1


class WorkerExitedError(RuntimeError):
    """Raised when a worker process terminates or requests shutdown."""


SLOT_DTYPE = np.dtype(
    [
        ("state", "<f4", (STATE_SIZE,)),  # offset 0..127
        ("reward", "<f4"),                # offset 128..131
        ("done", "u1"),                   # offset 132
        ("has_transition", "u1"),         # offset 133
        ("_pad0", "u1", (2,)),            # offset 134..135
        ("action", "<i4"),                # offset 136..139
        ("command", "<i4"),               # offset 140..143
        ("_pad1", "u1", (48,)),           # offset 144..191
    ]
)
assert SLOT_DTYPE.itemsize == SLOT_SIZE


def _default_shm_dir() -> str:
    # Prefer RAM-backed tmpfs on Linux when available
    if os.path.isdir("/dev/shm") and os.access("/dev/shm", os.W_OK):
        return "/dev/shm"
    return tempfile.gettempdir()


def find_game_executable(project_root: str) -> str:
    exe_name = "MonoDinoAI.exe" if sys.platform == "win32" else "MonoDinoAI"
    candidates = [
        os.path.join(project_root, "MonoDinoAI", "bin", "Release", "net9.0", exe_name),
        os.path.join(project_root, "MonoDinoAI", "bin", "Debug", "net9.0", exe_name),
        os.path.join(project_root, "MonoDinoAI", "bin", "Release", "net9.0", "MonoDinoAI.dll"),
        os.path.join(project_root, "MonoDinoAI", "bin", "Debug", "net9.0", "MonoDinoAI.dll"),
    ]
    for path in candidates:
        if os.path.isfile(path):
            return path
    raise FileNotFoundError(
        "Could not find MonoDinoAI executable. Build the C# project first with:\n"
        "  dotnet build MonoDinoAI/MonoDinoAI.csproj -c Release"
    )


class SharedMemoryVecEnv:
    """
    Cross-platform (Windows, Linux, macOS) vectorized environment bridge using a
    file-backed memory-mapped file (mmap) for zero-copy data exchange and OS
    anonymous pipes (1-byte doorbells) for low-latency kernel wakeups.
    """

    def __init__(
        self,
        exe_path: str,
        num_workers: int = 10,
        headless: bool = True,
        shm_path: Optional[str] = None,
    ):
        if num_workers < 1:
            raise ValueError("num_workers must be >= 1")

        self.exe_path = exe_path
        self.num_workers = num_workers
        self.headless = headless
        if shm_path:
            self.shm_path = shm_path
        else:
            filename = f"monodinoai_shm_{os.getpid()}_{int(time.time() * 1000) & 0xFFFF}.bin"
            self.shm_path = os.path.join(_default_shm_dir(), filename)

        self._total_size = HEADER_SIZE + num_workers * SLOT_SIZE
        self._file = None
        self._mm: Optional[mmap.mmap] = None
        self._slots: Optional[np.ndarray] = None
        self._procs: list[subprocess.Popen] = []
        self._closed = False

        try:
            self._init_ipc()
            self._spawn_workers()
        except Exception:
            self.close()
            raise

    def _init_ipc(self) -> None:
        self._file = open(self.shm_path, "w+b")
        self._file.truncate(self._total_size)
        self._file.flush()

        self._mm = mmap.mmap(self._file.fileno(), self._total_size)
        struct.pack_into("<IIIi", self._mm, 0, MAGIC, VERSION, self.num_workers, CMD_RUN)

        self._slots = np.frombuffer(
            self._mm, dtype=SLOT_DTYPE, count=self.num_workers, offset=HEADER_SIZE
        )
        self._slots["action"] = 0
        self._slots["command"] = CMD_RUN

    def _spawn_workers(self) -> None:
        exe_dir = os.path.dirname(os.path.abspath(self.exe_path))
        base_cmd = ["dotnet", self.exe_path] if self.exe_path.endswith(".dll") else [self.exe_path]

        for i in range(self.num_workers):
            cmd = [
                *base_cmd,
                "--shm",
                self.shm_path,
                "--worker-id",
                str(i),
                "--num-workers",
                str(self.num_workers),
            ]
            if self.headless:
                cmd.append("--headless")

            proc = subprocess.Popen(
                cmd,
                cwd=exe_dir,
                stdin=subprocess.PIPE,
                stdout=subprocess.PIPE,
                bufsize=0,
            )
            self._procs.append(proc)

    def _is_shutdown_requested(self) -> bool:
        if self._mm is None:
            return True
        return struct.unpack_from("<i", self._mm, 12)[0] == CMD_SHUTDOWN

    def _wait_all_step_ready(self) -> None:
        for i, proc in enumerate(self._procs):
            assert proc.stdout is not None
            token = proc.stdout.read(1)
            if not token or token == b"\x00":
                raise WorkerExitedError(f"Worker {i} closed or requested shutdown.")

        if self._is_shutdown_requested():
            raise WorkerExitedError("Shutdown requested via shared memory.")

    def reset(self) -> np.ndarray:
        """Wait for all workers to publish their initial state and return (N, 6) float32."""
        self._wait_all_step_ready()
        return self._slots["state"].copy()

    def step(self, actions: np.ndarray) -> tuple[np.ndarray, np.ndarray, np.ndarray]:
        """
        Write actions of shape (N,) to all worker slots, wake all workers via
        1-byte pipe doorbells, wait for the next tick, and return (next_states, rewards, dones).
        """
        self._slots["action"] = np.asarray(actions, dtype=np.int32)
        self._slots["command"] = CMD_RUN

        for i, proc in enumerate(self._procs):
            assert proc.stdin is not None
            try:
                proc.stdin.write(b"\x01")
            except OSError as e:
                raise WorkerExitedError(f"Worker {i} pipe closed: {e}") from e

        self._wait_all_step_ready()

        next_states = self._slots["state"].copy()
        rewards = self._slots["reward"].copy()
        dones = self._slots["done"].astype(np.bool_, copy=True)
        return next_states, rewards, dones

    def close(self) -> None:
        if self._closed:
            return
        self._closed = True

        if self._mm is not None and self._slots is not None:
            struct.pack_into("<i", self._mm, 12, CMD_SHUTDOWN)
            self._slots["command"] = CMD_SHUTDOWN

        for proc in self._procs:
            if proc.stdin is not None:
                try:
                    proc.stdin.close()
                except OSError:
                    pass
            if proc.stdout is not None:
                try:
                    proc.stdout.close()
                except OSError:
                    pass

        for proc in self._procs:
            if proc.poll() is None:
                try:
                    proc.wait(timeout=2.0)
                except subprocess.TimeoutExpired:
                    proc.terminate()
                    try:
                        proc.wait(timeout=1.0)
                    except subprocess.TimeoutExpired:
                        proc.kill()
        self._procs.clear()

        # Release NumPy view before closing mmap to avoid BufferError
        self._slots = None
        if self._mm is not None:
            self._mm.close()
            self._mm = None

        if self._file is not None:
            self._file.close()
            self._file = None

        try:
            if os.path.exists(self.shm_path):
                os.remove(self.shm_path)
        except OSError:
            pass

    def __enter__(self) -> "SharedMemoryVecEnv":
        return self

    def __exit__(self, exc_type, exc_val, exc_tb) -> None:
        self.close()
