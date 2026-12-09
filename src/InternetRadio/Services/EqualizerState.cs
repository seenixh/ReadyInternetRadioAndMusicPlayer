namespace InternetRadio.Services;

/// <summary>What changed on the equalizer: something you hear, or only how the unit looks.</summary>
public enum EqualizerChange { Sound, Display }

/// <summary>
/// The settings of the 10-band graphic equalizer: one fader per octave from 31 Hz to 16 kHz, an output level, a low cut
/// and an IN/OUT switch, like a rack graphic EQ. The equalizer unit on the radio changes these; the player turns them
/// into LibVLC's equalizer.
/// </summary>
public sealed class EqualizerState
{
    public const int BandCount = 10;

    /// <summary>Center of each band in Hz: LibVLC's ISO octave bands (it is started with --no-equalizer-vlcfreqs).</summary>
    public static IReadOnlyList<double> Frequencies { get; } = new[] { 31.25, 62.5, 125, 250, 500, 1000, 2000, 4000, 8000, 16000 };

    /// <summary>Short labels for the faders.</summary>
    public static IReadOnlyList<string> Labels { get; } = new[] { "31", "63", "125", "250", "500", "1K", "2K", "4K", "8K", "16K" };

    public const float MinLevel = -12;
    public const float MaxLevel = 6;

    /// <summary>LibVLC's preamp that passes the sound through at its own level: its filter works 12 dB down.</summary>
    public const float UnityPreamp = 12;

    // A 75 Hz low cut, as extra cut on the bottom bands (12 dB an octave below 75 Hz)
    private static readonly float[] LowCutDb = { -15, -5, -1 };

    private readonly float[] _bands = new float[BandCount];
    private float _level;
    private bool _on;
    private bool _lowCut;
    private bool _fbq;
    private int _range = 12;
    private int _preset = -1;
    private string _presetName = "Flat";

    /// <summary>Something changed.</summary>
    public event EventHandler<EqualizerChange>? Changed;

    /// <summary>The equalizer is IN: the sound goes through it. OUT passes the sound by untouched.</summary>
    public bool On
    {
        get => _on;
        set
        {
            if (value == _on) return;
            _on = value;
            Raise(EqualizerChange.Sound);
        }
    }

    /// <summary>The 75 Hz low cut that takes away rumble and boom.</summary>
    public bool LowCut
    {
        get => _lowCut;
        set
        {
            if (value == _lowCut) return;
            _lowCut = value;
            Raise(EqualizerChange.Sound);
        }
    }

    /// <summary>FBQ display: the light in each fader follows how loud its band is, so the busiest bands stand out.</summary>
    public bool Fbq
    {
        get => _fbq;
        set
        {
            if (value == _fbq) return;
            _fbq = value;
            Raise(EqualizerChange.Display);
        }
    }

    /// <summary>How far the faders reach: ±12 dB, or ±6 dB for finer adjustments. Changing it keeps the faders where they are.</summary>
    public int Range
    {
        get => _range;
        set
        {
            value = value <= 6 ? 6 : 12;
            if (value == _range) return;
            float scale = value / (float)_range;
            for (int i = 0; i < BandCount; i++) _bands[i] *= scale;
            _range = value;
            Raise(EqualizerChange.Sound);
        }
    }

    /// <summary>Output level in dB, from <see cref="MinLevel"/> to <see cref="MaxLevel"/>.</summary>
    public float Level
    {
        get => _level;
        set
        {
            value = (float)Math.Round(Math.Clamp(value, MinLevel, MaxLevel), 1);
            if (value == _level) return;
            _level = value;
            _on = true;
            Raise(EqualizerChange.Sound);
        }
    }

    /// <summary>The preset the faders came from, or -1 once someone has moved them.</summary>
    public int Preset => _preset;

    /// <summary>Name of the preset the faders came from, "Flat", or "Custom" once someone has moved them.</summary>
    public string PresetName => _presetName;

    /// <summary>A band's gain in dB, within ±<see cref="Range"/>.</summary>
    public float GetBand(int band) => _bands[band];

    /// <summary>Moves one fader. Moving a fader switches the equalizer in, so you hear what you do.</summary>
    public void SetBand(int band, float db)
    {
        db = (float)Math.Round(Math.Clamp(db, -_range, _range), 1);
        if (db == _bands[band] && _on) return;
        _bands[band] = db;
        _on = true;
        _preset = -1;
        _presetName = "Custom";
        Raise(EqualizerChange.Sound);
    }

    /// <summary>All faders and the level to 0 dB. Leaves IN/OUT as it is.</summary>
    public void Flat()
    {
        Array.Clear(_bands);
        _level = 0;
        _preset = -1;
        _presetName = "Flat";
        Raise(EqualizerChange.Sound);
    }

    /// <summary>Sets the faders from one of LibVLC's presets, and switches the equalizer in.</summary>
    public void LoadPreset(int index, string name, IReadOnlyList<float> bands, float preamp)
    {
        float most = bands.Count == 0 ? 0 : bands.Max(Math.Abs);
        if (most > 6.05f) _range = 12;
        for (int i = 0; i < BandCount; i++)
            _bands[i] = i < bands.Count ? (float)Math.Round(Math.Clamp(bands[i], -_range, _range), 1) : 0;
        _level = (float)Math.Round(Math.Clamp(preamp - UnityPreamp, MinLevel, MaxLevel), 1);
        _preset = index;
        _presetName = name;
        _on = true;
        Raise(EqualizerChange.Sound);
    }

    /// <summary>Restores saved settings without telling anyone (the player applies them itself).</summary>
    public void Restore(bool on, float[]? bands, float level, bool lowCut, bool fbq, int range, int preset, string? presetName)
    {
        _on = on;
        _range = range <= 6 ? 6 : 12;
        for (int i = 0; i < BandCount; i++)
            _bands[i] = bands != null && i < bands.Length ? Math.Clamp(bands[i], -_range, _range) : 0;
        _level = Math.Clamp(level, MinLevel, MaxLevel);
        _lowCut = lowCut;
        _fbq = fbq;
        _preset = preset;
        _presetName = string.IsNullOrEmpty(presetName) ? (preset < 0 && _bands.All(b => b == 0) ? "Flat" : "Custom") : presetName;
    }

    /// <summary>Switches to other settings (a station's own equalizer, or the standard one), keeping the FBQ display as it is.</summary>
    public void Load(bool on, float[]? bands, float level, bool lowCut, int range, int preset, string? presetName)
    {
        Restore(on, bands, level, lowCut, _fbq, range, preset, presetName);
        Raise(EqualizerChange.Sound);
    }

    public float[] CopyBands() => (float[])_bands.Clone();

    /// <summary>What LibVLC is given for a band: the fader plus the low cut.</summary>
    public float VlcAmp(int band)
    {
        float db = _bands[band];
        if (_lowCut && band < LowCutDb.Length) db += LowCutDb[band];
        return Math.Clamp(db, -20, 20);
    }

    /// <summary>What LibVLC is given as its preamp.</summary>
    public float VlcPreamp => Math.Clamp(UnityPreamp + _level, 0, 20);

    /// <summary>"125 Hz", "1 kHz".</summary>
    public static string FrequencyName(int band) => Frequencies[band] >= 1000 ? $"{Frequencies[band] / 1000:0.#} kHz" : $"{Math.Round(Frequencies[band], MidpointRounding.AwayFromZero)} Hz"; // 63 Hz, as on the fader

    private void Raise(EqualizerChange change) => Changed?.Invoke(this, change);
}
