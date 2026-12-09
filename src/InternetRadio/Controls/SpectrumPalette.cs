using System.Globalization;
using System.Windows.Media;
using static InternetRadio.Controls.VuMeterDeck;

namespace InternetRadio.Controls;

/// <summary>
/// Colors someone has chosen for the analyzer's bars, for one look: a run of colors from the foot of a bar to its
/// top (from the bass to the treble for a look that colors its bars by band), and a color for the peaks. A look with
/// no palette keeps its own colors.
/// </summary>
/// <remarks>
/// Settings keep a palette as a short text: a preset's key, <see cref="AlbumKey"/> for the album cover's color, or
/// three colors "#RRGGBB,#RRGGBB,#RRGGBB" (foot, top, peak) for one picked on the color wheel.
/// </remarks>
public sealed class SpectrumPalette
{
    public const string OwnKey = "Own";
    public const string AlbumKey = "Album";

    private SpectrumPalette(string key, string name, Color[] run, Color peak)
    {
        Key = key;
        Name = name;
        Run = run;
        Peak = peak;
    }

    public string Key { get; }
    public string Name { get; }
    /// <summary>From the foot of a bar to its top: two or more colors, evenly spaced.</summary>
    public Color[] Run { get; }
    public Color Peak { get; }
    public Color Foot => Run[0];
    public Color Top => Run[^1];

    public static IReadOnlyList<SpectrumPalette> Presets { get; } = new SpectrumPalette[]
    {
        new("Fire", "Fire", new[] { Hex(0xC0160C), Hex(0xFF4A1C), Hex(0xFFA62E), Hex(0xFFF0A0) }, Hex(0xFFFFFF)),
        new("Ice", "Ice", new[] { Hex(0x1C3CFF), Hex(0x2E9BFF), Hex(0x6FE6FF), Hex(0xEAFFFF) }, Hex(0xFFFFFF)),
        new("Sunset", "Sunset", new[] { Hex(0x6A22E0), Hex(0xD6318F), Hex(0xFF7A3C), Hex(0xFFD45C) }, Hex(0xFFF1C8)),
        new("Ocean", "Ocean", new[] { Hex(0x0C5A8C), Hex(0x10A8B6), Hex(0x4FE3C1), Hex(0xC8FFE9) }, Hex(0x7CF0FF)),
        new("Spectrum", "Rainbow", new[] { Hex(0xFF2A2A), Hex(0xFFA22E), Hex(0xF2EE3A), Hex(0x2BE05A), Hex(0x2BD6E6), Hex(0x3B6BFF), Hex(0xA04DFF) }, Hex(0xFFFFFF)),
        new("Neon", "Neon", new[] { Hex(0x00E5FF), Hex(0xB14BFF), Hex(0xFF2EE0) }, Hex(0xFFFFFF)),
        new("Green", "Green", new[] { Hex(0x0E8A32), Hex(0x2BE05A), Hex(0xA8FFA0) }, Hex(0xE6FFE6)),
        new("Gold", "Gold", new[] { Hex(0x8A5A12), Hex(0xE0A43A), Hex(0xFFE7A0) }, Hex(0xFFFFFF)),
        new("White", "White", new[] { Hex(0x8E949C), Hex(0xE4E8EC), Hex(0xFFFFFF) }, Hex(0xFF3B30)),
    };

    /// <summary>
    /// The palette a saved text stands for, or null for the look's own colors (nothing saved, "Own", or something
    /// unreadable). The album palette is made from <paramref name="album"/>.
    /// </summary>
    public static SpectrumPalette? Resolve(string? spec, Color album)
    {
        if (string.IsNullOrWhiteSpace(spec) || spec == OwnKey) return null;
        if (spec == AlbumKey)
        {
            var c = Vivid(album);
            return new SpectrumPalette(AlbumKey, "Album", new[] { Mix(c, Colors.Black, 0.45), c, Mix(c, Colors.White, 0.55) }, Mix(c, Colors.White, 0.8));
        }
        var preset = Presets.FirstOrDefault(p => p.Key == spec);
        if (preset != null) return preset;
        return TryParseCustom(spec, out var foot, out var top, out var peak)
            ? new SpectrumPalette(spec, "Custom", new[] { foot, top }, peak)
            : null;
    }

