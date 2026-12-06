using System.Net.Http;
using InternetRadio.Infrastructure;
using InternetRadio.Models;

namespace InternetRadio.Services;

/// <summary>Checks which stations are reachable by opening each stream briefly.</summary>
public sealed class HealthCheckService : ObservableObject
{
    private readonly HttpClient _http;
    private CancellationTokenSource? _cts;
    private bool _isRunning;
    private int _done;
    private int _total;
    private int _online;
    private int _offline;

    public HealthCheckService(HttpClient http) => _http = http;

    public bool IsRunning { get => _isRunning; private set => Set(ref _isRunning, value); }
    public int Done { get => _done; private set { if (Set(ref _done, value)) Changed(); } }
    public int Total { get => _total; private set => Set(ref _total, value); }
    public double Progress => _total == 0 ? 0 : 100.0 * _done / _total;

    public string StatusText => _isRunning
        ? $"Checking stations… {_done:N0} of {_total:N0} ({_online:N0} online, {_offline:N0} offline)"
        : _total == 0 ? "" : $"Checked {_done:N0} stations: {_online:N0} online, {_offline:N0} offline.";

    private void Changed()
    {
        OnPropertyChanged(nameof(Progress));
        OnPropertyChanged(nameof(StatusText));
    }

    /// <summary>Must be called on the UI thread; station results are applied on the UI thread.</summary>
    public async Task CheckAsync(IReadOnlyList<Station> stations)
    {
        Cancel();
        var cts = new CancellationTokenSource();
        _cts = cts;
        _online = _offline = 0;
        Total = stations.Count;
        Done = 0;
        IsRunning = true;
        Changed();

        using var gate = new SemaphoreSlim(10);
        try
        {
            var tasks = stations.Select(async station =>
            {
                await gate.WaitAsync(cts.Token);
                try
                {
                    bool ok = await ProbeAsync(station.StreamUrl, cts.Token);
                    if (cts.IsCancellationRequested) return;
                    station.IsOnline = ok;
                    station.LastChecked = DateTime.Now;
                    if (ok) _online++; else _offline++;
                    Done++;
                }
                finally
                {
                    gate.Release();
                }
            }).ToList();
            await Task.WhenAll(tasks);
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (ReferenceEquals(_cts, cts))
            {
                IsRunning = false;
                _cts = null;
            }
            Changed();
        }
    }

    public void Cancel() => _cts?.Cancel();

    private async Task<bool> ProbeAsync(string url, CancellationToken ct)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(10));
            var resolved = await StreamResolver.ResolveAsync(_http, url, cts.Token).ConfigureAwait(false);
            if (!Uri.TryCreate(resolved, UriKind.Absolute, out var uri) || (uri.Scheme != "http" && uri.Scheme != "https"))
                return false;

            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.TryAddWithoutValidation("Icy-MetaData", "0");
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return false;
            var mediaType = response.Content.Headers.ContentType?.MediaType?.ToLowerInvariant() ?? "";
            if (mediaType.StartsWith("text/html")) return false;

            await using var stream = await response.Content.ReadAsStreamAsync(cts.Token).ConfigureAwait(false);
            var buffer = new byte[512];
            int n = await stream.ReadAsync(buffer, cts.Token).ConfigureAwait(false);
            return n > 0;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return false;
        }
    }
}
