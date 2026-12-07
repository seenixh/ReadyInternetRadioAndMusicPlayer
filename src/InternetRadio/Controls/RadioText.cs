using System.Globalization;
using System.Windows.Media;

namespace InternetRadio.Controls;

/// <summary>
/// The color of the radio's text: the song and station on the modern radio's screen and on the vintage radio's
/// dial. It's each radio's own (white on the modern radio, the dial's ink on the vintage one), the album art's color, a
/// preset or any color from the color wheel. The symbols and labels on the keys, the radio's and its units', can
/// take it too; on the vintage radio's cream keys they take a deeper shade of it, so they stay readable.
/// </summary>
public static class RadioText
{
    public const string DefaultKey = "Default", AlbumKey = "Album";

    /// <summary>Each radio's own text color.</summary>
    public static readonly Color ModernOwn = Color.FromRgb(0xFF, 0xFF, 0xFF), VintageOwn = Color.FromRgb(0xFF, 0xC2, 0x64);

    public static IReadOnlyList<(string Name, Color Color)> Presets { get; } = new[]
    {
        ("White", Color.FromRgb(0xF4, 0xF4, 0xF4)),
        ("Amber", VintageOwn),
        ("Green", Color.FromRgb(0x7C, 0xF0, 0xB4)),
        ("Ice blue", Color.FromRgb(0x8F, 0xD0, 0xFF)),
        ("Red", Color.FromRgb(0xFF, 0x6B, 0x5E)),
        ("Violet", Color.FromRgb(0xC9, 0xA8, 0xFF)),
        ("Pink", Color.FromRgb(0xFF, 0x8F, 0xC8)),
    };

    private static Color? _preview;
    private static Color? _lastKeyInk;
    private static bool _watching;

    /// <summary>The text's color changed (or the keys' with it): a radio sets its text again.</summary>
    public static event EventHandler? Changed;

    /// <summary>The color on the dark keys changed: the units draw their keys again.</summary>
    public static event EventHandler? KeyInkChanged;

    /// <summary>The setting itself changed (not a preview or a new album): lists of the choices show it.</summary>
    public static event EventHandler? SettingChanged;

    private static Models.AppSettings Settings => App.Instance.Settings.Current;

    private static bool Vintage => Settings.WidgetStyle == "Vintage";

    /// <summary>What's chosen: <see cref="DefaultKey"/>, <see cref="AlbumKey"/> or a color as "#RRGGBB".</summary>
    public static string Key => Normalize(Settings.RadioTextColor);

    /// <summary>The keys' symbols and labels take the text's color.</summary>
    public static bool KeysMatch => Settings.RadioKeysMatchText;

    /// <summary>The text's color now, or null for each radio's own.</summary>
    public static Color? Text
    {
        get
        {
            if (_preview is { } preview) return preview;
            var key = Key;
            if (key == AlbumKey) return Readable(App.Instance.AlbumArt.Accent);
            return TryParse(key, out var color) ? color : null;
        }
    }

    /// <summary>The text's color as this radio shows it.</summary>
    public static Color Shown(bool vintage) => Text ?? (vintage ? VintageOwn : ModernOwn);

    /// <summary>The color for the symbols and labels on dark keys, or null when the keys keep their own.</summary>
    public static Color? KeyInk => KeysMatch ? Shown(Vintage) : null;