    /// <summary>What people call the colors a saved text stands for.</summary>
    public static string NameOf(string? spec) =>
        spec == AlbumKey ? "Album" : Resolve(spec, Colors.Gray)?.Name ?? "The look's own";

    /// <summary>The saved text for colors picked on the wheel.</summary>
    public static string Custom(Color foot, Color top, Color peak) => $"{ToHex(foot)},{ToHex(top)},{ToHex(peak)}";

    public static bool IsCustom(string? spec) => TryParseCustom(spec, out _, out _, out _);

    public static bool TryParseCustom(string? spec, out Color foot, out Color top, out Color peak)
    {
        foot = top = peak = default;
        var parts = spec?.Split(',');
        return parts is { Length: 3 } && TryParse(parts[0], out foot) && TryParse(parts[1], out top) && TryParse(parts[2], out peak);
    }

    /// <summary>The color part of the way up a bar (0 at its foot, 1 at its top).</summary>
    public Color At(double f)
    {
        f = Math.Clamp(f, 0, 1) * (Run.Length - 1);
        int k = Math.Min((int)f, Run.Length - 2);
        return Mix(Run[k], Run[k + 1], f - k);
    }

    /// <summary>The run as gradient stops, for a look that keeps its own stops in another form.</summary>
    public (double At, Color Color)[] Stops() => Run.Select((c, k) => (k / (double)(Run.Length - 1), c)).ToArray();

    internal static string ToHex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    internal static bool TryParse(string? text, out Color color)
    {
        color = default;
        if (text == null) return false;
        text = text.Trim();
        if (text.Length != 7 || text[0] != '#' || !int.TryParse(text.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int rgb))
            return false;
        color = Hex(rgb);
        return true;
    }
}

/// <summary>
/// A background color someone has chosen for the analyzer's display, for one look. Settings keep it as a short text:
/// a preset's key, <see cref="AlbumKey"/> for a deep shade of the album cover's color, or "#RRGGBB" for one picked on
/// the color wheel. A look with none keeps its own background.
/// </summary>
public static class SpectrumBackground
{
    public const string OwnKey = SpectrumPalette.OwnKey;
    public const string AlbumKey = SpectrumPalette.AlbumKey;

    public static IReadOnlyList<(string Key, string Name, Color Color)> Presets { get; } = new[]
    {
        ("Black", "Black", Hex(0x000000)),
        ("Graphite", "Graphite", Hex(0x1C1E22)),
        ("Slate", "Slate", Hex(0x26303C)),
        ("Navy", "Navy", Hex(0x0A1A40)),
        ("Teal", "Teal", Hex(0x062E2E)),
        ("Forest", "Forest", Hex(0x0B2A14)),
        ("Plum", "Plum", Hex(0x2A0C38)),
        ("Wine", "Wine", Hex(0x3A0A18)),
        ("Espresso", "Espresso", Hex(0x2A1A10)),
    };

    /// <summary>The color a saved text stands for, or null for the look's own background.</summary>
    public static Color? Resolve(string? spec, Color album)
    {
        if (string.IsNullOrWhiteSpace(spec) || spec == OwnKey) return null;
        if (spec == AlbumKey) return Mix(Vivid(album), Colors.Black, 0.8);
        foreach (var (key, _, color) in Presets)
            if (key == spec) return color;
        return SpectrumPalette.TryParse(spec, out var custom) ? custom : null;
    }

    /// <summary>What people call the background a saved text stands for.</summary>
    public static string NameOf(string? spec)
    {
        if (spec == AlbumKey) return "Album";
        foreach (var (key, name, _) in Presets)
            if (key == spec) return name;
        return SpectrumPalette.TryParse(spec, out _) ? "Custom" : "The look's own";
    }

    /// <summary>The saved text for a color picked on the wheel.</summary>
    public static string Custom(Color color) => SpectrumPalette.ToHex(color);

    public static bool IsCustom(string? spec) => spec != null && spec.StartsWith('#') && SpectrumPalette.TryParse(spec, out _);
}
