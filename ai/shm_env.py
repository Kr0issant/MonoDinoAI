import ctypes
import mmap
import os
import struct
import subprocess
import time
from ctypes import wintypes
from typing import Optional

import numpy as np

MAGIC = 0x4D444149  # "MDAI"
VERSION = 1
HEADER_SIZE = 16
SLOT_SIZE = 64
STATE_SIZE = 6

CMD_RUN = 0
CMD_SHUTDOWN = 1

WAIT_OBJECT_0 = 0x00000000
WAIT_TIMEOUT = 0x00000102
WAIT_FAILED = 0xFFFFFFFF
MAXIMUM_WAIT_OBJECTS = 64

kernel32 = ctypes.WinDLL("kernel32", use_last_error=True)

kernel32.CreateEventW.argtypes = [
    wintypes.LPVOID,
    wintypes.BOOL,
    wintypes.BOOL,
    wintypes.LPCWSTR,
]
kernel32.CreateEventW.restype = wintypes.HANDLE

kernel32.SetEvent.argtypes = [wintypes.HANDLE]
kernel32.SetEvent.restype = wintypes.BOOL

kernel32.WaitForMultipleObjects.argtypes = [
    wintypes.DWORD,
    ctypes.POINTER(wintypes.HANDLE),
    wintypes.BOOL,
    wintypes.DWORD,
]
kernel32.WaitForMultipleObjects.restype = wintypes.DWORD

kernel32.CloseHandle.argtypes = [wintypes.HANDLE]
kernel32.CloseHandle.restype = wintypes.BOOL


class WorkerExitedError(RuntimeError):
    """Raised when a worker process terminates or requests shutdown."""


SLOT_DTYPE = np.dtype(
    [
        ("state", "<f4", (STATE_SIZE,)),  # offset 0..23
        ("reward", "<f4"),                # offset 24..27
        ("done", "u1"),                   # offset 28
        ("has_transition", "u1"),         # offset 29
        ("_pad0", "u1", (2,)),            # offset 30..31
        ("action", "<i4"),                # offset 32..35
        ("command", "<i4"),               # offset 36..39
        ("_pad1", "u1", (24,)),           # offset 40..63
    ]
)
assert SLOT_DTYPE.itemsize == SLOT_SIZE


def find_game_executable(project_root: str) -> str:
    candidates = [
        os.path.join(project_root, "MonoDinoAI", "bin", "Release", "net9.0", "MonoDinoAI.exe"),
        os.path.join(project_root, "MonoDinoAI", "bin", "Debug", "net9.0", "MonoDinoAI.exe"),
    ]
    for path in candidates:
        if os.path.isfile(path):
            return path
    raise FileNotFoundError(
        "Could not find MonoDinoAI.exe. Build the C# project first with:\n"
        "  dotnet build MonoDinoAI/MonoDinoAI.csproj -c Release"
    )


