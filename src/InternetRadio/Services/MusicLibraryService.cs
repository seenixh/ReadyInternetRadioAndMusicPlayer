using System.Collections.ObjectModel;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using InternetRadio.Infrastructure;
using InternetRadio.Models;
using StorageFile = global::Windows.Storage.StorageFile;
using ThumbnailMode = global::Windows.Storage.FileProperties.ThumbnailMode;
using ThumbnailType = global::Windows.Storage.FileProperties.ThumbnailType;

namespace InternetRadio.Services;

/// <summary>
/// The user's own music: folders and files they added. The songs stay where they are; the app keeps a list of them
/// with what their tags say (in music.json), reads only files that are new or changed when it scans again, and reads a
/// song's cover from the file (or a cover picture in its folder) when it plays.
/// </summary>
public sealed class MusicLibraryService : ObservableObject
{
    public static readonly string[] Extensions =
    {
        ".mp3", ".flac", ".m4a", ".aac", ".ogg", ".oga", ".opus", ".wav", ".wma", ".aif", ".aiff", ".ape", ".wv", ".mka", ".mpc",
    };

    private static readonly string[] CoverNames = { "cover", "folder", "front", "album", "albumart", "albumartsmall" };

    private readonly Dictionary<string, MusicTrack> _byId = new();
    private readonly DispatcherTimer _saveTimer;
    private readonly List<string> _excluded = new();
    private bool _isScanning;
    private bool _scanAgain;
    private string? _status;

    public MusicLibraryService()
    {
        _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _saveTimer.Tick += (_, _) => SaveNow();
    }

    public static string DataFile => Path.Combine(AppPaths.DataDir, "music.json");

    public ObservableCollection<string> Folders { get; } = new();

    /// <summary>Files added one at a time.</summary>
    public ObservableCollection<string> Files { get; } = new();

    public BulkObservableCollection<MusicTrack> Tracks { get; } = new();

    /// <summary>The songs or the folders changed.</summary>
    public event EventHandler? Changed;

    public bool IsScanning { get => _isScanning; private set => Set(ref _isScanning, value); }

    /// <summary>What the scan is doing, or what it found; null when there's nothing to say.</summary>
    public string? Status { get => _status; private set => Set(ref _status, value); }

    public MusicTrack? Get(string? id) => id != null && _byId.TryGetValue(id, out var t) ? t : null;

    /// <summary>The station for a My music id ("music:…"), for resuming the last thing played.</summary>
    public Station? FindStation(string id) => Get(id)?.Station;

    public static bool IsAudioFile(string path) =>
        Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    // ------------------------------------------------------------------ loading / saving

    public void Load()
    {
        var data = JsonStore.Load<MusicData>(DataFile) ?? new MusicData();
        foreach (var f in data.Folders.Distinct(StringComparer.OrdinalIgnoreCase)) Folders.Add(f);
        foreach (var f in data.Files.Distinct(StringComparer.OrdinalIgnoreCase)) Files.Add(f);
        _excluded.AddRange(data.Excluded);
        SetTracks(data.Tracks.Where(t => !string.IsNullOrWhiteSpace(t.Path)));
    }

