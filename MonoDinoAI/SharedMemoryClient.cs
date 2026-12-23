using System;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Threading;

namespace MonoDinoAI
{
    public sealed class SharedMemoryClient : IDisposable
    {
        public const uint Magic = 0x4D444149; // "MDAI"
        public const uint Version = 4;
        public const int HeaderSize = 16;
        public const int SlotSize = 192;
        public const int StateSize = World.StateSize; // 36 floats = 144 bytes

        public const int CmdRun = 0;
        public const int CmdShutdown = 1;

        private const int GlobalCommandOffset = 12;
        private const int RewardOffset = 144;
        private const int DoneOffset = 148;
        private const int HasTransitionOffset = 149;
        private const int ActionOffset = 152;
        private const int CommandOffset = 156;

        private readonly long _slotOffset;
        private readonly FileStream _fileStream;
        private readonly MemoryMappedFile _mmf;
        private readonly MemoryMappedViewAccessor _accessor;
        private readonly Stream _ipcIn;
        private readonly Stream _ipcOut;
        private readonly byte[] _doorbellBuf = new byte[1];
        private bool _disposed;

        public SharedMemoryClient(string shmPath, int workerId, int numWorkers)
        {
            _slotOffset = HeaderSize + (long)workerId * SlotSize;
            long totalSize = HeaderSize + (long)numWorkers * SlotSize;

            // Reserve raw stdout for 1-byte IPC wakeups; route any Console.WriteLine to stderr
            _ipcIn = Console.OpenStandardInput();
            _ipcOut = Console.OpenStandardOutput();
            Console.SetOut(Console.Error);

            _fileStream = new FileStream(
                shmPath,
                FileMode.Open,
                FileAccess.ReadWrite,
                FileShare.ReadWrite | FileShare.Delete
            );
            _mmf = MemoryMappedFile.CreateFromFile(
                _fileStream,
                mapName: null,
                capacity: totalSize,
                access: MemoryMappedFileAccess.ReadWrite,
                inheritability: HandleInheritability.None,
                leaveOpen: false
            );
            _accessor = _mmf.CreateViewAccessor(0, totalSize, MemoryMappedFileAccess.ReadWrite);

            uint magic = _accessor.ReadUInt32(0);
            uint version = _accessor.ReadUInt32(4);
            if (magic != Magic || version != Version)
            {
                throw new InvalidOperationException(
                    $"Shared memory header mismatch (magic=0x{magic:X8}, version={version})."
                );
            }
        }

        public bool IsShutdownRequested()
        {
            return _accessor.ReadInt32(GlobalCommandOffset) == CmdShutdown
                || _accessor.ReadInt32(_slotOffset + CommandOffset) == CmdShutdown;
        }

        public void RequestShutdown()
        {
            if (!_disposed)
            {
                _accessor.Write(GlobalCommandOffset, CmdShutdown);
                Thread.MemoryBarrier();
                try
                {
                    _doorbellBuf[0] = 0;
                    _ipcOut.Write(_doorbellBuf, 0, 1);
                    _ipcOut.Flush();
                }
                catch
                {
                    // Pipe may already be closed
                }
            }
        }

        public void SendStep(float[] state, float reward, bool done, bool hasTransition)
        {
            for (int i = 0; i < StateSize; i++)
            {
                _accessor.Write(_slotOffset + i * 4, state[i]);
            }
            _accessor.Write(_slotOffset + RewardOffset, reward);
            _accessor.Write(_slotOffset + DoneOffset, (byte)(done ? 1 : 0));
            _accessor.Write(_slotOffset + HasTransitionOffset, (byte)(hasTransition ? 1 : 0));

            Thread.MemoryBarrier();
            _doorbellBuf[0] = 1;
            _ipcOut.Write(_doorbellBuf, 0, 1);
            _ipcOut.Flush();
        }

        public bool WaitForAction(out int action)
        {
            int bytesRead = _ipcIn.Read(_doorbellBuf, 0, 1);
            if (bytesRead <= 0)
            {
                action = 0;
                return false;
            }

            Thread.MemoryBarrier();
            if (IsShutdownRequested())
            {
                action = 0;
                return false;
            }

            action = _accessor.ReadInt32(_slotOffset + ActionOffset);
            return true;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            _ipcIn?.Dispose();
            _ipcOut?.Dispose();
            _accessor?.Dispose();
            _mmf?.Dispose();
            _fileStream?.Dispose();
        }
    }
}
