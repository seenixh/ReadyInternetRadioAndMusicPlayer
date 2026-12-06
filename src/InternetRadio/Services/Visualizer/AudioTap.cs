using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace InternetRadio.Services.Visualizer;

/// <summary>
/// Listens to what the radio is playing so the visualizer, the VU meters and the spectrum analyzer can react to it. Uses Windows'
/// per-process loopback capture, which hears only this app; if that isn't available it falls back to everything the
/// speakers play. Samples land in a small ring buffer as interleaved stereo floats, and running levels are kept for
/// the meters. One capture is shared: it runs while anything holds a lease from <see cref="Acquire"/>.
/// </summary>
internal sealed class AudioTap : IDisposable
{
    public const int SampleRate = 48000;
    private const int Capacity = SampleRate * 2; // one second of stereo

    /// <summary>The app's one capture of its own sound.</summary>
    public static AudioTap Shared { get; } = new();

    private readonly float[] _ring = new float[Capacity];
    private readonly object _lock = new();
    private int _write;
    private int _available;
    private long _totalFrames;

    // Levels since the meters last looked: sums of squares, sample peaks, and filter state for bass/treble.
    private double _sumL, _sumR, _sumBass, _sumTreble;
    private float _peakL, _peakR;
    private int _levelFrames;
    private float _lp1, _lp2, _hp1, _hp2;
    private const float BassCoeff = 0.0258f;   // one-pole low-pass at about 200 Hz (48 kHz)
    private const float TrebleCoeff = 0.325f;  // one-pole low-pass at about 3 kHz, subtracted for the high-pass

    private readonly object _usersLock = new();
    private int _users;

    private Thread? _thread;
    private volatile bool _stop;
    private WasapiLoopbackCapture? _fallback;
    private int _fallbackChannels;

    public string Source { get; private set; } = "";

    /// <summary>Starts listening (if nothing else is) until the returned lease is disposed.</summary>
    public IDisposable Acquire()
    {
        lock (_usersLock)
        {
            if (_users++ == 0) Start();
        }
        return new Lease(this);
    }

    private void Release()
    {
        lock (_usersLock)
        {
            if (--_users == 0) Stop();
        }
    }

    private sealed class Lease(AudioTap owner) : IDisposable
    {
        private AudioTap? _owner = owner;

        public void Dispose()
        {
            Interlocked.Exchange(ref _owner, null)?.Release();
        }
    }

    private void Start()
    {
        if (_thread != null || _fallback != null) return;
        _stop = false;
        _thread = new Thread(ProcessCaptureLoop) { IsBackground = true, Name = "VisualizerAudio" };
        _thread.Start();
    }

    private void Stop()
    {
        _stop = true;
        _thread?.Join(1000);
        _thread = null;
        if (_fallback != null)
        {
            try { _fallback.StopRecording(); } catch { }
            _fallback.Dispose();
            _fallback = null;
        }
        lock (_lock)
        {
            _available = 0;
            Array.Clear(_ring);
            ResetLevels();
        }
    }

    /// <summary>
    /// Levels of everything heard since the last call (RMS and peak, 0–1 of full scale), or null if nothing came in.
    /// </summary>
    public AudioLevels? ReadLevels()
    {
        lock (_lock)
        {
            if (_levelFrames == 0) return null;
            double n = _levelFrames;
            var levels = new AudioLevels(
                (float)Math.Sqrt(_sumL / n), (float)Math.Sqrt(_sumR / n),
                (float)Math.Sqrt(_sumBass / n), (float)Math.Sqrt(_sumTreble / n),
                _peakL, _peakR);
            _sumL = _sumR = _sumBass = _sumTreble = 0;
            _peakL = _peakR = 0;
            _levelFrames = 0;
            return levels;
        }
    }

    private void ResetLevels()
    {
        _sumL = _sumR = _sumBass = _sumTreble = 0;
        _peakL = _peakR = 0;
        _levelFrames = 0;
        _lp1 = _lp2 = _hp1 = _hp2 = 0;
    }

