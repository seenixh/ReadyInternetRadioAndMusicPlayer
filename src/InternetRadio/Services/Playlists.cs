using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using InternetRadio.Models;

namespace InternetRadio.Services;

public sealed record PlaylistEntry(string Url, string? Title);

/// <summary>Parses .pls / .m3u / .asx / .xspf playlists and resolves playlist URLs to the real stream.</summary>
public static class StreamResolver
{
    private static readonly string[] PlaylistExtensions = { ".pls", ".m3u", ".asx", ".xspf", ".wax", ".wvx" };
    private static readonly string[] StreamMediaTypes = { "audio/mpeg", "audio/mp3", "audio/aac", "audio/aacp", "audio/ogg", "application/ogg", "audio/flac", "audio/opus" };

    public static bool LooksLikePlaylist(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
        var path = uri.AbsolutePath.ToLowerInvariant();
        return PlaylistExtensions.Any(path.EndsWith);
    }

    public static async Task<string> ResolveAsync(HttpClient http, string url, CancellationToken ct = default, int depth = 0)
    {
        url = url.Trim();
        if (depth > 2 || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != "http" && uri.Scheme != "https"))
            return url;
        if (!LooksLikePlaylist(url)) return url;

        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(8));
            using var resp = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return url;

            var mediaType = resp.Content.Headers.ContentType?.MediaType?.ToLowerInvariant() ?? "";
            if (StreamMediaTypes.Contains(mediaType)) return url; // it's actually the stream itself

            await using var stream = await resp.Content.ReadAsStreamAsync(cts.Token).ConfigureAwait(false);
            var buffer = new byte[64 * 1024];
            int total = 0;
            while (total < buffer.Length)
            {
                int n = await stream.ReadAsync(buffer.AsMemory(total), cts.Token).ConfigureAwait(false);
                if (n == 0) break;
                total += n;
            }
            var text = Encoding.UTF8.GetString(buffer, 0, total);
            if (text.Contains("#EXT-X-", StringComparison.OrdinalIgnoreCase)) return url; // HLS: let VLC handle it

            var entries = Parse(text);
            var first = entries.FirstOrDefault(e => e.Url.StartsWith("http", StringComparison.OrdinalIgnoreCase)) ?? entries.FirstOrDefault();
            if (first != null) return await ResolveAsync(http, first.Url, ct, depth + 1).ConfigureAwait(false);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            Log.Error($"Could not resolve playlist {url}", ex);
        }
        return url;
    }

    public static List<PlaylistEntry> Parse(string text)
    {
        var result = new List<PlaylistEntry>();
        var trimmed = text.TrimStart('﻿', ' ', '\r', '\n', '\t');

        // PLS
        if (trimmed.StartsWith("[playlist]", StringComparison.OrdinalIgnoreCase) ||
            Regex.IsMatch(text, @"^\s*File\d+\s*=", RegexOptions.Multiline | RegexOptions.IgnoreCase))
        {
            var files = new SortedDictionary<int, string>();
            var titles = new Dictionary<int, string>();
            foreach (var line in text.Split('\n'))
            {
                var m = Regex.Match(line, @"^\s*(File|Title)(\d+)\s*=\s*(.+?)\s*$", RegexOptions.IgnoreCase);
                if (!m.Success) continue;
                int n = int.Parse(m.Groups[2].Value);
                if (m.Groups[1].Value.Equals("File", StringComparison.OrdinalIgnoreCase)) files[n] = m.Groups[3].Value;
                else titles[n] = m.Groups[3].Value;
            }
            foreach (var (n, file) in files)
                result.Add(new PlaylistEntry(file, titles.GetValueOrDefault(n)));
            return result;
        }

        // ASX / XSPF
        if (trimmed.StartsWith("<"))
        {
            foreach (Match m in Regex.Matches(text, @"<ref\s+href\s*=\s*""([^""]+)""", RegexOptions.IgnoreCase))
                result.Add(new PlaylistEntry(WebUtility.HtmlDecode(m.Groups[1].Value.Trim()), null));
            foreach (Match m in Regex.Matches(text, @"<location>\s*([^<]+?)\s*</location>", RegexOptions.IgnoreCase))
                result.Add(new PlaylistEntry(WebUtility.HtmlDecode(m.Groups[1].Value.Trim()), null));
            return result;
        }

        // M3U / plain list of URLs
        string? title = null;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            if (line.StartsWith("#EXTINF", StringComparison.OrdinalIgnoreCase))
            {
                int comma = line.IndexOf(',');
                title = comma >= 0 ? line[(comma + 1)..].Trim() : null;
                continue;
            }
            if (line.StartsWith('#')) continue;
            if (Uri.TryCreate(line, UriKind.Absolute, out var u) &&
                u.Scheme is "http" or "https" or "mms" or "mmsh" or "rtsp" or "rtmp")
            {
                result.Add(new PlaylistEntry(line, string.IsNullOrWhiteSpace(title) ? null : title));
            }
            title = null;
        }
        return result;
    }
}