class SharedMemoryVecEnv:
    """
    OS-level vectorized environment bridge using a Windows Memory-Mapped File
    and Win32 Named Events. Spawns N isolated game processes (headless or visual)
    and synchronizes them in lockstep with zero-copy NumPy views.
    """

    def __init__(
        self,
        exe_path: str,
        num_workers: int = 10,
        headless: bool = True,
        shm_name: Optional[str] = None,
        wait_timeout_ms: int = 1000,
    ):
        if num_workers < 1:
            raise ValueError("num_workers must be >= 1")

        self.exe_path = exe_path
        self.num_workers = num_workers
        self.headless = headless
        self.shm_name = shm_name or f"MonoDinoAI_SHM_{os.getpid()}_{int(time.time() * 1000) & 0xFFFF}"
        self.wait_timeout_ms = wait_timeout_ms

        self._total_size = HEADER_SIZE + num_workers * SLOT_SIZE
        self._mm: Optional[mmap.mmap] = None
        self._slots: Optional[np.ndarray] = None
        self._step_events: list[int] = []
        self._action_events: list[int] = []
        self._procs: list[subprocess.Popen] = []
        self._closed = False

        try:
            self._init_ipc()
            self._spawn_workers()
        except Exception:
            self.close()
            raise

    def _init_ipc(self) -> None:
        self._mm = mmap.mmap(-1, self._total_size, tagname=self.shm_name)
        struct.pack_into("<IIIi", self._mm, 0, MAGIC, VERSION, self.num_workers, CMD_RUN)

        self._slots = np.frombuffer(
            self._mm, dtype=SLOT_DTYPE, count=self.num_workers, offset=HEADER_SIZE
        )
        self._slots["action"] = 0
        self._slots["command"] = CMD_RUN

        for i in range(self.num_workers):
            step_evt = kernel32.CreateEventW(None, False, False, f"{self.shm_name}_StepReady_{i}")
            if not step_evt:
                raise ctypes.WinError(ctypes.get_last_error())
            self._step_events.append(step_evt)

            action_evt = kernel32.CreateEventW(None, False, False, f"{self.shm_name}_ActionReady_{i}")
            if not action_evt:
                raise ctypes.WinError(ctypes.get_last_error())
            self._action_events.append(action_evt)

    def _spawn_workers(self) -> None:
        exe_dir = os.path.dirname(os.path.abspath(self.exe_path))
        for i in range(self.num_workers):
            cmd = [
                self.exe_path,
                "--shm",
                self.shm_name,
                "--worker-id",
                str(i),
                "--num-workers",
                str(self.num_workers),
            ]
            if self.headless:
                cmd.append("--headless")

            proc = subprocess.Popen(cmd, cwd=exe_dir)
            self._procs.append(proc)

    def _is_shutdown_requested(self) -> bool:
        if self._mm is None:
            return True
        return struct.unpack_from("<i", self._mm, 12)[0] == CMD_SHUTDOWN

    def _check_workers_alive(self) -> None:
        if self._is_shutdown_requested():
            raise WorkerExitedError("Shutdown requested via shared memory.")
        for i, proc in enumerate(self._procs):
            ret = proc.poll()
            if ret is not None:
                raise WorkerExitedError(f"Worker {i} exited with code {ret}.")

    def _wait_all_step_ready(self) -> None:
        for start in range(0, self.num_workers, MAXIMUM_WAIT_OBJECTS):
            chunk = self._step_events[start : start + MAXIMUM_WAIT_OBJECTS]
            arr = (wintypes.HANDLE * len(chunk))(*chunk)
            while True:
                res = kernel32.WaitForMultipleObjects(len(chunk), arr, True, self.wait_timeout_ms)
                if WAIT_OBJECT_0 <= res < WAIT_OBJECT_0 + len(chunk):
                    if self._is_shutdown_requested():
                        raise WorkerExitedError("Shutdown requested via shared memory.")
                    break
                if res == WAIT_TIMEOUT:
                    self._check_workers_alive()
                    continue
                if res == WAIT_FAILED:
                    raise ctypes.WinError(ctypes.get_last_error())
                raise WorkerExitedError(f"Unexpected wait result: 0x{res:X}")

    def reset(self) -> np.ndarray:
        """Wait for all workers to publish their initial state and return (N, 6) float32."""
        self._wait_all_step_ready()
        return self._slots["state"].copy()

    def step(self, actions: np.ndarray) -> tuple[np.ndarray, np.ndarray, np.ndarray]:
        """
        Send actions of shape (N,) to all workers, wake them up, wait for the next
        simulation tick, and return (next_states, rewards, dones).
        """
        self._slots["action"] = np.asarray(actions, dtype=np.int32)
        self._slots["command"] = CMD_RUN

        for evt in self._action_events:
            kernel32.SetEvent(evt)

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

        for evt in self._action_events:
            kernel32.SetEvent(evt)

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

        for evt in self._step_events:
            kernel32.CloseHandle(evt)
        self._step_events.clear()

        for evt in self._action_events:
            kernel32.CloseHandle(evt)
        self._action_events.clear()

        # Release NumPy view before closing mmap to avoid BufferError
        self._slots = None
        if self._mm is not None:
            self._mm.close()
            self._mm = None

    def __enter__(self) -> "SharedMemoryVecEnv":
        return self

    def __exit__(self, exc_type, exc_val, exc_tb) -> None:
        self.close()
