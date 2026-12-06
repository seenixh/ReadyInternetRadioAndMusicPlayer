using System.Net.Http;
using InternetRadio.Models;

namespace InternetRadio.Services;

public enum SongStatus { Looking, Found, NoTitle, NotShared, Failed }

/// <summary>What a station is playing, as far as the map's hover card can tell.</summary>
public sealed record SongResult(SongStatus Status, string? Title = null)
{
    public static readonly SongResult Looking = new(SongStatus.Looking);
}

/// <summary>
/// Finds out what a station on the map is playing right now, for the card shown when you hover over its dot. It asks
/// the station's own server for the stream's song title (the same way the player does), keeps the answer for a minute,
/// and never asks about more than two stations at once. For the station that's playing it uses the player's title.
/// </summary>
public sealed class StationSongProbe
{
    private static readonly TimeSpan KeepFor = TimeSpan.FromSeconds(60);

    private readonly HttpClient _http;
    private readonly PlayerService _player;
    private readonly Dictionary<string, (DateTime At, SongResult Result)> _cache = new();
    private readonly SemaphoreSlim _gate = new(2, 2);

    public StationSongProbe(HttpClient http, PlayerService player)
    {
        _http = http;
        _player = player;
    }

    /// <summary>Is this the station the player has (playing or not)?</summary>
    public static bool IsCurrent(MapStation station, Station? current) =>
        current != null && (ReferenceEquals(station.Saved, current)
                            || (!string.IsNullOrEmpty(station.DirectoryId) && station.DirectoryId == current.RadioBrowserId)
                            || LibraryService.NormalizeUrl(station.StreamUrl) == LibraryService.NormalizeUrl(current.StreamUrl));

    /// <summary>The cached answer, if there's a fresh one (so the card can show it straight away).</summary>
    public SongResult? Peek(MapStation station)
    {
        if (_player.IsActive && IsCurrent(station, _player.CurrentStation)) return FromPlayer();
        lock (_cache)
            return _cache.TryGetValue(station.StreamUrl, out var hit) && DateTime.UtcNow - hit.At < KeepFor ? hit.Result : null;
    }

    public async Task<SongResult> GetAsync(MapStation station, CancellationToken ct)
    {
        if (Peek(station) is { } known) return known;
        string url = station.StreamUrl;
        if (!url.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return new SongResult(SongStatus.NotShared);

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        SongResult result;
        try
        {
            var resolved = await StreamResolver.ResolveAsync(_http, url, ct).ConfigureAwait(false);
            if (resolved.Contains(".m3u8", StringComparison.OrdinalIgnoreCase)) result = new SongResult(SongStatus.NotShared);
            else
            {
                var (supported, title) = await IcyTitleReader.ReadAsync(_http, resolved, ct).ConfigureAwait(false);
                result = !supported ? new SongResult(SongStatus.NotShared)
                    : title == null ? new SongResult(SongStatus.NoTitle)
                    : new SongResult(SongStatus.Found, title);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception)
        {
            result = new SongResult(SongStatus.Failed);
        }
        finally
        {
            _gate.Release();
        }
        lock (_cache)
        {
            if (_cache.Count > 300) _cache.Clear();
            _cache[url] = (DateTime.UtcNow, result);
        }
        return result;
    }

    private SongResult FromPlayer() =>
        string.IsNullOrWhiteSpace(_player.NowPlaying) ? new SongResult(SongStatus.NoTitle) : new SongResult(SongStatus.Found, _player.NowPlaying);
}
