using System.Windows.Media;

namespace InternetRadio.Controls;

public enum FinishKind { Metal, Wood }

/// <summary>
/// What the panel the radio's units sit in is made of: a brushed metal or a wood. With no finish chosen ("Match", the
/// default) the panel takes the metal of the VU meters' look. A finish applies to the whole panel, and to the labels
/// and keys the units draw on it, so they stay readable on light and dark finishes alike.
/// </summary>
/// <param name="Top">The metal's color at the top, or the wood's lightest tone.</param>
/// <param name="Middle">The metal's color in the middle, or the wood's main tone.</param>
/// <param name="Bottom">The metal's color at the bottom, or the wood's darkest tone.</param>
/// <param name="Label">Text and markings printed on the panel.</param>
/// <param name="Light">The finish is light, so whatever sits on it needs dark text.</param>
public sealed record PanelFinish(string Key, string Name, FinishKind Kind, Color Top, Color Middle, Color Bottom,
    Color Label, Color ButtonTop, Color ButtonBottom, bool Light)
{
    /// <summary>The setting's value for "match the VU meters' metal".</summary>
    public const string MatchKey = "Match";

    public static IReadOnlyList<PanelFinish> All { get; } = new PanelFinish[]
    {
        // Brushed metals
        Metal("Silver", "Brushed silver", 0xF2F2F2, 0xD9D9D9, 0xC0C0C0, 0x4A4A50, 0xFFFFFF, 0xCBCBCB, true),
        Metal("Graphite", "Graphite", 0x4C4D52, 0x37383C, 0x26272A, 0xB8B8BF, 0x58595F, 0x2E2F33, false),
        Metal("Black", "Black", 0x2E2E31, 0x1D1D20, 0x131315, 0x8E8E95, 0x3B3B40, 0x1E1E22, false),
        Metal("Gold", "Champagne gold", 0xF4E4BC, 0xDCC38E, 0xC2A568, 0x4A3A1C, 0xFFF7E0, 0xD0B57E, true),
        Metal("Copper", "Copper", 0xE6AA82, 0xC8825A, 0xA05D3A, 0x3A1C0C, 0xF4C8A8, 0xB8784F, true),
        Metal("Bronze", "Bronze", 0x9E7C50, 0x80613A, 0x604628, 0xF0DEC0, 0xAE8C5E, 0x6A4E2C, false),
        Metal("Blue", "Blue anodized", 0x40619A, 0x2C4A7A, 0x1D3358, 0xCCDCF4, 0x5072A8, 0x26426E, false),
        Metal("Red", "Red anodized", 0xA03238, 0x7E2228, 0x5A161B, 0xF6D0D3, 0xB4474E, 0x701D23, false),
        Metal("Green", "Racing green", 0x31604A, 0x224836, 0x163325, 0xCBE8D6, 0x427560, 0x1D3E2E, false),
        // Light woods
        Wood("Maple", "Maple", 0xF3E0BE, 0xE3C597, 0xC69C66, 0x3A2A18, true),
        Wood("Birch", "Birch", 0xF6EAD2, 0xE9D5B0, 0xCDB088, 0x3A2E1E, true),
        Wood("Oak", "Light oak", 0xE8C792, 0xD2A767, 0xAA8350, 0x34230F, true),
        Wood("Pine", "Pine", 0xF2D6A0, 0xE2B872, 0xB88A4E, 0x3A2410, true),
        // Dark woods; walnut is the vintage radio's cabinet
        Wood("Walnut", "Walnut", 0x8C5531, 0x6C3B1E, 0x4A2510, 0xECD8BC, false),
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

    internal VuMeterDeck.PlateColors Plate => new(Top, Middle, Bottom, Label, ButtonTop, ButtonBottom, Light);

    private static PanelFinish Metal(string key, string name, uint top, uint middle, uint bottom, uint label,
        uint buttonTop, uint buttonBottom, bool light) =>
        new(key, name, FinishKind.Metal, Hex(top), Hex(middle), Hex(bottom), Hex(label), Hex(buttonTop), Hex(buttonBottom), light);

    /// <summary>A wood: its keys are the wood a shade darker (light woods) or lighter (dark woods), like turned pieces.</summary>
    private static PanelFinish Wood(string key, string name, uint lightest, uint main, uint darkest, uint label, bool light)
    {
        var mid = Hex(main);
        var buttonTop = light ? Mix(mid, Hex(darkest), 0.25) : Mix(mid, Hex(lightest), 0.45);
        var buttonBottom = light ? Mix(mid, Hex(darkest), 0.6) : Mix(mid, Colors.Black, 0.35);
        return new(key, name, FinishKind.Wood, Hex(lightest), mid, Hex(darkest), Hex(label), buttonTop, buttonBottom, light);
    }

    private static Color Hex(uint rgb) => Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    internal static Color Mix(Color a, Color b, double t) => Color.FromRgb(
        (byte)Math.Round(a.R + (b.R - a.R) * t), (byte)Math.Round(a.G + (b.G - a.G) * t), (byte)Math.Round(a.B + (b.B - a.B) * t));
}
