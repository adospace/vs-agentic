using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace VsAgentic.Services.Dictation;

/// <summary>
/// Records the default microphone as 16 kHz mono 16-bit PCM through winmm, so
/// the extension needs no audio library. <see cref="Stop"/> returns a WAV file.
/// </summary>
/// <remarks>
/// winmm signals an event when a buffer is full (CALLBACK_EVENT); a reader
/// thread of this class copies the buffer and gives it back. No code runs in a
/// winmm callback, where calling other wave functions can deadlock. After
/// <see cref="Start"/> opened the device, only the reader thread calls winmm.
/// </remarks>
public sealed class WaveRecorder : IDisposable
{
    private const int SampleRate = 16000;
    private const int BufferBytes = SampleRate * 2 / 5;   // 200 ms
    private const int BufferCount = 4;
    // Keeps Azure's 60 s limit and a forgotten recording from growing without end.
    public const int MaxSeconds = 55;
    // How long Stop waits for the reader thread. It needs a few milliseconds;
    // a driver that hangs in waveInReset must not hang Visual Studio with it.
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(3);

    private readonly object _gate = new();
    private Recording? _current;

    /// <summary>Raised once, on the reader thread, when the recording reached <see cref="MaxSeconds"/>.</summary>
    public event Action? LimitReached;

    /// <summary>Peak level of the last buffer, 0..1. For a level indicator.</summary>
    public double Level => _current?.Level ?? 0;

    /// <summary>
    /// True when the last recording held nothing but zero samples. Windows
    /// records that when it blocks microphone access for desktop apps.
    /// </summary>
    public bool WasSilent { get; private set; }

    public bool IsRecording => _current is not null;

    public void Start()
    {
        lock (_gate)
        {
            if (_current is not null) return;
            WasSilent = false;
            var recording = new Recording(this);
            recording.Open();
            _current = recording;
        }
    }

    /// <summary>Stops and returns the recording as a WAV file; empty when nothing was recorded.</summary>
    public byte[] Stop()
    {
        lock (_gate)
        {
            var recording = _current;
            if (recording is null) return Array.Empty<byte>();
            _current = null;

            var pcm = recording.Finish();
            WasSilent = pcm.Length > 0 && recording.PeakAll == 0;
            return pcm.Length == 0 ? Array.Empty<byte>() : ToWav(pcm);
        }
    }

    public void Dispose()
    {
        try { Stop(); } catch { /* closing anyway */ }
    }

    private void RaiseLimitReached()
    {
        try { LimitReached?.Invoke(); } catch { /* the owner's problem */ }
    }

    /// <summary>
    /// One recording: its device, buffers, thread and audio. Nothing is shared
    /// with the next one, so a reader that outlives <see cref="Stop"/> can only
    /// touch what it owns.
    /// </summary>
    private sealed class Recording
    {
        private readonly WaveRecorder _owner;
        private readonly AutoResetEvent _signal = new(false);
        private readonly MemoryStream _pcm = new();
        private readonly IntPtr[] _headers = new IntPtr[BufferCount];
        private readonly IntPtr[] _data = new IntPtr[BufferCount];
        private IntPtr _device;
        private Thread? _reader;
        private volatile bool _stopRequested;

        public Recording(WaveRecorder owner) => _owner = owner;

        public double Level { get; private set; }
        public int PeakAll { get; private set; }

