using System.IO;
using System.Net.Http;
using System.Windows.Threading;
using InternetRadio.Infrastructure;
using InternetRadio.Models;

namespace InternetRadio.Services;

/// <summary>
/// Records a station by saving its raw audio stream to disk (MP3/AAC/Ogg files play anywhere).
/// Uses its own connection, so playback is unaffected.
/// </summary>
public sealed class StreamRecorder : ObservableObject
{
    private readonly HttpClient _http;
    private readonly SettingsService _settings;
    private readonly DispatcherTimer _clock;
    private CancellationTokenSource? _cts;
    private DateTime _startedAt;
    private long _bytes;
    private bool _isRecording;
    private string? _currentFile;
    private Station? _station;

    public StreamRecorder(HttpClient http, SettingsService settings)
    {
        _http = http;
        _settings = settings;
        _clock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _clock.Tick += (_, _) =>
        {
            OnPropertyChanged(nameof(Elapsed));
            OnPropertyChanged(nameof(ElapsedText));
            OnPropertyChanged(nameof(BytesWritten));
            OnPropertyChanged(nameof(StatusText));
        };
    }

    public bool IsRecording
    {
        get => _isRecording;
        private set { if (Set(ref _isRecording, value)) OnPropertyChanged(nameof(StatusText)); }
    }

    public Station? Station { get => _station; private set => Set(ref _station, value); }
    public string? CurrentFile { get => _currentFile; private set => Set(ref _currentFile, value); }
    public TimeSpan Elapsed => IsRecording ? DateTime.Now - _startedAt : TimeSpan.Zero;
    public string ElapsedText => TimeSpanConverter.Format(Elapsed);
    public long BytesWritten => Interlocked.Read(ref _bytes);

    public string StatusText => IsRecording
        ? $"Recording {Station?.Name} · {ElapsedText} · {FileSizeConverter.Format(BytesWritten)}"
        : "Not recording";

    public string Folder
    {
        get
        {
            var f = _settings.Current.RecordingsFolder;
            return string.IsNullOrWhiteSpace(f) ? AppPaths.DefaultRecordingsDir : f;
        }
    }

    /// <summary>Raised on the UI thread with the finished file path (or null) and an error message (or null).</summary>
    public event EventHandler<(string? File, string? Error)>? Finished;

    public async Task StartAsync(Station station)
    {
        if (IsRecording) Stop();
        var cts = new CancellationTokenSource();
        _cts = cts;

        var url = await StreamResolver.ResolveAsync(_http, station.StreamUrl, cts.Token);
        if (url.Contains(".m3u8", StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException("This station uses HLS streaming, which can't be recorded.");

        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("Icy-MetaData", "0");
        HttpResponseMessage response;
        using (var connect = CancellationTokenSource.CreateLinkedTokenSource(cts.Token))
        {
            connect.CancelAfter(TimeSpan.FromSeconds(15));
            response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, connect.Token);
        }
        if (!response.IsSuccessStatusCode)
        {
            response.Dispose();
            throw new HttpRequestException($"The station refused the connection ({(int)response.StatusCode}).");
        }

        var mediaType = response.Content.Headers.ContentType?.MediaType?.ToLowerInvariant() ?? "";
        if (mediaType.Contains("mpegurl") || mediaType.StartsWith("text/html") || mediaType.Contains("dash"))
        {
            response.Dispose();
            throw new NotSupportedException("This station's stream format can't be recorded.");
        }

        Directory.CreateDirectory(Folder);
        var ext = ExtensionFor(mediaType, station.Codec);
        var name = Sanitize($"{station.Name} {DateTime.Now:yyyy-MM-dd HH-mm-ss}") + ext;
        var path = Path.Combine(Folder, name);

        Station = station;
        CurrentFile = path;
        _startedAt = DateTime.Now;
        Interlocked.Exchange(ref _bytes, 0);
        IsRecording = true;
        _clock.Start();

        var ui = Dispatcher.CurrentDispatcher;
        _ = Task.Run(async () =>
        {
            string? error = null;
            try
            {
                await using var source = await response.Content.ReadAsStreamAsync(cts.Token);
                await using var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read, 64 * 1024, useAsync: true);
                var buffer = new byte[32 * 1024];
                while (!cts.IsCancellationRequested)
                {
                    int n = await source.ReadAsync(buffer, cts.Token);
                    if (n == 0) break;
                    await file.WriteAsync(buffer.AsMemory(0, n), cts.Token);
                    Interlocked.Add(ref _bytes, n);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                error = "Recording stopped: " + ex.Message;
                Log.Error("Recording failed", ex);
            }
            finally
            {
                response.Dispose();
            }

            await ui.InvokeAsync(() =>
            {
                if (!ReferenceEquals(_cts, cts)) return;
                _clock.Stop();
                IsRecording = false;
                _cts = null;
                OnPropertyChanged(nameof(Elapsed));
                OnPropertyChanged(nameof(ElapsedText));
                Finished?.Invoke(this, (path, error));
            });
        });
    }

    public void Stop() => _cts?.Cancel();

    private static string ExtensionFor(string mediaType, string? codec)
    {
        switch (mediaType)
        {
            case "audio/mpeg":
            case "audio/mp3":
                return ".mp3";
            case "audio/aac":
            case "audio/aacp":
            case "audio/x-aac":
                return ".aac";
            case "audio/ogg":
            case "application/ogg":
            case "audio/opus":
                return ".ogg";
            case "audio/flac":
                return ".flac";
        }
        return (codec ?? "").ToUpperInvariant() switch
        {
            "AAC" or "AAC+" or "AACP" => ".aac",
            "OGG" or "OPUS" or "VORBIS" => ".ogg",
            "FLAC" => ".flac",
            _ => ".mp3",
        };
    }

    private static string Sanitize(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var clean = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
        return clean.Length > 120 ? clean[..120] : clean;
    }
}
