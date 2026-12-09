using System.Windows.Media;

namespace InternetRadio.Controls;

/// <summary>The parts of the VU meters that can take a color of their own.</summary>
public enum VuPart
{
    /// <summary>The lamps behind the faces.</summary>
    Lamps,
    /// <summary>The meter faces.</summary>
    Faces,
    /// <summary>The glowing domes at the bottom of the faces, over the needles' pivots.</summary>
    Domes,
}

/// <summary>
/// Colors someone can choose for the VU meters, for one look: the lamps that light the meters from behind, the meter
/// faces, and the domes over the needles. Settings keep each choice as a short text: a preset's key,
/// <see cref="AlbumKey"/> for the album cover's color, or "#RRGGBB" for one picked on the color wheel. A look with
/// none keeps its own (for the domes, the lamps' color).
/// </summary>
public static class VuColors
{
    /// <summary>The parts, in the order of the color strip's tabs.</summary>
    public static IReadOnlyList<VuPart> Parts { get; } = new[] { VuPart.Lamps, VuPart.Faces, VuPart.Domes };

    public const string OwnKey = SpectrumPalette.OwnKey;
    public const string AlbumKey = SpectrumPalette.AlbumKey;

    // Lit colors: bright, as lit bulbs are
    private static readonly (string Key, string Name, Color Color)[] LitColors =
    {
        ("Green", "Green", Hex(0x22E06B)),
        ("Lime", "Lime", Hex(0xA6F03A)),
        ("Amber", "Amber", Hex(0xFFB43C)),
        ("Red", "Red", Hex(0xFF2D45)),
        ("Pink", "Pink", Hex(0xFF45D2)),
        ("Violet", "Violet", Hex(0xA64BFF)),
        ("Blue", "Blue", Hex(0x2D8CFF)),
        ("Ice", "Ice blue", Hex(0x6FE6FF)),
        ("WarmWhite", "Warm white", Hex(0xFFE7BF)),
    };

    /// <summary>The lamps. The album's is its cover's color at full brightness.</summary>
    public static VuColorChoices Lamps { get; } = new(LitColors, VuMeterDeck.Vivid, "The look's own");

    /// <summary>
    /// The faces: dark ones, which take light markings, and light ones, which take dark markings. The album's is a deep
    /// shade of its cover's color.
    /// </summary>
    public static VuColorChoices Faces { get; } = new(new[]
    {
        ("Black", "Black", Hex(0x050506)),
        ("Graphite", "Graphite", Hex(0x2A2B2F)),
        ("Navy", "Navy", Hex(0x0E2152)),
        ("Teal", "Teal", Hex(0x0A3C3D)),
        ("Forest", "Forest", Hex(0x0F3B1E)),
        ("Plum", "Plum", Hex(0x3B1452)),
        ("Wine", "Wine", Hex(0x521022)),
        ("Cream", "Cream", Hex(0xF3E4BD)),
        ("White", "White", Hex(0xF7F7F4)),
    }, album => VuMeterDeck.Mix(VuMeterDeck.Vivid(album), Colors.Black, 0.8), "The look's own");

    /// <summary>The domes: lit colors like the lamps', which they take unless one is chosen for them.</summary>
    public static VuColorChoices Domes { get; } = new(LitColors, VuMeterDeck.Vivid, "Like the lamps");

    public static VuColorChoices For(VuPart part) => part switch
    {
        VuPart.Lamps => Lamps,
        VuPart.Faces => Faces,
        _ => Domes,
    };

    /// <summary>The saved text for a color picked on the wheel.</summary>
    public static string Custom(Color color) => SpectrumPalette.ToHex(color);

    public static bool IsCustom(string? spec) => spec != null && spec.StartsWith('#') && SpectrumPalette.TryParse(spec, out _);

    private static Color Hex(int rgb) => VuMeterDeck.Hex(rgb);
}

/// <summary>The choices for one part of the VU meters: its presets, and what the album cover's color makes of it.</summary>
public sealed class VuColorChoices
{
    private readonly Func<Color, Color> _fromAlbum;

    internal VuColorChoices(IReadOnlyList<(string Key, string Name, Color Color)> presets, Func<Color, Color> fromAlbum, string ownName)
    {
        Presets = presets;
        _fromAlbum = fromAlbum;
        OwnName = ownName;
    }

    public IReadOnlyList<(string Key, string Name, Color Color)> Presets { get; }

    /// <summary>What people call having none chosen: the look's own, or (for the domes) the lamps' color.</summary>
    public string OwnName { get; }

    /// <summary>The color a saved text stands for, or null for the look's own.</summary>
    public Color? Resolve(string? spec, Color album)
    {
        if (string.IsNullOrWhiteSpace(spec) || spec == VuColors.OwnKey) return null;
        if (spec == VuColors.AlbumKey) return _fromAlbum(album);
        foreach (var (key, _, color) in Presets)
            if (key == spec) return color;
        return SpectrumPalette.TryParse(spec, out var custom) ? custom : null;
    }

    /// <summary>What people call the color a saved text stands for.</summary>
    public string NameOf(string? spec)
    {
        if (spec == VuColors.AlbumKey) return "Album";
        foreach (var (key, name, _) in Presets)
            if (key == spec) return name;
        return SpectrumPalette.TryParse(spec, out _) ? "Custom" : OwnName;
    }
}
