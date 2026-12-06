using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;

namespace InternetRadio.Controls;

/// <summary>One country's outline, in map units (see <see cref="WorldMapData"/>).</summary>
public sealed class MapCountry
{
    public MapCountry(string code, string name, Point label, Rect bounds, Geometry shape)
    {
        Code = code;
        Name = name;
        Label = label;
        Bounds = bounds;
        Shape = shape;
    }

    /// <summary>ISO 3166-1 two-letter code, e.g. "DE" (empty for a few disputed areas).</summary>
    public string Code { get; }
    public string Name { get; }
    /// <summary>A good place for the country's name, inside the country.</summary>
    public Point Label { get; }
    public Rect Bounds { get; }
    public Geometry Shape { get; }
}

/// <summary>
/// Country outlines from Natural Earth (public domain), at two levels of detail, and the Web Mercator projection the
/// map uses. Map units: the whole world is a square <see cref="WorldSize"/> wide, x from 180°W to 180°E, y from
/// 85°N down to 85°S, as on web maps.
/// </summary>
public static class WorldMapData
{
    public const double WorldSize = 256;
    public const double MaxLatitude = 85.0511;

    private static readonly Lazy<IReadOnlyList<MapCountry>> CoarseCountries = new(() => Load("world-110m.json.gz"));
    private static readonly Lazy<IReadOnlyList<MapCountry>> DetailedCountries = new(() => Load("world-50m.json.gz"));
    private static readonly Lazy<Dictionary<string, MapCountry>> ByCode = new(() =>
    {
        var map = new Dictionary<string, MapCountry>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in Detailed.Concat(Coarse))
            if (c.Code.Length == 2) map.TryAdd(c.Code, c);
        return map;
    });

    /// <summary>1:110 million outlines: light enough to draw the whole world.</summary>
    public static IReadOnlyList<MapCountry> Coarse => CoarseCountries.Value;

    /// <summary>1:50 million outlines, for zooming in.</summary>
    public static IReadOnlyList<MapCountry> Detailed => DetailedCountries.Value;

    public static MapCountry? Find(string? code) => string.IsNullOrEmpty(code) ? null : ByCode.Value.GetValueOrDefault(code);

    public static Point Project(double latitude, double longitude)
    {
        double lat = Math.Clamp(latitude, -MaxLatitude, MaxLatitude) * Math.PI / 180;
        double x = (longitude + 180) / 360 * WorldSize;
        double y = (0.5 - Math.Log(Math.Tan(Math.PI / 4 + lat / 2)) / (2 * Math.PI)) * WorldSize;
        return new Point(x, y);
    }

    public static (double Latitude, double Longitude) Unproject(Point p)
    {
        double lon = p.X / WorldSize * 360 - 180;
        double n = Math.PI * (1 - 2 * p.Y / WorldSize);
        double lat = Math.Atan(Math.Sinh(n)) * 180 / Math.PI;
        return (lat, lon);
    }

    private static IReadOnlyList<MapCountry> Load(string resource)
    {
        var list = new List<MapCountry>();
        try
        {
            using var raw = typeof(WorldMapData).Assembly.GetManifestResourceStream($"InternetRadio.Assets.Map.{resource}")
                            ?? throw new FileNotFoundException(resource);
            using var unzip = new GZipStream(raw, CompressionMode.Decompress);
            using var doc = JsonDocument.Parse(unzip);
            foreach (var c in doc.RootElement.GetProperty("c").EnumerateArray())
            {
                string code = c.TryGetProperty("i", out var i) ? i.GetString() ?? "" : "";
                if (code == "-99") code = "";
                string name = c.TryGetProperty("n", out var n) ? n.GetString() ?? "" : "";
                var geometry = new StreamGeometry { FillRule = FillRule.EvenOdd };
                var bounds = Rect.Empty;
                using (var ctx = geometry.Open())
                {
                    foreach (var polygon in c.GetProperty("p").EnumerateArray())
                    {
                        foreach (var ring in polygon.EnumerateArray())
                        {
                            int count = ring.GetArrayLength() / 2;
                            if (count < 3) continue;
                            var points = new Point[count];
                            int k = 0;
                            double lon = 0;
                            foreach (var v in ring.EnumerateArray())
                            {
                                if (k % 2 == 0) lon = v.GetDouble();
                                else points[k / 2] = Project(v.GetDouble(), lon);
                                k++;
                            }
                            ctx.BeginFigure(points[0], true, true);
                            ctx.PolyLineTo(points[1..], true, true);
                            foreach (var p in points) bounds.Union(p);
                        }
                    }
                }
                geometry.Freeze();
                var label = c.TryGetProperty("lx", out var lx) && c.TryGetProperty("ly", out var ly)
                    ? Project(ly.GetDouble(), lx.GetDouble())
                    : new Point(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
                if (!bounds.IsEmpty) list.Add(new MapCountry(code, name, label, bounds, geometry));
            }
        }
        catch (Exception ex)
        {
            Services.Log.Error($"Could not load the world map ({resource})", ex);
        }
        return list;
    }
}