    /// <summary>Takes up to <paramref name="maxFrames"/> stereo frames of the newest audio.</summary>
    public int Read(float[] dest, int maxFrames)
    {
        lock (_lock)
        {
            int frames = Math.Min(_available / 2, maxFrames);
            int start = (_write - frames * 2 + Capacity) % Capacity;
            for (int i = 0; i < frames * 2; i++) dest[i] = _ring[(start + i) % Capacity];
            _available = 0;
            return frames;
        }
    }

    /// <summary>
    /// Copies the newest <paramref name="frames"/> stereo frames into <paramref name="dest"/> without using them up,
    /// and returns how many frames have come in altogether (so a caller can tell whether anything new arrived).
    /// </summary>
    public long ReadLatest(float[] dest, int frames)
    {
        lock (_lock)
        {
            int count = frames * 2;
            int start = (_write - count + Capacity) % Capacity;
            int first = Math.Min(count, Capacity - start);
            Array.Copy(_ring, start, dest, 0, first);
            if (first < count) Array.Copy(_ring, 0, dest, first, count - first);
            return _totalFrames;
        }
    }

    public void Dispose()
    {
        lock (_usersLock)
        {
            _users = 0;
            Stop();
        }
    }

    private void Push(ReadOnlySpan<float> stereo)
    {
        lock (_lock)
        {
            foreach (var s in stereo)
            {
                _ring[_write] = s;
                _write = (_write + 1) % Capacity;
            }
            _available = Math.Min(Capacity, _available + stereo.Length);
            _totalFrames += stereo.Length / 2;

            // Meter levels. Bass is the mono mix through two low-pass stages; treble is what's left after two
            // stages that take away everything below about 3 kHz.
            for (int i = 0; i + 1 < stereo.Length; i += 2)
            {
                float l = stereo[i], r = stereo[i + 1];
                _sumL += l * l;
                _sumR += r * r;
                float al = Math.Abs(l), ar = Math.Abs(r);
                if (al > _peakL) _peakL = al;
                if (ar > _peakR) _peakR = ar;
                float mono = (l + r) * 0.5f;
                _lp1 += BassCoeff * (mono - _lp1);
                _lp2 += BassCoeff * (_lp1 - _lp2);
                _sumBass += _lp2 * _lp2;
                _hp1 += TrebleCoeff * (mono - _hp1);
                float high = mono - _hp1;
                _hp2 += TrebleCoeff * (high - _hp2);
                float treble = high - _hp2;
                _sumTreble += treble * treble;
            }
            _levelFrames += stereo.Length / 2;
        }
    }

    // ------------------------------------------------------------------ per-process loopback (Windows 10 2004+/11)

    private void ProcessCaptureLoop()
    {
        IAudioClient? client = null;
        IAudioCaptureClient? capture = null;
        try
        {
            client = ActivateProcessLoopback();
            var format = new WaveFormatEx
            {
                wFormatTag = 3, // IEEE float
                nChannels = 2,
                nSamplesPerSec = SampleRate,
                wBitsPerSample = 32,
                nBlockAlign = 8,
                nAvgBytesPerSec = SampleRate * 8,
            };
            const uint flags = 0x00020000 /* LOOPBACK */ | 0x00040000 /* EVENTCALLBACK */ | 0x80000000 /* AUTOCONVERTPCM */ |
                               0x08000000 /* SRC_DEFAULT_QUALITY */;
            Check(client.Initialize(0, flags, 200_000, 0, ref format, IntPtr.Zero), "initialize capture");
            using var ready = new AutoResetEvent(false);
            Check(client.SetEventHandle(ready.SafeWaitHandle.DangerousGetHandle()), "set capture event");
            var iid = typeof(IAudioCaptureClient).GUID;
            Check(client.GetService(ref iid, out var service), "get capture service");
            capture = (IAudioCaptureClient)service;
            Check(client.Start(), "start capture");
            Source = "this app";
            Log.Info("Visualizer is listening to this app's audio");

            var buffer = new float[SampleRate];
            while (!_stop)
            {
                ready.WaitOne(100);
                while (!_stop && capture.GetNextPacketSize(out uint packet) == 0 && packet > 0)
                {
                    if (capture.GetBuffer(out IntPtr data, out uint frames, out uint bufferFlags, out _, out _) != 0) break;
                    int count = (int)Math.Min(frames * 2, (uint)buffer.Length);
                    if ((bufferFlags & 0x2) != 0) Array.Clear(buffer, 0, count); // silent
                    else Marshal.Copy(data, buffer, 0, count);
                    capture.ReleaseBuffer(frames);
                    Push(buffer.AsSpan(0, count));
                }
            }
            client.Stop();
        }
        catch (Exception ex)
        {
            Log.Info($"Per-app audio capture isn't available ({ex.Message}); the visualizer will listen to all sound instead");
            if (!_stop) StartFallback();
        }
        finally
        {
            if (capture != null) Marshal.ReleaseComObject(capture);
            if (client != null) Marshal.ReleaseComObject(client);
        }
    }