        public void Open()
        {
            var format = new WAVEFORMATEX
            {
                wFormatTag = 1,
                nChannels = 1,
                nSamplesPerSec = SampleRate,
                nAvgBytesPerSec = SampleRate * 2,
                nBlockAlign = 2,
                wBitsPerSample = 16,
                cbSize = 0,
            };

            var result = waveInOpen(out _device, WAVE_MAPPER, ref format, _signal.SafeWaitHandle.DangerousGetHandle(), IntPtr.Zero, CALLBACK_EVENT);
            if (result != 0)
            {
                _signal.Dispose();
                if (result == 2 /* MMSYSERR_BADDEVICEID */ || waveInGetNumDevs() == 0)
                    throw new SpeechToTextException("No microphone was found.");
                // Measured: with "Let desktop apps access your microphone" off,
                // waveInOpen fails with 1 (MMSYSERR_ERROR); it does not record silence.
                throw new SpeechToTextException("The microphone could not be opened (error " + result + ").")
                {
                    MicrophoneRefused = true,
                };
            }

            for (var i = 0; i < BufferCount; i++)
            {
                _data[i] = Marshal.AllocHGlobal(BufferBytes);
                _headers[i] = Marshal.AllocHGlobal(HeaderSize);
                Queue(i);
            }

            waveInStart(_device);
            _reader = new Thread(ReadLoop) { IsBackground = true, Name = "VsAgentic dictation" };
            _reader.Start();
        }

        /// <summary>Ends the recording and returns its PCM.</summary>
        public byte[] Finish()
        {
            _stopRequested = true;
            _signal.Set();

            // The reader resets, drains, frees and closes the device. If it does
            // not finish, its buffers and event stay allocated: freeing memory
            // the driver may still write to would be worse than the leak.
            var finished = _reader!.Join(StopTimeout);
            lock (_pcm)
            {
                var pcm = _pcm.ToArray();
                if (finished)
                {
                    _signal.Dispose();
                    _pcm.Dispose();
                }
                return pcm;
            }
        }

        private void ReadLoop()
        {
            // A worker thread: an exception here would take Visual Studio down.
            try
            {
                var next = 0;
                var limitHit = false;
                while (!_stopRequested)
                {
                    _signal.WaitOne();
                    // Buffers fill in the order they were queued; take every full one.
                    while (!_stopRequested && IsDone(next))
                    {
                        Take(next);
                        if (!limitHit && _pcm.Length >= (long)SampleRate * 2 * MaxSeconds)
                        {
                            // No buffer goes back, so the recording ends; the owner calls Stop.
                            limitHit = true;
                            _owner.RaiseLimitReached();
                        }
                        if (!limitHit) Requeue(next);
                        next = (next + 1) % BufferCount;
                    }
                }

                // Reset marks every queued buffer done, the partly filled one with
                // what it holds; no callback runs, so nothing can wait on us here.
                waveInReset(_device);
                for (var i = 0; i < BufferCount; i++)
                {
                    var index = (next + i) % BufferCount;
                    if (IsDone(index)) Take(index);
                }
            }
            catch
            {
                // Nothing can be reported from here; Stop returns what was read.
            }
            finally
            {
                try { Release(); } catch { }
            }
        }

        private void Take(int index)
        {
            var header = Marshal.PtrToStructure<WAVEHDR>(_headers[index]);
            // Taken: a buffer not given back after the limit must not be read
            // again when Stop drains the queue. Requeue rewrites the header anyway.
            Marshal.WriteInt32(_headers[index], FlagsOffset, (int)(header.dwFlags & ~(uint)WHDR_DONE));
            var count = (int)header.dwBytesRecorded;
            if (count <= 0) return;

            var chunk = new byte[count];
            Marshal.Copy(header.lpData, chunk, 0, count);

            var peak = 0;
            for (var i = 0; i + 1 < count; i += 2)
                peak = Math.Max(peak, Math.Abs((int)BitConverter.ToInt16(chunk, i)));
            Level = peak / 32768.0;
            if (peak > PeakAll) PeakAll = peak;

            lock (_pcm) _pcm.Write(chunk, 0, count);
        }

        private void Queue(int index)
        {
            Marshal.StructureToPtr(new WAVEHDR { lpData = _data[index], dwBufferLength = BufferBytes }, _headers[index], false);
            waveInPrepareHeader(_device, _headers[index], HeaderSize);
            waveInAddBuffer(_device, _headers[index], HeaderSize);
        }