    /// <summary>Follows the album art, for when the text matches it. Each radio calls this; it only hooks up once.</summary>
    public static void Watch()
    {
        if (_watching) return;
        _watching = true;
        _lastKeyInk = KeyInk;
        App.Instance.AlbumArt.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Services.AlbumArtService.Accent) && Key == AlbumKey && _preview == null) Raise();
        };
    }

    public static void Use(string key)
    {
        _preview = null;
        Settings.RadioTextColor = Normalize(key);
        App.Instance.Settings.Save();
        Raise();
        SettingChanged?.Invoke(null, EventArgs.Empty);
    }

    public static void UseKeys(bool match)
    {
        Settings.RadioKeysMatchText = match;
        App.Instance.Settings.Save();
        Raise();
        SettingChanged?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>Shows a color on the radio without keeping it, while it's being picked; null goes back to the setting.</summary>
    public static void Preview(Color? color)
    {
        if (_preview == color) return;
        _preview = color;
        Raise();
    }

    private static void Raise()
    {
        Changed?.Invoke(null, EventArgs.Empty);
        var ink = KeyInk;
        if (ink == _lastKeyInk) return;
        _lastKeyInk = ink;
        KeyInkChanged?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>What's chosen, in words: for the menus.</summary>
    public static string Describe(string key)
    {
        key = Normalize(key);
        if (key == DefaultKey) return "Default";
        if (key == AlbumKey) return "Album art";
        return Presets.FirstOrDefault(p => ToHex(p.Color) == key).Name ?? key;
    }

    public static string ToHex(Color color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";

    public static bool TryParse(string? text, out Color color)
    {
        color = default;
        text = text?.Trim().TrimStart('#');
        if (text is not { Length: 6 } || !uint.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb)) return false;
        color = Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
        return true;
    }

    private static string Normalize(string? key) =>
        key == AlbumKey ? AlbumKey : TryParse(key, out var color) ? ToHex(color) : DefaultKey;

    /// <summary>
    /// A color made light enough to read on the radio's dark screen and keys: the album's color can be anything, so a
    /// dark one is mixed with white until it reads, keeping its hue.
    /// </summary>
    public static Color Readable(Color color)
    {
        for (double t = 0; t <= 1; t += 0.05)
        {
            var mixed = Mix(color, Colors.White, t);
            if (Luminance(mixed) >= 0.6) return mixed;
        }
        return Colors.White;
    }

    /// <summary>A deeper shade of a color, dark enough to read on the vintage radio's cream keys.</summary>
    public static Color OnCream(Color color)
    {
        for (double t = 0; t <= 1; t += 0.05)
        {
            var mixed = Mix(color, Color.FromRgb(0x24, 0x16, 0x0A), t);
            if (Luminance(mixed) <= 0.3) return mixed;
        }
        return Color.FromRgb(0x24, 0x16, 0x0A);
    }

    public static Color Mix(Color a, Color b, double t) => Color.FromRgb(
        (byte)Math.Round(a.R + (b.R - a.R) * t), (byte)Math.Round(a.G + (b.G - a.G) * t), (byte)Math.Round(a.B + (b.B - a.B) * t));

    public static Color WithAlpha(Color color, byte alpha) => Color.FromArgb(alpha, color.R, color.G, color.B);

    private static double Luminance(Color c) => (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255;

    // ------------------------------------------------------------------ hue, saturation and brightness, for the wheel

    public static Color FromHsv(double hue, double saturation, double value)
    {
        hue = ((hue % 360) + 360) % 360 / 60;
        int sector = (int)Math.Floor(hue);
        double f = hue - sector, p = value * (1 - saturation), q = value * (1 - saturation * f), t = value * (1 - saturation * (1 - f));
        var (r, g, b) = sector switch
        {
            0 => (value, t, p),
            1 => (q, value, p),
            2 => (p, value, t),
            3 => (p, q, value),
            4 => (t, p, value),
            _ => (value, p, q),
        };
        return Color.FromRgb((byte)Math.Round(r * 255), (byte)Math.Round(g * 255), (byte)Math.Round(b * 255));
    }

    public static (double Hue, double Saturation, double Value) ToHsv(Color color)
    {
        double r = color.R / 255.0, g = color.G / 255.0, b = color.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), delta = max - min;
        double hue = 0;
        if (delta > 0)
        {
            if (max == r) hue = 60 * (((g - b) / delta) % 6);
            else if (max == g) hue = 60 * ((b - r) / delta + 2);
            else hue = 60 * ((r - g) / delta + 4);
        }
        if (hue < 0) hue += 360;
        return (hue, max == 0 ? 0 : delta / max, max);
    }
}
