namespace InternetRadio.Services.Visualizer;

/// <summary>
/// Works out the spectrum of the newest audio: a Hann-windowed FFT of the last 4096 samples (about 85 ms) of both
/// channels at once. Results are power per FFT bin, in units of the signal's mean square, with the volume setting
/// divided back out so the display doesn't shrink when the radio is turned down.
/// </summary>
internal sealed class SpectrumAnalysis
{
    public const int Size = 4096;
    public const int Bins = Size / 2 + 1;
    public static double BinHz => (double)AudioTap.SampleRate / Size;

    private readonly float[] _samples = new float[Size * 2];
    private readonly double[] _re = new double[Size];
    private readonly double[] _im = new double[Size];
    private readonly double[] _window = new double[Size];
    private readonly double[] _cos = new double[Size / 2];
    private readonly double[] _sin = new double[Size / 2];
    private readonly int[] _reverse = new int[Size];
    private readonly double _scale;
    private long _lastFrames = -1;

    public double[] Left { get; } = new double[Bins];
    public double[] Right { get; } = new double[Bins];

    public SpectrumAnalysis()
    {
        double sum = 0;
        for (int i = 0; i < Size; i++)
        {
            _window[i] = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (Size - 1));
            sum += _window[i];
        }
        // A sine of amplitude A then reads A²/2 summed over its bins (the Hann window spreads it over 1.5 bins).
        _scale = 2 / (sum * sum * 1.5);
        for (int i = 0; i < Size / 2; i++)
        {
            _cos[i] = Math.Cos(2 * Math.PI * i / Size);
            _sin[i] = -Math.Sin(2 * Math.PI * i / Size);
        }
        int bits = (int)Math.Log2(Size);
        for (int i = 0; i < Size; i++)
        {
            int r = 0;
            for (int b = 0; b < bits; b++) r |= ((i >> b) & 1) << (bits - 1 - b);
            _reverse[i] = r;
        }
    }

    /// <summary>Analyses the newest audio. Returns false (and changes nothing) when no new sound has come in.</summary>
    public bool Update(AudioTap tap, double gain)
    {
        long total = tap.ReadLatest(_samples, Size);
        if (total == _lastFrames) return false;
        _lastFrames = total;

        // Left goes in the real part and right in the imaginary part: one FFT does both channels.
        for (int i = 0; i < Size; i++)
        {
            int j = _reverse[i];
            _re[j] = _samples[2 * i] * _window[i];
            _im[j] = _samples[2 * i + 1] * _window[i];
        }
        Transform();

        double scale = _scale / Math.Max(gain * gain, 1e-10);
        for (int k = 0; k < Bins; k++)
        {
            int nk = (Size - k) & (Size - 1);
            double zr = _re[k], zi = _im[k], cr = _re[nk], ci = -_im[nk];
            double lr = (zr + cr) * 0.5, li = (zi + ci) * 0.5;
            double rr = (zi - ci) * 0.5, ri = (cr - zr) * 0.5;
            Left[k] = (lr * lr + li * li) * scale;
            Right[k] = (rr * rr + ri * ri) * scale;
        }
        return true;
    }

    /// <summary>In-place radix-2 FFT of the bit-reversed data in _re/_im.</summary>
    private void Transform()
    {
        for (int len = 2; len <= Size; len <<= 1)
        {
            int half = len >> 1, step = Size / len;
            for (int start = 0; start < Size; start += len)
            {
                for (int k = 0; k < half; k++)
                {
                    double wr = _cos[k * step], wi = _sin[k * step];
                    int a = start + k, b = a + half;
                    double tr = _re[b] * wr - _im[b] * wi;
                    double ti = _re[b] * wi + _im[b] * wr;
                    _re[b] = _re[a] - tr;
                    _im[b] = _im[a] - ti;
                    _re[a] += tr;
                    _im[a] += ti;
                }
            }
        }
    }
}

/// <summary>
/// Groups FFT bins into log-spaced bands (30 Hz to 16 kHz) and turns each band's power into a display height from 0
/// to 1. Bands add up the power they cover, so music (which has roughly equal energy per octave) reads fairly even
/// from bass to treble; a gentle tilt lifts the treble a little more, as on most hi-fi analyzers.
/// </summary>
internal sealed class SpectrumBands
{
    public const double LowHz = 30;
    public const double HighHz = 16000;

    // Calibration, in dB of band power (mean square, full scale = 0 dB), for a 32-band display.
    public const double FloorDb = -62;
    public const double TopDb = -17;
    private const double TiltPerOctave = 1.0;

    private readonly int[] _first;
    private readonly int[] _last;
    private readonly double[][] _weights;
    private readonly double[] _offset;

    /// <summary><paramref name="count"/> bands of equal width from 30 Hz to 16 kHz.</summary>
    public SpectrumBands(int count) : this(EvenEdges(count)) { }

    /// <summary>One octave-wide band around each of <paramref name="centers"/>, like a graphic equalizer's.</summary>
    public static SpectrumBands Octaves(IReadOnlyList<double> centers) =>
        new(centers.Select(c => (c / Math.Sqrt(2), c * Math.Sqrt(2))).ToArray());

    private static (double Low, double High)[] EvenEdges(int count)
    {
        double ratio = Math.Pow(HighHz / LowHz, 1.0 / count);
        return Enumerable.Range(0, count).Select(b => (LowHz * Math.Pow(ratio, b), LowHz * Math.Pow(ratio, b + 1))).ToArray();
    }

    private SpectrumBands((double Low, double High)[] edges)
    {
        int count = edges.Length;
        Count = count;
        Centers = new double[count];
        _first = new int[count];
        _last = new int[count];
        _weights = new double[count][];
        _offset = new double[count];
        double binHz = SpectrumAnalysis.BinHz;
        double referenceOctaves = Math.Log2(HighHz / LowHz) / 32; // the calibration's band width
        for (int b = 0; b < count; b++)
        {
            var (lo, hi) = edges[b];
            hi = Math.Min(hi, AudioTap.SampleRate / 2.0);
            Centers[b] = Math.Sqrt(lo * hi);
            double e0 = lo / binHz, e1 = hi / binHz;
            int first = Math.Max(0, (int)Math.Floor(e0 + 0.5));
            int last = Math.Min(SpectrumAnalysis.Bins - 1, (int)Math.Floor(e1 + 0.5));
            var weights = new double[last - first + 1];
            for (int k = first; k <= last; k++)
                weights[k - first] = Math.Max(0, Math.Min(k + 0.5, e1) - Math.Max(k - 0.5, e0));
            _first[b] = first;
            _last[b] = last;
            _weights[b] = weights;
            // Fewer, wider bands collect more power; even that out so every layout reads the same height.
            _offset[b] = 10 * Math.Log10(referenceOctaves / Math.Log2(hi / lo)) + TiltPerOctave * Math.Log2(Centers[b] / 1000);
        }
    }

    public int Count { get; }

    /// <summary>Each band's center frequency in Hz.</summary>
    public double[] Centers { get; }

    /// <summary>Fills <paramref name="dest"/> with each band's height (0–1) from a power spectrum.</summary>
    public void Measure(double[] power, float[] dest)
    {
        for (int b = 0; b < Count; b++)
        {
            double sum = 0;
            var w = _weights[b];
            for (int k = _first[b]; k <= _last[b]; k++) sum += power[k] * w[k - _first[b]];
            double db = 10 * Math.Log10(sum + 1e-14) + _offset[b];
            dest[b] = (float)Math.Clamp((db - FloorDb) / (TopDb - FloorDb), 0, 1);
        }
    }
}
