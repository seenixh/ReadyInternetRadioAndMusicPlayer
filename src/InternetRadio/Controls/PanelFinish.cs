using System.Windows.Media;

namespace InternetRadio.Controls;

public enum FinishKind { Metal, Wood, Carbon }

/// <summary>
/// What the panel the radio's units sit in is made of: a brushed metal, a wood or carbon fiber. With no finish chosen ("Match", the
/// default) the panel takes the metal of the VU meters' look. A finish applies to the whole panel and to the labels
/// printed on it, so they stay readable on light and dark finishes alike. The keys stay dark on every finish.
/// </summary>
/// <param name="Top">The metal's color at the top, the wood's lightest tone, or the shine on carbon fiber's tows that run across, where the light is on them.</param>
/// <param name="Middle">The metal's color in the middle, the wood's main tone, or the shine on carbon fiber's tows that run down, where the light is on them.</param>
/// <param name="Bottom">The metal's color at the bottom, the wood's darkest tone, or carbon fiber's shadow between its tows.</param>
/// <param name="Label">Text and markings printed on the panel.</param>
/// <param name="Light">The finish is light, so whatever sits on it needs dark text.</param>
public sealed record PanelFinish(string Key, string Name, FinishKind Kind, Color Top, Color Middle, Color Bottom,
    Color Label, bool Light)
{
    /// <summary>The setting's value for "match the VU meters' metal".</summary>
    public const string MatchKey = "Match";

    /// <summary>The vintage radio cabinet's own wood.</summary>
    public const string CabinetKey = "Cabinet";

    public static IReadOnlyList<PanelFinish> All { get; } = new PanelFinish[]
    {
        // Brushed metals
        Metal("Silver", "Brushed silver", 0xF2F2F2, 0xD9D9D9, 0xC0C0C0, 0x4A4A50, true),
        Metal("Graphite", "Graphite", 0x4C4D52, 0x37383C, 0x26272A, 0xB8B8BF, false),
        Metal("Black", "Black", 0x2E2E31, 0x1D1D20, 0x131315, 0x8E8E95, false),
        Metal("Gold", "Champagne gold", 0xF4E4BC, 0xDCC38E, 0xC2A568, 0x4A3A1C, true),
        Metal("Copper", "Copper", 0xE6AA82, 0xC8825A, 0xA05D3A, 0x3A1C0C, true),
        Metal("Bronze", "Bronze", 0x9E7C50, 0x80613A, 0x604628, 0xF0DEC0, false),
        Metal("Blue", "Blue anodized", 0x40619A, 0x2C4A7A, 0x1D3358, 0xCCDCF4, false),
        Metal("Red", "Red anodized", 0xA03238, 0x7E2228, 0x5A161B, 0xF6D0D3, false),
        Metal("Green", "Racing green", 0x31604A, 0x224836, 0x163325, 0xCBE8D6, false),
        // Carbon fiber under a high-gloss coat: the colors are the sheen on the tows running across and down, and the black between
        new("Carbon", "Carbon fiber", FinishKind.Carbon, Hex(0xA4B3C9), Hex(0x637189), Hex(0x0A0B0E), Hex(0xC4CAD4), false),
        // Light woods
        Wood("Maple", "Maple", 0xF3E0BE, 0xE3C597, 0xC69C66, 0x3A2A18, true),
        Wood("Birch", "Birch", 0xF6EAD2, 0xE9D5B0, 0xCDB088, 0x3A2E1E, true),
        Wood("Oak", "Light oak", 0xE8C792, 0xD2A767, 0xAA8350, 0x34230F, true),
        Wood("Pine", "Pine", 0xF2D6A0, 0xE2B872, 0xB88A4E, 0x3A2410, true),
        // Dark woods. The vintage radio's own cabinet comes first: its wood, its grain and its polish, to the color
        Wood(CabinetKey, "Vintage radio cabinet", 0x8C5531, 0x6C3B1E, 0x4A2510, 0xECD8BC, false) with
            { Highlight = Hex(0x7D4826), RimTop = Hex(0xA8724A), RimBottom = Hex(0x3A1E0D) },
        Wood("Walnut", "Walnut", 0x7E5B3E, 0x5C3F28, 0x3B2717, 0xE8D8C4, false),
        Wood("Mahogany", "Mahogany", 0x924A33, 0x6E3021, 0x4A1F12, 0xF2D6C8, false),
        Wood("Rosewood", "Rosewood", 0x6E3626, 0x4A2016, 0x30150E, 0xEED2C4, false),
        Wood("Ebony", "Ebony", 0x403833, 0x28221F, 0x1A1614, 0xD8D0C8, false),
    };

    /// <summary>The finish with this key, or null for "match the VU meters" (and for anything unknown).</summary>
    public static PanelFinish? Find(string? key) => All.FirstOrDefault(f => f.Key == key);

    /// <summary>The finish in use, from Settings; null when the panel matches the VU meters.</summary>
    public static PanelFinish? Current { get; private set; }

    /// <summary>The finish changed: everything drawn on the panel draws itself again.</summary>
    public static event EventHandler? Changed;

    public static void Use(string? key)
    {
        var finish = Find(key);
        if (finish == Current) return;
        Current = finish;
        Changed?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>A wood's tone between its main and its darkest, where the light catches it again; mixed when not set.</summary>
    public Color? Highlight { get; init; }

    /// <summary>The colors of a wood's rim, lit at the top and in shadow at the bottom; from the wood when not set.</summary>
    public Color? RimTop { get; init; }

    public Color? RimBottom { get; init; }

    internal VuMeterDeck.PlateColors Plate => new(Top, Middle, Bottom, Label, Light);

    private static PanelFinish Metal(string key, string name, uint top, uint middle, uint bottom, uint label, bool light) =>
        new(key, name, FinishKind.Metal, Hex(top), Hex(middle), Hex(bottom), Hex(label), light);

    private static PanelFinish Wood(string key, string name, uint lightest, uint main, uint darkest, uint label, bool light) =>
        new(key, name, FinishKind.Wood, Hex(lightest), Hex(main), Hex(darkest), Hex(label), light);

    private static Color Hex(uint rgb) => Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    internal static Color Mix(Color a, Color b, double t) => Color.FromRgb(
        (byte)Math.Round(a.R + (b.R - a.R) * t), (byte)Math.Round(a.G + (b.G - a.G) * t), (byte)Math.Round(a.B + (b.B - a.B) * t));
}
