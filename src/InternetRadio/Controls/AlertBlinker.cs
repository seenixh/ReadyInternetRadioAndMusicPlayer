using System.Windows.Threading;

namespace InternetRadio.Controls;

/// <summary>
/// The weather alert light's blink: on and off twice a second while an alert hasn't been seen. A plain on-off blink,
/// like a warning lamp, so the radio's see-through window only redraws when the light changes.
/// </summary>
public sealed class AlertBlinker
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(500) };

    public AlertBlinker()
    {
        _timer.Tick += (_, _) =>
        {
            IsLit = !IsLit;
            Changed?.Invoke(IsLit);
        };
    }

    /// <summary>The light is in its on half of the blink (always, when it isn't blinking).</summary>
    public bool IsLit { get; private set; } = true;

    /// <summary>The light went on or off.</summary>
    public event Action<bool>? Changed;

    public bool IsBlinking => _timer.IsEnabled;

    /// <summary>Starts or stops blinking; stopped, the light stays on.</summary>
    public void Blink(bool on)
    {
        if (on == _timer.IsEnabled) return;
        if (on) _timer.Start();
        else _timer.Stop();
        if (IsLit) return;
        IsLit = true;
        Changed?.Invoke(true);
    }
}
