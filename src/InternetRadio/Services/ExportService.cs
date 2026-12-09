using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Windows.Threading;

namespace InternetRadio.Services;

/// <summary>
/// Exports everything the app keeps into one zip file, now or on a schedule, and brings an export back in.
/// <para>
/// An export holds every file in the app's data folder: settings, stations and lists, favorites and history, My music
/// and liked songs, song and station ratings, local stations and weather, the covers chosen for songs, liked songs'
/// covers and the visualizer's own presets. The log, the caches (logos and album art, which come back by themselves)
/// and the music and recording files themselves stay out: an export is small, and the songs are on the PC already.
/// </para>
/// <para>
/// Importing replaces all of it. The export is unpacked next to the data, and the app restarts; before anything else
/// loads, the data there is put aside in a "Before import" folder and the export takes its place.
/// </para>
/// </summary>
public sealed class ExportService
{
    /// <summary>What an export's file names start with; the scheduled export only ever removes files named like this.</summary>
    public const string FilePrefix = "Ready Radio export ";

    /// <summary>The note inside every export saying what it is and when it was made.</summary>
    private const string ManifestName = "ready-radio-export.json";

    private const string PendingDirName = "Import (pending)";
    private const string BeforeImportPrefix = "Before import ";

    public const string Daily = "Day", Weekly = "Week", Monthly = "Month";

    private readonly App _app;
    private readonly DispatcherTimer _timer;
    private bool _running;
    private string? _notifiedError;

