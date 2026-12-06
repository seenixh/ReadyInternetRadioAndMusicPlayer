using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace InternetRadio.Controls;

public enum FinishKind { Metal, Wood }

/// <summary>
/// What the panel the radio's units sit in is made of: a brushed metal or a wood. With no finish chosen ("Match", the
/// default) the panel takes the metal of the VU meters' look. A finish applies to the whole panel, and to the labels
/// and keys the units draw on it, so they stay readable on light and dark finishes alike.
/// </summary>
/// <param name="Top">The metal's color at the top, or the wood's lightest tone.</param>
/// <param name="Middle">The metal's color in the middle, or the wood's main tone.</param>
/// <param name="Bottom">The metal's color at the bottom, or the wood's darkest tone (its grain).</param>
/// <param name="Label">Text and markings printed on the panel.</param>
/// <param name="Light">The finish is light, so whatever sits on it needs dark text.</param>
/// <param name="Rings">For wood: how close together the grain lines are (lines per pixel).</param>
public sealed record PanelFinish(string Key, string Name, FinishKind Kind, Color Top, Color Middle, Color Bottom,
    Color Label, Color ButtonTop, Color ButtonBottom, bool Light, double Rings = 0)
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
        Wood("Maple", "Maple", 0xF3E0BE, 0xE3C597, 0xC69C66, 0x3A2A18, 0x05, true),
        Wood("Birch", "Birch", 0xF6EAD2, 0xE9D5B0, 0xCDB088, 0x3A2E1E, 0x04, true),
        Wood("Oak", "Light oak", 0xE8C792, 0xD2A767, 0x9C6E35, 0x34230F, 0x09, true),
        Wood("Pine", "Pine", 0xF2D6A0, 0xE2B872, 0xB27834, 0x3A2410, 0x07, true),
        // Dark woods
        Wood("Walnut", "Walnut", 0x80583A, 0x5E3D24, 0x2C1A0D, 0xECD8BC, 0x08, false),
        Wood("Mahogany", "Mahogany", 0x924A33, 0x6E3021, 0x3A150D, 0xF2D6C8, 0x0B, false),
        Wood("Rosewood", "Rosewood", 0x6E3626, 0x4A2016, 0x1C0A06, 0xEED2C4, 0x0A, false),
        Wood("Ebony", "Ebony", 0x403833, 0x28221F, 0x0D0B0A, 0xD8D0C8, 0x07, false),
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
    private static PanelFinish Wood(string key, string name, uint lightest, uint main, uint grain, uint label, int rings, bool light)
    {
        var mid = Hex(main);
        var buttonTop = light ? Mix(mid, Hex(grain), 0.25) : Mix(mid, Hex(lightest), 0.45);
        var buttonBottom = light ? Mix(mid, Hex(grain), 0.6) : Mix(mid, Colors.Black, 0.35);
        return new(key, name, FinishKind.Wood, Hex(lightest), mid, Hex(grain), Hex(label), buttonTop, buttonBottom, light, rings / 100.0);
    }

    private static Color Hex(uint rgb) => Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    private static Color Mix(Color a, Color b, double t) => Color.FromRgb(
        (byte)Math.Round(a.R + (b.R - a.R) * t), (byte)Math.Round(a.G + (b.G - a.G) * t), (byte)Math.Round(a.B + (b.B - a.B) * t));
}

/// <summary>
/// Paints wood grain for a <see cref="PanelFinish"/>: long grain lines running across the panel that bend gently
/// around knots, fine fibers along them, and slow changes in tone, as on a cut board. Each wood and size is painted
/// once and kept.
/// </summary>
internal static class WoodGrain
{
    private static readonly Dictionary<(string Key, int Width, int Height), BitmapSource> Cache = new();