    private void ScheduleSave()
    {
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    public void SaveNow()
    {
        _saveTimer.Stop();
        try
        {
            JsonStore.Save(DataFile, new MusicData
            {
                Folders = Folders.ToList(),
                Files = Files.ToList(),
                Excluded = _excluded.ToList(),
                Tracks = Tracks.ToList(),
            });
        }
        catch (Exception ex)
        {
            Log.Error("Saving My music failed", ex);
        }
    }

    private void SetTracks(IEnumerable<MusicTrack> tracks)
    {
        var sorted = tracks
            .OrderBy(t => t.SortArtist, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(t => t.Album ?? t.FolderName, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(t => t.TrackNumber)
            .ThenBy(t => t.Title, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        // Keep the objects of songs already known, so what's playing stays marked as playing
        var keep = Tracks.ToDictionary(t => t.Id);
        for (int i = 0; i < sorted.Count; i++)
        {
            if (keep.TryGetValue(sorted[i].Id, out var old) && old.Size == sorted[i].Size && old.Modified == sorted[i].Modified)
                sorted[i] = old;
        }
        _byId.Clear();
        foreach (var t in sorted) _byId[t.Id] = t;
        Tracks.ReplaceAll(sorted);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    // ------------------------------------------------------------------ adding and removing

    /// <summary>Adds folders and files (as dropped or picked), then scans for what's new.</summary>
    public void Add(IEnumerable<string> paths)
    {
        bool added = false;
        foreach (var raw in paths)
        {
            var path = Path.GetFullPath(raw);
            if (Directory.Exists(path))
            {
                // A folder inside one already added is already covered; one that contains added folders replaces them
                if (Folders.Any(f => IsInside(path, f))) continue;
                foreach (var inner in Folders.Where(f => IsInside(f, path)).ToList()) Folders.Remove(inner);
                Folders.Add(path);
                _excluded.RemoveAll(e => IsInside(e, path));
                added = true;
            }
            else if (File.Exists(path) && IsAudioFile(path))
            {
                // A song taken out earlier comes back; one inside an added folder is found by the scan
                _excluded.RemoveAll(e => e.Equals(path, StringComparison.OrdinalIgnoreCase));
                if (!Folders.Any(f => IsInside(path, f)) && !Files.Contains(path, StringComparer.OrdinalIgnoreCase))
                    Files.Add(path);
                added = true;
            }
        }
        if (!added) return;
        ScheduleSave();
        Changed?.Invoke(this, EventArgs.Empty);
        _ = ScanAsync();
    }

    public void RemoveFolder(string folder)
    {
        if (!Folders.Remove(folder)) return;
        _excluded.RemoveAll(e => IsInside(e, folder));
        SetTracks(Tracks.Where(t => !IsInside(t.Path, folder) || Files.Contains(t.Path, StringComparer.OrdinalIgnoreCase)).ToList());
        ScheduleSave();
    }

    /// <summary>Takes songs out of My music. Files on disk are left alone; songs in a folder stay out of later scans.</summary>
    public void Remove(IEnumerable<MusicTrack> tracks)
    {
        var set = tracks.ToHashSet();
        if (set.Count == 0) return;
        foreach (var t in set)
        {
            var file = Files.FirstOrDefault(f => f.Equals(t.Path, StringComparison.OrdinalIgnoreCase));
            if (file != null) Files.Remove(file);
            if (Folders.Any(f => IsInside(t.Path, f)) && !_excluded.Contains(t.Path, StringComparer.OrdinalIgnoreCase))
                _excluded.Add(t.Path);
        }
        SetTracks(Tracks.Where(t => !set.Contains(t)).ToList());
        ScheduleSave();
    }

    private static bool IsInside(string path, string folder)
    {
        var f = folder.TrimEnd('\\', '/') + "\\";
        return path.StartsWith(f, StringComparison.OrdinalIgnoreCase) || path.Equals(folder, StringComparison.OrdinalIgnoreCase);
    }

    // ------------------------------------------------------------------ scanning

    /// <summary>Finds the songs in the folders and files, reading tags only for files that are new or changed.</summary>
    public async Task ScanAsync()
    {
        if (IsScanning)
        {
            _scanAgain = true;
            return;
        }
        IsScanning = true;
        try
        {
            do
            {
                _scanAgain = false;
                await ScanOnceAsync();
            } while (_scanAgain);
        }
        catch (Exception ex)
        {
            Log.Error("Scanning My music failed", ex);
            Status = "Couldn't finish looking through your music: " + ex.Message;
        }
        finally
        {
            IsScanning = false;
        }
    }

    private async Task ScanOnceAsync()
    {
        Status = "Looking for music…";
        var folders = Folders.ToList();
        var files = Files.ToList();
        var excluded = new HashSet<string>(_excluded, StringComparer.OrdinalIgnoreCase);
        var known = Tracks.GroupBy(t => t.Path, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var found = await Task.Run(() =>
        {
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
            };
            foreach (var folder in folders)
            {
                if (!Directory.Exists(folder)) continue;
                try
                {
                    foreach (var f in Directory.EnumerateFiles(folder, "*", options))
                        if (IsAudioFile(f) && !excluded.Contains(f)) paths.Add(f);
                }
                catch (Exception ex) { Log.Info($"Couldn't look through {folder}: {ex.Message}"); }
            }
            foreach (var f in files)
                if (File.Exists(f)) paths.Add(f);
            return paths.Select(p => new FileInfo(p)).ToList();
        });

        var result = new List<MusicTrack>(found.Count);
        var toRead = new List<FileInfo>();
        foreach (var info in found)
        {
            if (known.TryGetValue(info.FullName, out var t) && t.Size == info.Length && t.Modified == info.LastWriteTimeUtc) result.Add(t);
            else toRead.Add(info);
        }

        if (toRead.Count > 0)
        {
            int done = 0;
            var read = new MusicTrack[toRead.Count];
            Status = $"Reading {toRead.Count:N0} songs…";
            var progress = new DispatcherTimer(TimeSpan.FromMilliseconds(400), DispatcherPriority.Background,
                (_, _) => Status = $"Reading songs… {Volatile.Read(ref done):N0} of {toRead.Count:N0}", Dispatcher.CurrentDispatcher);
            progress.Start();
            try
            {
                await Parallel.ForEachAsync(Enumerable.Range(0, toRead.Count),
                    new ParallelOptions { MaxDegreeOfParallelism = 4 },
                    async (i, _) =>
                    {
                        read[i] = await ReadTagsAsync(toRead[i]).ConfigureAwait(false);
                        Interlocked.Increment(ref done);
                    });
            }
            finally
            {
                progress.Stop();
            }
            result.AddRange(read);
        }

        SetTracks(result);
        ScheduleSave();
        Status = result.Count == 0 && (folders.Count > 0 || files.Count > 0) ? "No songs found in the folders you added" : null;
    }

    /// <summary>A song's tags, through Windows' own reader (the same one File Explorer uses).</summary>
    private static async Task<MusicTrack> ReadTagsAsync(FileInfo info)
    {
        var track = new MusicTrack
        {
            Path = info.FullName,
            Size = info.Length,
            Modified = info.LastWriteTimeUtc,
            Title = Path.GetFileNameWithoutExtension(info.Name),
        };
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(info.FullName);
            var props = await file.Properties.GetMusicPropertiesAsync();
            if (!string.IsNullOrWhiteSpace(props.Title)) track.Title = props.Title.Trim();
            track.AlbumArtist = Clean(props.AlbumArtist);
            track.Artist = Clean(props.Artist) ?? track.AlbumArtist;
            track.Album = Clean(props.Album);
            track.Genre = props.Genre?.Select(Clean).FirstOrDefault(g => g != null);
            track.Year = (int)props.Year;
            track.TrackNumber = (int)props.TrackNumber;
            track.Seconds = props.Duration.TotalSeconds;
            track.Bitrate = (int)(props.Bitrate / 1000);
        }
        catch (Exception ex)
        {
            Log.Info($"Couldn't read the tags of {info.FullName}: {ex.Message}");
        }

        // No tags: "Artist - Title" in the file name is common
        if (track.Artist == null)
        {
            var name = Path.GetFileNameWithoutExtension(info.Name);
            int dash = name.IndexOf(" - ", StringComparison.Ordinal);
            if (dash > 0)
            {
                var artist = name[..dash].Trim();
                // "01 - Title" is a track number, not an artist
                if (!artist.All(char.IsDigit))
                {
                    track.Artist = artist;
                    if (track.Title == name) track.Title = name[(dash + 3)..].Trim();
                }
                else if (track.Title == name)
                {
                    track.Title = name[(dash + 3)..].Trim();
                    if (track.TrackNumber == 0 && int.TryParse(artist, out int n)) track.TrackNumber = n;
                }
            }
        }
        return track;

        static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
    }

    // ------------------------------------------------------------------ covers

    /// <summary>
    /// The song's cover: the picture in the file, or else a cover picture in its folder (cover.jpg, folder.jpg…).
    /// What was found is kept, so each file is only looked at once.
    /// </summary>
    public async Task<ImageSource?> GetCoverAsync(MusicTrack track)
    {
        var cache = Path.Combine(AppPaths.ArtDir, "file-" + Convert.ToHexString(SHA1.HashData(
            Encoding.UTF8.GetBytes($"{track.Path.ToUpperInvariant()}|{track.Size}|{track.Modified.Ticks}")))[..24] + ".cover");
        byte[]? data = await Task.Run(async () =>
        {
            try
            {
                if (File.Exists(cache)) return await File.ReadAllBytesAsync(cache);
                var bytes = await ReadCoverAsync(track.Path) ?? Array.Empty<byte>();
                // An empty file says "this song has no cover", so it isn't looked for again
                try { await File.WriteAllBytesAsync(cache, bytes); } catch { }
                return bytes;
            }
            catch (Exception ex)
            {
                Log.Info($"Couldn't read the cover of {track.Path}: {ex.Message}");
                return null;
            }
        });
        if (data is not { Length: > 0 }) return null;
        try
        {
            var bmp = new BitmapImage();
            using var ms = new MemoryStream(data);
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bmp.DecodePixelWidth = 600;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    private static async Task<byte[]?> ReadCoverAsync(string path)
    {
        // The picture stored in the file, as File Explorer shows it
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(path);
            using var thumb = await file.GetThumbnailAsync(ThumbnailMode.MusicView, 600);
            if (thumb != null && thumb.Type == ThumbnailType.Image && thumb.Size > 0)
            {
                using var stream = thumb.AsStreamForRead();
                using var ms = new MemoryStream();
                await stream.CopyToAsync(ms);
                if (ms.Length > 0) return ms.ToArray();
            }
        }
        catch (Exception ex)
        {
            Log.Info($"No cover in {path}: {ex.Message}");
        }

        // A cover picture beside it
        var folder = Path.GetDirectoryName(path);
        if (folder == null || !Directory.Exists(folder)) return null;
        foreach (var file in Directory.EnumerateFiles(folder))
        {
            var ext = Path.GetExtension(file).ToLowerInvariant();
            if (ext is not (".jpg" or ".jpeg" or ".png")) continue;
            var name = Path.GetFileNameWithoutExtension(file).ToLowerInvariant();
            if (CoverNames.Any(c => name == c || name.StartsWith("albumart_"))) return await File.ReadAllBytesAsync(file);
        }
        return null;
    }
}
