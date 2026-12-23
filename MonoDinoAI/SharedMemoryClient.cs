using System;
using System.IO.MemoryMappedFiles;
using System.Threading;

namespace MonoDinoAI
{
    public sealed class SharedMemoryClient : IDisposable
    {
        public const uint Magic = 0x4D444149; // "MDAI"
        public const uint Version = 1;
        public const int HeaderSize = 16;
        public const int SlotSize = 64;
        public const int StateSize = 6;

        public const int CmdRun = 0;
        public const int CmdShutdown = 1;

        private readonly int _workerId;
        private readonly long _slotOffset;
        private readonly MemoryMappedFile _mmf;
        private readonly MemoryMappedViewAccessor _accessor;
        private readonly EventWaitHandle _stepReadyEvent;
        private readonly EventWaitHandle _actionReadyEvent;
        private bool _disposed;

        public SharedMemoryClient(string shmName, int workerId, int numWorkers)
        {
            if (!OperatingSystem.IsWindows())
            {
                throw new PlatformNotSupportedException("Named shared memory IPC requires Windows.");
            }

            _workerId = workerId;
            _slotOffset = HeaderSize + (long)workerId * SlotSize;
            long totalSize = HeaderSize + (long)numWorkers * SlotSize;

            _mmf = MemoryMappedFile.OpenExisting(shmName, MemoryMappedFileRights.ReadWrite);
            _accessor = _mmf.CreateViewAccessor(0, totalSize, MemoryMappedFileAccess.ReadWrite);

            uint magic = _accessor.ReadUInt32(0);
            uint version = _accessor.ReadUInt32(4);
            if (magic != Magic || version != Version)
            {
                throw new InvalidOperationException(
                    $"Shared memory header mismatch (magic=0x{magic:X8}, version={version}).");
            }

            _stepReadyEvent = EventWaitHandle.OpenExisting($"{shmName}_StepReady_{workerId}");
            _actionReadyEvent = EventWaitHandle.OpenExisting($"{shmName}_ActionReady_{workerId}");
        }

        public bool IsShutdownRequested()
        {
            return _accessor.ReadInt32(12) == CmdShutdown
                || _accessor.ReadInt32(_slotOffset + 36) == CmdShutdown;
        }

        public void RequestShutdown()
        {
            if (!_disposed)
            {
                _accessor.Write(12, CmdShutdown);
                _stepReadyEvent.Set();
            }
        }

        public void SendStep(float[] state, float reward, bool done, bool hasTransition)
        {
            for (int i = 0; i < StateSize; i++)
            {
                _accessor.Write(_slotOffset + i * 4, state[i]);
            }
            _accessor.Write(_slotOffset + 24, reward);
            _accessor.Write(_slotOffset + 28, (byte)(done ? 1 : 0));
            _accessor.Write(_slotOffset + 29, (byte)(hasTransition ? 1 : 0));

            _stepReadyEvent.Set();
        }

        public bool WaitForAction(out int action, int timeoutMs = 5000)
        {
            while (true)
            {
                if (_actionReadyEvent.WaitOne(timeoutMs))
                {
                    if (IsShutdownRequested())
                    {
                        action = 0;
                        return false;
                    }

                    action = _accessor.ReadInt32(_slotOffset + 32);
                    return true;
                }

                if (IsShutdownRequested())
                {
                    action = 0;
                    return false;
                }
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            _stepReadyEvent?.Dispose();
            _actionReadyEvent?.Dispose();
            _accessor?.Dispose();
            _mmf?.Dispose();
        }
    }
}