    public static BitmapSource Get(PanelFinish wood, int width, int height)
    {
        width = Math.Clamp(width, 1, 3000);
        height = Math.Clamp(height, 1, 3000);
        var key = (wood.Key, width, height);
        if (Cache.TryGetValue(key, out var cached)) return cached;
        if (Cache.Count > 12) Cache.Clear();
        return Cache[key] = Paint(wood, width, height);
    }

    private static BitmapSource Paint(PanelFinish wood, int w, int h)
    {
        var pixels = new byte[w * h * 4];
        // A seed that stays the same from run to run, so each wood always looks the same
        int seed = wood.Key.Aggregate(17, (acc, c) => acc * 31 + c);
        Color light = wood.Top, main = wood.Middle, dark = wood.Bottom;
        double rings = wood.Rings;

        Parallel.For(0, h, y =>
        {
            int row = y * w * 4;
            for (int x = 0; x < w; x++)
            {
                // The grain runs left to right; slow waves bend it, and a few broad swirls push it further
                double warp = Fbm(x * 0.0045, y * 0.02, seed, 3) * 10 + Fbm(x * 0.0012, y * 0.005, seed + 7, 2) * 26;
                double g = (y + warp) * rings;
                double ring = g - Math.Floor(g);
                // Each growth ring: pale early wood darkening into a narrow band of late wood
                double late = Smooth(0.55, 0.92, ring) * (1 - Smooth(0.94, 1.0, ring));
                // Fine fibers, long along the grain and thin across it
                double fiber = Noise(x * 0.03, y * 1.1, seed + 3);
                // Broad, gentle changes in tone across the board
                double tone = Fbm(x * 0.003, y * 0.006, seed + 11, 2);
                double t = Math.Clamp(0.18 + late * 0.55 + (fiber - 0.5) * 0.24 + (tone - 0.5) * 0.4, 0, 1);
                var c = t < 0.5 ? Mix(light, main, t * 2) : Mix(main, dark, (t - 0.5) * 2);
                int i = row + x * 4;
                pixels[i] = c.B;
                pixels[i + 1] = c.G;
                pixels[i + 2] = c.R;
                pixels[i + 3] = 255;
            }
        });

        var bitmap = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, pixels, w * 4);
        bitmap.Freeze();
        return bitmap;
    }

    private static double Smooth(double from, double to, double x)
    {
        double t = Math.Clamp((x - from) / (to - from), 0, 1);
        return t * t * (3 - 2 * t);
    }

    private static Color Mix(Color a, Color b, double t) => Color.FromRgb(
        (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));

    /// <summary>Smooth value noise between 0 and 1.</summary>
    private static double Noise(double x, double y, int seed)
    {
        int x0 = (int)Math.Floor(x), y0 = (int)Math.Floor(y);
        double fx = x - x0, fy = y - y0;
        double sx = fx * fx * (3 - 2 * fx), sy = fy * fy * (3 - 2 * fy);
        double a = Hash(x0, y0, seed), b = Hash(x0 + 1, y0, seed);
        double c = Hash(x0, y0 + 1, seed), d = Hash(x0 + 1, y0 + 1, seed);
        return a + (b - a) * sx + (c - a) * sy + (a - b - c + d) * sx * sy;
    }

    /// <summary>Several octaves of noise, between 0 and 1.</summary>
    private static double Fbm(double x, double y, int seed, int octaves)
    {
        double sum = 0, amp = 0.5, norm = 0;
        for (int o = 0; o < octaves; o++)
        {
            sum += Noise(x, y, seed + o * 101) * amp;
            norm += amp;
            x *= 2.03;
            y *= 2.03;
            amp *= 0.5;
        }
        return sum / norm;
    }

    private static double Hash(int x, int y, int seed)
    {
        unchecked
        {
            uint h = (uint)(x * 374761393 + y * 668265263 + seed * 362437);
            h = (h ^ (h >> 13)) * 1274126177;
            h ^= h >> 16;
            return (h & 0xFFFFFF) / (double)0x1000000;
        }
    }
}
