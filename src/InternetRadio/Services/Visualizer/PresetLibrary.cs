using System.IO;
using System.IO.Compression;
using System.Text;

namespace InternetRadio.Services.Visualizer;

public sealed record PresetInfo(string Key, string Name, string Category);

/// <summary>
/// Milkdrop presets: the bundled "Cream of the Crop" pack (read straight from its zip) plus any .milk files the user
/// drops into their own presets folder. Picks presets in a shuffled order and remembers the way back.
/// Only the visualizer's render thread uses this.
/// </summary>
internal sealed class PresetLibrary : IDisposable
{
    public const string UserCategory = "Your presets";

    private readonly ZipArchive? _zip;
    private readonly List<(PresetInfo Info, ZipArchiveEntry? Entry, string? File)> _all = new();
    private readonly Random _rng = new();
    private readonly List<int> _history = new();
    private readonly HashSet<string> _broken = new(StringComparer.OrdinalIgnoreCase);
    private List<int> _bag = new();
    private int _historyPos = -1;
    private string _category = "";

    public PresetLibrary(string zipPath, string userFolder)
    {
        if (File.Exists(zipPath))
        {
            _zip = ZipFile.OpenRead(zipPath);
            foreach (var e in _zip.Entries)
            {
                if (!e.FullName.EndsWith(".milk", StringComparison.OrdinalIgnoreCase)) continue;
                int slash = e.FullName.IndexOf('/');
                var category = slash > 0 ? e.FullName[..slash] : "Other";
                _all.Add((new PresetInfo(e.FullName, Path.GetFileNameWithoutExtension(e.Name), category), e, null));
            }
        }
        try
        {
            Directory.CreateDirectory(userFolder);
            foreach (var f in Directory.EnumerateFiles(userFolder, "*.milk", SearchOption.AllDirectories))
                _all.Add((new PresetInfo("user:" + f, Path.GetFileNameWithoutExtension(f), UserCategory), null, f));
        }
        catch (Exception ex)
        {
            Log.Error("Reading your presets folder failed", ex);
        }
        Categories = _all.Select(p => p.Info.Category).Distinct().OrderBy(c => c == UserCategory ? 1 : 0).ThenBy(c => c).ToList();
    }

    public int Count => _all.Count;
    public IReadOnlyList<string> Categories { get; }

    /// <summary>"" for every preset, or one category such as "Fractal".</summary>
    public string Category
    {
        get => _category;
        set
        {
            value ??= "";
            if (value.Length > 0 && !Categories.Contains(value)) value = "";
            if (value == _category) return;
            _category = value;
            _bag.Clear();
        }
    }

    public PresetInfo? Current => _historyPos >= 0 && _historyPos < _history.Count ? _all[_history[_historyPos]].Info : null;

    /// <summary>Moves to the next preset (forward in history first, then a new random one) and returns its text.</summary>
    public (PresetInfo Info, string Text)? Next()
    {
        while (_historyPos + 1 < _history.Count)
        {
            _historyPos++;
            if (Read(_history[_historyPos]) is { } again) return again;
        }
        for (int attempt = 0; attempt < 20; attempt++)
        {
            int index = DrawFromBag();
            if (index < 0) return null;
            _history.Add(index);
            if (_history.Count > 200)
            {
                _history.RemoveAt(0);
            }
            _historyPos = _history.Count - 1;
            if (Read(index) is { } result) return result;
        }
        return null;
    }

    public (PresetInfo Info, string Text)? Previous()
    {
        while (_historyPos > 0)
        {
            _historyPos--;
            if (Read(_history[_historyPos]) is { } result) return result;
        }
        return null;
    }

    public void MarkBroken(PresetInfo info) => _broken.Add(info.Key);

    private int DrawFromBag()
    {
        if (_bag.Count == 0)
        {
            for (int i = 0; i < _all.Count; i++)
            {
                var p = _all[i].Info;
                if ((_category.Length == 0 || p.Category == _category) && !_broken.Contains(p.Key)) _bag.Add(i);
            }
            if (_bag.Count == 0) return -1;
        }
        int pick = _rng.Next(_bag.Count);
        int index = _bag[pick];
        _bag[pick] = _bag[^1];
        _bag.RemoveAt(_bag.Count - 1);
        return index;
    }

    private (PresetInfo, string)? Read(int index)
    {
        var (info, entry, file) = _all[index];
        if (_broken.Contains(info.Key)) return null;
        try
        {
            string text;
            if (entry != null)
            {
                using var s = entry.Open();
                using var r = new StreamReader(s, Encoding.UTF8);
                text = r.ReadToEnd();
            }
            else
            {
                text = File.ReadAllText(file!);
            }
            if (text.Length < 20)
            {
                _broken.Add(info.Key);
                return null;
            }
            return (info, text);
        }
        catch (Exception ex)
        {
            Log.Error($"Couldn't read preset {info.Key}", ex);
            _broken.Add(info.Key);
            return null;
        }
    }

    public void Dispose() => _zip?.Dispose();
}