    public ExportService(App app)
    {
        _app = app;
        // The schedule is checked now and then while the app runs; an export that came due while it was closed
        // happens soon after it starts
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(2) };
        _timer.Tick += async (_, _) =>
        {
            _timer.Interval = TimeSpan.FromMinutes(30);
            await RunScheduledAsync();
        };
        _timer.Start();
    }

    /// <summary>An export finished or failed, or the schedule changed.</summary>
    public event EventHandler? Changed;

    private Models.AppSettings S => _app.Settings.Current;

    public bool IsRunning => _running;

    /// <summary>Where scheduled exports go when no folder has been chosen.</summary>
    public static string DefaultFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), $"{App.AppName} exports");

    /// <summary>A new export's file name, with the date and time it was made.</summary>
    public static string NewFileName() => $"{FilePrefix}{DateTime.Now:yyyy-MM-dd HHmm}.zip";

    // ------------------------------------------------------------------ exporting

    /// <summary>
    /// Writes everything into a zip file at <paramref name="path"/> (replacing one that's there). The app's data is
    /// saved first, so the export has the latest of everything.
    /// </summary>
    public async Task<ExportResult> ExportAsync(string path)
    {
        _app.SaveAllNow();
        var version = typeof(App).Assembly.GetName().Version?.ToString(3) ?? "";
        return await Task.Run(() => WriteZip(path, version));
    }

    private static ExportResult WriteZip(string path, string version)
    {
        var data = AppPaths.DataDir;
        var files = FilesToExport(data).ToList();
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        // Written next to its final place, then moved there: a half-written export never looks like a finished one
        var part = path + ".part";
        long bytes = 0;
        using (var stream = File.Create(part))
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
        {
            foreach (var file in files)
            {
                var name = Path.GetRelativePath(data, file).Replace('\\', '/');
                var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
                entry.LastWriteTime = File.GetLastWriteTime(file);
                using var to = entry.Open();
                using var from = OpenShared(file);
                from.CopyTo(to);
                bytes += from.Length;
            }
            var manifest = zip.CreateEntry(ManifestName);
            using (var to = manifest.Open())
                JsonSerializer.Serialize(to, new ExportManifest(App.AppName, version, DateTime.Now, files.Count), new JsonSerializerOptions { WriteIndented = true });
        }
        File.Move(part, path, true);
        Log.Info($"Exported {files.Count} files to {path}");
        return new ExportResult(path, files.Count, bytes);
    }

    /// <summary>Everything in the data folder but the log, half-saved files, an import waiting to happen and the data put aside by earlier imports.</summary>
    private static IEnumerable<string> FilesToExport(string data)
    {
        foreach (var file in Directory.EnumerateFiles(data))
        {
            var name = Path.GetFileName(file);
            if (name.StartsWith("app.log", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)) continue;
            yield return file;
        }
        foreach (var dir in Directory.EnumerateDirectories(data))
        {
            var name = Path.GetFileName(dir);
            if (name == PendingDirName || name.StartsWith(BeforeImportPrefix, StringComparison.Ordinal)) continue;
            foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)) yield return file;
        }
    }

    /// <summary>Opens a file for reading while the app may be saving it: a save replaces the file whole, so this is safe.</summary>
    private static FileStream OpenShared(string file)
    {
        for (int attempt = 1; ; attempt++)
        {
            try { return new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); }
            catch (IOException) when (attempt < 4) { Thread.Sleep(150); }
        }
    }

    // ------------------------------------------------------------------ the schedule

    /// <summary>When the next scheduled export is due, or null when they're off.</summary>
    public DateTime? NextDue
    {
        get
        {
            if (!S.AutoExport) return null;
            if (S.LastAutoExport is not { } last) return DateTime.Now;
            return S.AutoExportEvery switch
            {
                Daily => last.AddDays(1),
                Monthly => last.AddMonths(1),
                _ => last.AddDays(7),
            };
        }
    }

    /// <summary>Turns scheduled exports on or off; turned on, the first one happens right away.</summary>
    public void SetAuto(bool on)
    {
        S.AutoExport = on;
        if (on && string.IsNullOrWhiteSpace(S.AutoExportFolder)) S.AutoExportFolder = DefaultFolder;
        _app.Settings.Save();
        Changed?.Invoke(this, EventArgs.Empty);
        if (on) _ = RunScheduledAsync();
    }

    public void SetFolder(string folder)
    {
        S.AutoExportFolder = folder;
        S.LastAutoExportError = null;
        _app.Settings.Save();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void SetEvery(string every)
    {
        S.AutoExportEvery = every is Daily or Monthly ? every : Weekly;
        _app.Settings.Save();
        Changed?.Invoke(this, EventArgs.Empty);
        _ = RunScheduledAsync();
    }

    public void SetKeep(int keep)
    {
        S.AutoExportKeep = Math.Max(0, keep);
        _app.Settings.Save();
        Changed?.Invoke(this, EventArgs.Empty);
        if (S.AutoExport && Directory.Exists(S.AutoExportFolder)) Prune(S.AutoExportFolder!, S.AutoExportKeep);
    }

    /// <summary>Exports to the chosen folder if one is due (or <paramref name="now"/> says to anyway).</summary>
    public async Task RunScheduledAsync(bool now = false)
    {
        if (_running || !S.AutoExport || string.IsNullOrWhiteSpace(S.AutoExportFolder)) return;
        if (!now && NextDue is { } due && DateTime.Now < due) return;
        _running = true;
        Changed?.Invoke(this, EventArgs.Empty);
        var folder = S.AutoExportFolder!;
        try
        {
            var path = Path.Combine(folder, NewFileName());
            if (File.Exists(path)) path = Path.Combine(folder, $"{FilePrefix}{DateTime.Now:yyyy-MM-dd HHmmss}.zip");
            var result = await ExportAsync(path);
            S.LastAutoExport = DateTime.Now;
            S.LastAutoExportFile = Path.GetFileName(result.Path);
            S.LastAutoExportError = null;
            _notifiedError = null;
            await Task.Run(() => Prune(folder, S.AutoExportKeep));
        }
        catch (Exception ex)
        {
            Log.Error("Scheduled export failed", ex);
            S.LastAutoExportError = ex.Message;
            // Said once, not every time it tries again
            if (_notifiedError != ex.Message)
            {
                _notifiedError = ex.Message;
                _app.Tray?.Notify("Export failed", $"{App.AppName} couldn't export to {folder}: {ex.Message}");
            }
        }
        finally
        {
            _running = false;
            _app.Settings.Save();
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Keeps the newest <paramref name="keep"/> exports in the folder (all of them when it's 0), removing older ones. Only files this app named are touched.</summary>
    private static void Prune(string folder, int keep)
    {
        if (keep <= 0) return;
        try
        {
            var old = new DirectoryInfo(folder).EnumerateFiles($"{FilePrefix}*.zip")
                .OrderByDescending(f => f.LastWriteTimeUtc).Skip(keep).ToList();
            foreach (var f in old)
            {
                f.Delete();
                Log.Info($"Removed an old export: {f.Name}");
            }
        }
        catch (Exception ex)
        {
            Log.Error("Removing old exports failed", ex);
        }
    }

    // ------------------------------------------------------------------ importing

    /// <summary>What an export says about itself: which app made it and when. Throws when the file isn't an export from this app.</summary>
    public static ExportManifest ReadManifest(string zipPath)
    {
        using var zip = ZipFile.OpenRead(zipPath);
        return ReadManifest(zip);
    }

    private static ExportManifest ReadManifest(ZipArchive zip)
    {
        var note = zip.GetEntry(ManifestName) ?? throw new InvalidDataException($"This isn't a {App.AppName} export.");
        ExportManifest? manifest;
        using (var s = note.Open()) manifest = JsonSerializer.Deserialize<ExportManifest>(s);
        if (manifest == null || manifest.App != App.AppName) throw new InvalidDataException($"This isn't a {App.AppName} export.");
        return manifest;
    }

    /// <summary>Unpacks an export next to the app's data, ready to take its place when the app restarts.</summary>
    public static void PrepareImport(string zipPath)
    {
        using var zip = ZipFile.OpenRead(zipPath);
        ReadManifest(zip);

        var pending = Path.Combine(AppPaths.DataDir, PendingDirName);
        if (Directory.Exists(pending)) Directory.Delete(pending, true);
        Directory.CreateDirectory(pending);
        var root = Path.GetFullPath(pending) + Path.DirectorySeparatorChar;
        foreach (var entry in zip.Entries)
        {
            if (entry.FullName == ManifestName || string.IsNullOrEmpty(entry.Name)) continue;
            // Only into the folder it's unpacked to, whatever the names inside say
            var target = Path.GetFullPath(Path.Combine(pending, entry.FullName));
            if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            entry.ExtractToFile(target, true);
        }
    }

    /// <summary>
    /// At startup, before anything loads: an import waiting from last time takes the place of the data, which is put
    /// aside in a "Before import" folder first.
    /// </summary>
    /// <returns>An import was put in place.</returns>
    public static bool ApplyPendingImport()
    {
        var data = AppPaths.DataDir;
        var pending = Path.Combine(data, PendingDirName);
        if (!Directory.Exists(pending)) return false;
        try
        {
            var aside = Path.Combine(data, $"{BeforeImportPrefix}{DateTime.Now:yyyy-MM-dd HHmmss}");
            Directory.CreateDirectory(aside);
            foreach (var file in FilesToExport(data).ToList())
            {
                var to = Path.Combine(aside, Path.GetRelativePath(data, file));
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                File.Move(file, to, true);
            }
            foreach (var dir in Directory.EnumerateDirectories(data).ToList())
            {
                var name = Path.GetFileName(dir);
                if (name != PendingDirName && !name.StartsWith(BeforeImportPrefix, StringComparison.Ordinal) && !Directory.EnumerateFileSystemEntries(dir).Any())
                    Directory.Delete(dir);
            }
            foreach (var file in Directory.EnumerateFiles(pending, "*", SearchOption.AllDirectories).ToList())
            {
                var to = Path.Combine(data, Path.GetRelativePath(pending, file));
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                File.Move(file, to, true);
            }
            Directory.Delete(pending, true);
            Log.Info($"Imported an export; the data from before is in \"{Path.GetFileName(aside)}\"");
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("Applying an import failed", ex);
            return false;
        }
    }
}

/// <summary>An export that was written: where, how many files, and how big they were.</summary>
public sealed record ExportResult(string Path, int Files, long Bytes);

/// <summary>The note inside an export: which app made it, which version, and when.</summary>
public sealed record ExportManifest(string App, string Version, DateTime Exported, int Files);
