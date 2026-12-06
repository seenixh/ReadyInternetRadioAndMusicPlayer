using System.Net.Http;
using System.Text;

namespace InternetRadio.Services;

/// <summary>
/// Reads the current song title straight from a Shoutcast/Icecast stream's ICY metadata. LibVLC 3 doesn't pass
/// these titles on for many streams (HTTPS ones in particular), so the player asks the server itself now and then:
/// it connects, skips one block of audio (usually under two seconds' worth), reads the title and hangs up.
/// </summary>
internal static class IcyTitleReader
{
    /// <returns>
    /// <c>Supported</c> is false when the server doesn't send ICY titles at all; <c>Title</c> is the title, or null
    /// when the server sent an empty one.
    /// </returns>
    public static async Task<(bool Supported, string? Title)> ReadAsync(HttpClient http, string url, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("Icy-MetaData", "1");
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) return (false, null);

        string? metaHeader = null;
        if (response.Headers.TryGetValues("icy-metaint", out var values) ||
            response.Content.Headers.TryGetValues("icy-metaint", out values))
            metaHeader = values.FirstOrDefault();
        if (!int.TryParse(metaHeader, out int metaInt) || metaInt <= 0 || metaInt > 1_000_000) return (false, null);

        await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
        var buffer = new byte[16 * 255];
        int left = metaInt;
        while (left > 0)
        {
            int n = await stream.ReadAsync(buffer.AsMemory(0, Math.Min(left, buffer.Length)), timeout.Token).ConfigureAwait(false);
            if (n == 0) return (true, null);
            left -= n;
        }

        if (await stream.ReadAsync(buffer.AsMemory(0, 1), timeout.Token).ConfigureAwait(false) != 1) return (true, null);
        int length = buffer[0] * 16;
        if (length == 0) return (true, null);
        int read = 0;
        while (read < length)
        {
            int n = await stream.ReadAsync(buffer.AsMemory(read, length - read), timeout.Token).ConfigureAwait(false);
            if (n == 0) break;
            read += n;
        }
        return (true, ParseTitle(buffer.AsSpan(0, read)));
    }

    /// <summary>Pulls StreamTitle out of a block like <c>StreamTitle='Artist - Song';StreamUrl='';</c>.</summary>
    public static string? ParseTitle(ReadOnlySpan<byte> block)
    {
        string text;
        try
        {
            text = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(block);
        }
        catch (DecoderFallbackException)
        {
            text = Encoding.Latin1.GetString(block); // older servers send Latin-1
        }
        text = text.TrimEnd('\0');
        const string key = "StreamTitle='";
        int start = text.IndexOf(key, StringComparison.OrdinalIgnoreCase);
        if (start < 0) return null;
        start += key.Length;
        int end = text.IndexOf("';", start, StringComparison.Ordinal);
        if (end < 0) end = text.LastIndexOf('\'');
        if (end < start) end = text.Length;
        var title = text[start..end].Trim();
        return title.Length == 0 ? null : title;
    }
}