    private static IAudioClient ActivateProcessLoopback()
    {
        var parameters = new ActivationParams
        {
            ActivationType = 1, // AUDIOCLIENT_ACTIVATION_TYPE_PROCESS_LOOPBACK
            TargetProcessId = (uint)Environment.ProcessId,
            ProcessLoopbackMode = 0, // include this process and its children
        };
        IntPtr paramsPtr = Marshal.AllocHGlobal(Marshal.SizeOf<ActivationParams>());
        IntPtr variantPtr = Marshal.AllocHGlobal(Marshal.SizeOf<BlobVariant>());
        try
        {
            Marshal.StructureToPtr(parameters, paramsPtr, false);
            var variant = new BlobVariant { vt = 65 /* VT_BLOB */, cbSize = (uint)Marshal.SizeOf<ActivationParams>(), pBlobData = paramsPtr };
            Marshal.StructureToPtr(variant, variantPtr, false);

            var handler = new ActivationHandler();
            var iid = typeof(IAudioClient).GUID;
            Check(ActivateAudioInterfaceAsync("VAD\\Process_Loopback", ref iid, variantPtr, handler, out var operation), "activate");
            if (!handler.Done.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException("Audio activation timed out");
            Check(operation.GetActivateResult(out int hr, out object iface), "get activation result");
            Check(hr, "activate process loopback");
            return (IAudioClient)iface;
        }
        finally
        {
            Marshal.FreeHGlobal(variantPtr);
            Marshal.FreeHGlobal(paramsPtr);
        }
    }

    // ------------------------------------------------------------------ fallback: whole-system loopback

    private void StartFallback()
    {
        try
        {
            var capture = new WasapiLoopbackCapture();
            _fallbackChannels = capture.WaveFormat.Channels;
            bool isFloat = capture.WaveFormat.Encoding == WaveFormatEncoding.IeeeFloat ||
                           (capture.WaveFormat is WaveFormatExtensible ext && ext.SubFormat == new Guid("00000003-0000-0010-8000-00aa00389b71"));
            if (!isFloat || capture.WaveFormat.BitsPerSample != 32)
            {
                capture.Dispose();
                Log.Info("Speaker audio isn't in a format the visualizer can read");
                return;
            }
            capture.DataAvailable += (_, e) =>
            {
                int channels = _fallbackChannels;
                int frames = e.BytesRecorded / (4 * channels);
                var samples = MemoryMarshal.Cast<byte, float>(e.Buffer.AsSpan(0, frames * 4 * channels));
                Span<float> stereo = frames * 2 <= 8192 ? stackalloc float[frames * 2] : new float[frames * 2];
                for (int f = 0; f < frames; f++)
                {
                    stereo[f * 2] = samples[f * channels];
                    stereo[f * 2 + 1] = samples[f * channels + (channels > 1 ? 1 : 0)];
                }
                Push(stereo);
            };
            capture.StartRecording();
            _fallback = capture;
            Source = "all sound";
        }
        catch (Exception ex)
        {
            Log.Error("The visualizer couldn't listen to any audio", ex);
        }
    }

    private static void Check(int hr, string what)
    {
        if (hr < 0) throw new COMException($"Couldn't {what}", hr);
    }

    // ------------------------------------------------------------------ COM interop

    [DllImport("Mmdevapi.dll", ExactSpelling = true, PreserveSig = true)]
    private static extern int ActivateAudioInterfaceAsync([MarshalAs(UnmanagedType.LPWStr)] string deviceInterfacePath,
        ref Guid riid, IntPtr activationParams, IActivateAudioInterfaceCompletionHandler completionHandler,
        out IActivateAudioInterfaceAsyncOperation operation);

    [StructLayout(LayoutKind.Sequential)]
    private struct ActivationParams
    {
        public int ActivationType;
        public uint TargetProcessId;
        public int ProcessLoopbackMode;
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct BlobVariant
    {
        [FieldOffset(0)] public ushort vt;
        [FieldOffset(8)] public uint cbSize;
        [FieldOffset(16)] public IntPtr pBlobData;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    private struct WaveFormatEx
    {
        public ushort wFormatTag;
        public ushort nChannels;
        public int nSamplesPerSec;
        public int nAvgBytesPerSec;
        public ushort nBlockAlign;
        public ushort wBitsPerSample;
        public ushort cbSize;
    }

    [ComImport, Guid("41D949AB-9862-444A-80F6-C261334DA5EB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IActivateAudioInterfaceCompletionHandler
    {
        [PreserveSig] int ActivateCompleted(IActivateAudioInterfaceAsyncOperation operation);
    }

    [ComImport, Guid("72A22D78-CDE4-431D-B8CC-843A71199B6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IActivateAudioInterfaceAsyncOperation
    {
        [PreserveSig] int GetActivateResult(out int activateResult, [MarshalAs(UnmanagedType.IUnknown)] out object activatedInterface);
    }

    [ComImport, Guid("94ea2b94-e9cc-49e0-c0ff-ee64ca8f5b90"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAgileObject
    {
    }

    [ComVisible(true)]
    private sealed class ActivationHandler : IActivateAudioInterfaceCompletionHandler, IAgileObject
    {
        public ManualResetEventSlim Done { get; } = new(false);

        public int ActivateCompleted(IActivateAudioInterfaceAsyncOperation operation)
        {
            Done.Set();
            return 0;
        }
    }

    [ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioClient
    {
        [PreserveSig] int Initialize(int shareMode, uint streamFlags, long bufferDuration, long periodicity, ref WaveFormatEx format, IntPtr sessionGuid);
        [PreserveSig] int GetBufferSize(out uint frames);
        [PreserveSig] int GetStreamLatency(out long latency);
        [PreserveSig] int GetCurrentPadding(out uint padding);
        [PreserveSig] int IsFormatSupported(int shareMode, IntPtr format, out IntPtr closest);
        [PreserveSig] int GetMixFormat(out IntPtr format);
        [PreserveSig] int GetDevicePeriod(out long defaultPeriod, out long minimumPeriod);
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        [PreserveSig] int Reset();
        [PreserveSig] int SetEventHandle(IntPtr handle);
        [PreserveSig] int GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
    }

    [ComImport, Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioCaptureClient
    {
        [PreserveSig] int GetBuffer(out IntPtr data, out uint frames, out uint flags, out ulong devicePosition, out ulong qpcPosition);
        [PreserveSig] int ReleaseBuffer(uint frames);
        [PreserveSig] int GetNextPacketSize(out uint frames);
    }
}

/// <summary>Sound levels over a short stretch: RMS per channel and band, and sample peaks (0–1 of full scale).</summary>
internal readonly record struct AudioLevels(float Left, float Right, float Bass, float Treble, float PeakLeft, float PeakRight);