/// <summary>Import and export of station collections.</summary>
public static class PlaylistIO
{
    public const string ImportFilter = "Playlists and backups (*.m3u;*.m3u8;*.pls;*.xspf;*.asx;*.json)|*.m3u;*.m3u8;*.pls;*.xspf;*.asx;*.json|All files (*.*)|*.*";
    public const string ExportFilter = "M3U playlist (*.m3u)|*.m3u|PLS playlist (*.pls)|*.pls|Internet Radio backup (*.json)|*.json";

    public sealed class ImportResult
    {
        public List<Station> Stations { get; } = new();
        public LibraryData? Backup { get; set; }
    }

    public static ImportResult Import(string path)
    {
        var result = new ImportResult();
        var ext = Path.GetExtension(path).ToLowerInvariant();
        var text = File.ReadAllText(path);

        if (ext == ".json")
        {
            var trimmed = text.TrimStart();
            if (trimmed.StartsWith("["))
            {
                result.Stations.AddRange(JsonSerializer.Deserialize<List<Station>>(text, JsonStore.Options) ?? new());
            }
            else
            {
                result.Backup = JsonSerializer.Deserialize<LibraryData>(text, JsonStore.Options) ?? new LibraryData();
            }
            return result;
        }

        foreach (var entry in StreamResolver.Parse(text))
        {
            result.Stations.Add(new Station
            {
                Name = string.IsNullOrWhiteSpace(entry.Title) ? NameFromUrl(entry.Url) : entry.Title!,
                StreamUrl = entry.Url,
            });
        }
        return result;
    }

    public static void Export(string path, IReadOnlyCollection<Station> stations, LibraryData? fullBackup = null)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        switch (ext)
        {
            case ".pls":
            {
                var sb = new StringBuilder("[playlist]\r\n");
                int i = 1;
                foreach (var s in stations)
                {
                    sb.Append($"File{i}={s.StreamUrl}\r\nTitle{i}={s.Name}\r\nLength{i}=-1\r\n");
                    i++;
                }
                sb.Append($"NumberOfEntries={stations.Count}\r\nVersion=2\r\n");
                File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
                break;
            }
            case ".json":
                JsonStore.Save(path, fullBackup ?? new LibraryData { Stations = stations.ToList() }, indented: true);
                break;
            default:
            {
                var sb = new StringBuilder("#EXTM3U\r\n");
                foreach (var s in stations)
                {
                    var logo = string.IsNullOrWhiteSpace(s.FaviconUrl) ? "" : $" tvg-logo=\"{s.FaviconUrl}\"";
                    var group = string.IsNullOrWhiteSpace(s.PrimaryGenre) ? "" : $" group-title=\"{s.PrimaryGenre}\"";
                    sb.Append($"#EXTINF:-1{logo}{group},{s.Name}\r\n{s.StreamUrl}\r\n");
                }
                File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
                break;
            }
        }
    }

    public static string NameFromUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host + u.AbsolutePath.TrimEnd('/') : url;
}