        private void Requeue(int index)
        {
            waveInUnprepareHeader(_device, _headers[index], HeaderSize);
            Queue(index);
        }

        private bool IsDone(int index) =>
            (Marshal.ReadInt32(_headers[index], FlagsOffset) & WHDR_DONE) != 0;

        private void Release()
        {
            // The loop may have ended by an exception before its reset, with
            // buffers still queued: the driver must hand them back before they
            // are unprepared and freed. After a reset this does nothing.
            waveInReset(_device);
            for (var i = 0; i < BufferCount; i++)
            {
                waveInUnprepareHeader(_device, _headers[i], HeaderSize);
                Marshal.FreeHGlobal(_headers[i]);
                Marshal.FreeHGlobal(_data[i]);
                _headers[i] = IntPtr.Zero;
                _data[i] = IntPtr.Zero;
            }
            waveInClose(_device);
            _device = IntPtr.Zero;
            Level = 0;
        }
    }

    private static byte[] ToWav(byte[] pcm)
    {
        using var ms = new MemoryStream(44 + pcm.Length);
        using var w = new BinaryWriter(ms);
        w.Write(new[] { 'R', 'I', 'F', 'F' });
        w.Write(36 + pcm.Length);
        w.Write(new[] { 'W', 'A', 'V', 'E', 'f', 'm', 't', ' ' });
        w.Write(16);
        w.Write((short)1);
        w.Write((short)1);
        w.Write(SampleRate);
        w.Write(SampleRate * 2);
        w.Write((short)2);
        w.Write((short)16);
        w.Write(new[] { 'd', 'a', 't', 'a' });
        w.Write(pcm.Length);
        w.Write(pcm);
        w.Flush();
        return ms.ToArray();
    }

    // ---- winmm ----------------------------------------------------------

    private const int CALLBACK_EVENT = 0x00050000;
    // ((UINT)-1) passed as UINT_PTR: the default recording device.
    private static readonly UIntPtr WAVE_MAPPER = new(uint.MaxValue);
    private const int WHDR_DONE = 0x00000001;
    private static readonly int HeaderSize = Marshal.SizeOf(typeof(WAVEHDR));
    private static readonly int FlagsOffset = (int)Marshal.OffsetOf(typeof(WAVEHDR), nameof(WAVEHDR.dwFlags));

    [StructLayout(LayoutKind.Sequential)]
    private struct WAVEFORMATEX
    {
        public ushort wFormatTag;
        public ushort nChannels;
        public uint nSamplesPerSec;
        public uint nAvgBytesPerSec;
        public ushort nBlockAlign;
        public ushort wBitsPerSample;
        public ushort cbSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WAVEHDR
    {
        public IntPtr lpData;
        public uint dwBufferLength;
        public uint dwBytesRecorded;
        public IntPtr dwUser;
        public uint dwFlags;
        public uint dwLoops;
        public IntPtr lpNext;
        public IntPtr reserved;
    }

    [DllImport("winmm.dll")] private static extern uint waveInGetNumDevs();
    [DllImport("winmm.dll")] private static extern int waveInOpen(out IntPtr hwi, UIntPtr deviceId, ref WAVEFORMATEX format, IntPtr callback, IntPtr instance, int flags);
    [DllImport("winmm.dll")] private static extern int waveInPrepareHeader(IntPtr hwi, IntPtr header, int size);
    [DllImport("winmm.dll")] private static extern int waveInUnprepareHeader(IntPtr hwi, IntPtr header, int size);
    [DllImport("winmm.dll")] private static extern int waveInAddBuffer(IntPtr hwi, IntPtr header, int size);
    [DllImport("winmm.dll")] private static extern int waveInStart(IntPtr hwi);
    [DllImport("winmm.dll")] private static extern int waveInReset(IntPtr hwi);
    [DllImport("winmm.dll")] private static extern int waveInClose(IntPtr hwi);
}
