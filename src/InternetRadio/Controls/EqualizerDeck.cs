using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using InternetRadio.Services;
using InternetRadio.Services.Visualizer;
using static InternetRadio.Controls.VuMeterDeck;

namespace InternetRadio.Controls;

/// <summary>
/// A 10-band graphic equalizer that sits on the radio's panel like the VU meters, after a rack EQ: an LED level meter,
/// a LEVEL knob, IN/OUT and LOW CUT keys, one fader per octave from 31 Hz to 16 kHz, and FBQ, RANGE, PRESET and FLAT
/// keys. Every control works: drag a fader or the knob (or scroll over it, or double-click it for 0 dB), click a key.
/// With FBQ on, the light in each fader follows how loud its band is, so the busiest bands stand out.
/// </summary>
public sealed class EqualizerDeck : FrameworkElement
{
    public const double DeckWidth = 600;
    public const double DeckHeight = 152;

    // ------------------------------------------------------------------ layout, in the deck's own units

    // The LED meter, in a dark window like the VU meters'
    private static readonly Rect MeterWindow = new(0, 0, 62, DeckHeight);
    private static readonly Rect MeterFace = new(6, 6, 50, DeckHeight - 12);
    private static readonly string[] MeterLabels = { "CLIP", "+6", "+3", "0", "−3", "−6", "−12", "−24" };
    // Peak level (dB of full scale) that lights each LED: the scale's 0 sits 9 dB below full scale, CLIP at full scale.
    private static readonly double[] MeterThresholds = { -0.05, -3, -6, -9, -12, -15, -21, -33 };
    private const double MeterTop = 18, MeterPitch = 15;
    private const double LedLeftX = 16, LedRightX = 46, MeterLabelX = 31;

    private static readonly Point KnobCenter = new(110, 42);
    private const double KnobRadius = 19;

    private static readonly Rect InKey = new(70, 96, 34, 24);
    private static readonly Rect LowCutKey = new(116, 96, 34, 24);
    private static readonly Rect FbqKey = new(520, 30, 34, 24);
    private static readonly Rect RangeKey = new(564, 30, 34, 24);
    private static readonly Rect PresetKey = new(520, 96, 34, 24);
    private static readonly Rect FlatKey = new(564, 96, 34, 24);

    private const double FaderLeft = 186, FaderRight = 514;
    private const double FaderPitch = (FaderRight - FaderLeft) / EqualizerState.BandCount;
    private const double SlotTop = 14, SlotBottom = 122;
    private const double TravelTop = 22, TravelBottom = 114;  // where a fader's center goes at +range and -range
    private const double CapWidth = 22, CapHeight = 13;
    private const double LabelRow = 135;

    private static readonly Color Green = Hex(0x46EE68);
    private static readonly Color Amber = Hex(0xFFB020);
    private static readonly Color Red = Hex(0xFF3B30);

    // How long the name of a new preset shows, then how long it takes to fade
    private static readonly TimeSpan CaptionHold = TimeSpan.FromSeconds(1.1);
    private static readonly TimeSpan CaptionFade = TimeSpan.FromSeconds(0.45);

    private enum Switch { None, In, LowCut, Fbq, Range, Preset, Flat }

    // ------------------------------------------------------------------ state

    private readonly VisualCollection _children;
    private readonly DrawingVisual _background = new();
    private readonly DrawingVisual _keys = new();
    private readonly DrawingVisual _controls = new();
    private readonly DrawingVisual _lights = new();
    private readonly DrawingVisual _meter = new();
    private readonly DrawingVisual _caption = new();

    private EqualizerState _state = new();
    private bool _subscribed;
    private string _plateKey = VuTheme.All[0].Key;
    private int _drawnRange = -1;
    private double _pixelsPerDip = 1;

    private Switch _pressed;
    private int _dragBand = -1;
    private double _dragOffset;
    private bool _dragKnob;
    private double _dragStartY;
    private float _dragStartLevel;

    // Metering
    private readonly float[] _samples = new float[2048 * 2];
    private long _lastFrames = -1;
    private readonly double[] _meterDb = { -100, -100 };
    private readonly double[] _clipUntil = new double[2];
    private int _drawnMeterMask = -1;
    private readonly SpectrumAnalysis _analysis = new();
    private readonly SpectrumBands _octaves = SpectrumBands.Octaves(EqualizerState.Frequencies);
    private readonly double[] _monoPower = new double[SpectrumAnalysis.Bins];
    private readonly float[] _bandLevel = new float[EqualizerState.BandCount];
    private readonly float[] _glow = new float[EqualizerState.BandCount];
    private string _drawnLights = "";

    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private double _lastDraw, _lastAudio = -10;
    private long _drawSlot = -1;
    private int _settleFrames;
    private bool _rendering;
    private IDisposable? _lease;
    private bool _isActive;

    // Stand-ins for screen readers and other accessibility tools: the knob, the keys and the faders (see DeckAccess)
    private readonly Grid _access = new() { IsHitTestVisible = false };
    private readonly Slider _levelKnob;
    private readonly ToggleButton _inKey, _lowCutKey, _fbqKey;
    private readonly Button _rangeKey, _presetKey;
    private readonly Slider[] _faders = new Slider[EqualizerState.BandCount];
    private bool _syncing;

    public EqualizerDeck()
    {
        _children = new VisualCollection(this);
        foreach (var v in new[] { _background, _keys, _controls, _lights, _meter, _caption }) _children.Add(v);
        _background.CacheMode = new BitmapCache { SnapsToDevicePixels = true };

        // In the order they're read: the knob, the keys under it, the faders, then the keys on the right
        var knob = new Rect(KnobCenter.X - KnobRadius - 5, KnobCenter.Y - KnobRadius - 5, 2 * KnobRadius + 10, 2 * KnobRadius + 10);
        _levelKnob = DeckAccess.SliderStandIn(knob, "Level", v => { if (!_syncing) _state.Level = (float)v; });
        _levelKnob.Minimum = EqualizerState.MinLevel;
        _levelKnob.Maximum = EqualizerState.MaxLevel;
        _levelKnob.SmallChange = 1;
        _levelKnob.LargeChange = 3;
        AutomationProperties.SetHelpText(_levelKnob, "The level of the sound coming out of the equalizer, in dB");
        _inKey = DeckAccess.ToggleStandIn(InKey, "Equalizer in", "I", on => { if (!_syncing) _state.On = on; });
        AutomationProperties.SetHelpText(_inKey, "On, the sound goes through the equalizer; off, it passes by untouched");
        _lowCutKey = DeckAccess.ToggleStandIn(LowCutKey, "Low cut", null, on => { if (!_syncing) _state.LowCut = on; });
        AutomationProperties.SetHelpText(_lowCutKey, "Takes away rumble and boom below 75 Hz");
        _access.Children.Add(_levelKnob);
        _access.Children.Add(_inKey);
        _access.Children.Add(_lowCutKey);
        for (int i = 0; i < _faders.Length; i++)
        {
            int band = i;
            var slot = new Rect(FaderX(i) - FaderPitch / 2, SlotTop - 6, FaderPitch, SlotBottom - SlotTop + 12);
            _faders[i] = DeckAccess.SliderStandIn(slot, EqualizerState.FrequencyName(i), v =>
            {
                // Only a real change: setting a band marks the faders as Custom and switches the equalizer in
                if (!_syncing && Math.Abs(v - _state.GetBand(band)) > 0.001) _state.SetBand(band, (float)v);
            });
            AutomationProperties.SetHelpText(_faders[i], $"Boosts or cuts the sound around {EqualizerState.FrequencyName(i)}, in dB");
            _access.Children.Add(_faders[i]);
        }
        _fbqKey = DeckAccess.ToggleStandIn(FbqKey, "FBQ", null, on => { if (!_syncing) _state.Fbq = on; });
        AutomationProperties.SetHelpText(_fbqKey, "Lights the faders to show which bands are loudest");
        _rangeKey = DeckAccess.StandIn(RangeKey, "Range", null, () => Press(Switch.Range));
        AutomationProperties.SetHelpText(_rangeKey, "Switches the faders between ±12 dB and ±6 dB");
        _presetKey = DeckAccess.StandIn(PresetKey, "Next preset", "Q", () => Press(Switch.Preset));
        var flatKey = DeckAccess.StandIn(FlatKey, "Flat", null, () => Press(Switch.Flat));
        AutomationProperties.SetHelpText(flatKey, "Every fader and the level to 0 dB");
        _access.Children.Add(_fbqKey);
        _access.Children.Add(_rangeKey);
        _access.Children.Add(_presetKey);
        _access.Children.Add(flatKey);
        _children.Add(_access);

        Loaded += (_, _) =>
        {
            Subscribe(true);
            PanelFinish.Changed -= OnFinishChanged;
            PanelFinish.Changed += OnFinishChanged;
            // The keys take the radio's text color when it's chosen for them
            RadioText.KeyInkChanged -= OnFinishChanged;
            RadioText.KeyInkChanged += OnFinishChanged;
            RenderAll();
            UpdateRunning();
        };
        Unloaded += (_, _) =>
        {
            Subscribe(false);
            PanelFinish.Changed -= OnFinishChanged;
            RadioText.KeyInkChanged -= OnFinishChanged;
            UpdateRunning();
        };
        IsVisibleChanged += (_, _) => UpdateRunning();
        RenderAll();
    }

    private void OnFinishChanged(object? sender, EventArgs e) => RenderAll();

    /// <summary>Someone pressed PRESET: the host loads the next preset into <see cref="State"/>.</summary>
    public event EventHandler? PresetClicked;

    /// <summary>The IN/OUT key, from the keyboard.</summary>
    public void ToggleIn() => Press(Switch.In);

    /// <summary>The PRESET key, from the keyboard: the next preset comes up, and its name shows over the faders.</summary>
    public void NextPreset() => Press(Switch.Preset);

    /// <summary>How much the volume setting has scaled the sound being measured; the meter divides it back out.</summary>
    public Func<double>? GainSource { get; set; }

    /// <summary>The equalizer settings the controls show and change.</summary>
    public EqualizerState State
    {
        get => _state;
        set
        {
            if (ReferenceEquals(value, _state)) return;
            bool was = _subscribed;
            Subscribe(false);
            _state = value;
            if (was) Subscribe(true);
            RenderAll();
        }
    }

    /// <summary>The VU meter look whose metal the keys sit on (silver, black or violet).</summary>
    public string PlateKey
    {
        get => _plateKey;
        set
        {
            value = VuTheme.Find(value).Key;
            if (value == _plateKey) return;
            _plateKey = value;
            RenderAll();
        }
    }

    /// <summary>The radio is playing: the meter follows the sound. Otherwise it falls away.</summary>
    public bool IsActive
    {
        get => _isActive;
        set
        {
            if (value == _isActive) return;
            _isActive = value;
            UpdateRunning();
        }
    }

    private void Subscribe(bool on)
    {
        if (on == _subscribed) return;
        _subscribed = on;
        if (on) _state.Changed += OnStateChanged;
        else _state.Changed -= OnStateChanged;
    }

    private void OnStateChanged(object? sender, EqualizerChange change)
    {
        if (_state.Range != _drawnRange) RenderAll();
        else
        {
            DrawKeys();
            DrawControls();
            DrawLights(force: true);
        }
        SyncAccess();
        UpdateRunning();
    }

    // ------------------------------------------------------------------ element plumbing

    protected override int VisualChildrenCount => _children.Count;
    protected override Visual GetVisualChild(int index) => _children[index];

    protected override Size MeasureOverride(Size availableSize)
    {
        _access.Measure(new Size(DeckWidth, DeckHeight));
        return new(DeckWidth, DeckHeight);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        _access.Arrange(new Rect(0, 0, DeckWidth, DeckHeight));
        return new(DeckWidth, DeckHeight);
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new DeckAccess.GroupPeer(this, "Equalizer");

    /// <summary>Brings the stand-ins up to date, so accessibility tools read what the keys, faders and knob show.</summary>
    private void SyncAccess()
    {
        _syncing = true;
        try
        {
            _inKey.IsChecked = _state.On;
            _lowCutKey.IsChecked = _state.LowCut;
            _fbqKey.IsChecked = _state.Fbq;
            AutomationProperties.SetItemStatus(_rangeKey, $"±{_state.Range} dB");
            AutomationProperties.SetItemStatus(_presetKey, _state.On ? $"Now {_state.PresetName}" : "Out");
            AutomationProperties.SetHelpText(_presetKey, $"Loads the next preset (now {_state.PresetName})");
            // Rounded as shown: a float's -7.2 would otherwise read as -7.19999980926514
            _levelKnob.Value = Math.Round(_state.Level, 1);
            AutomationProperties.SetItemStatus(_levelKnob, Db(_state.Level));
            int range = _state.Range;
            for (int i = 0; i < _faders.Length; i++)
            {
                var fader = _faders[i];
                fader.Minimum = -range;
                fader.Maximum = range;
                fader.SmallChange = range == 12 ? 1 : 0.5;
                fader.LargeChange = range / 4.0;
                fader.Value = Math.Round(_state.GetBand(i), 1);
                AutomationProperties.SetItemStatus(fader, Db(_state.GetBand(i)));
            }
        }
        finally
        {
            _syncing = false;
        }
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        RenderAll();
    }

    // ------------------------------------------------------------------ mouse

    private static double FaderX(int band) => FaderLeft + (band + 0.5) * FaderPitch;
    private const double TravelMid = (TravelTop + TravelBottom) / 2;
    private const double TravelHalf = (TravelBottom - TravelTop) / 2;
    private double YFor(float db) => TravelMid - db / _state.Range * TravelHalf;
    private float DbFor(double y) => (float)((TravelMid - y) / TravelHalf * _state.Range);
    private static Rect CapRect(double x, double y) => new(x - CapWidth / 2, y - CapHeight / 2, CapWidth, CapHeight);

    private static int FaderAt(Point p)
    {
        if (p.X < FaderLeft || p.X >= FaderRight || p.Y < SlotTop - 8 || p.Y > SlotBottom + 6) return -1;
        return (int)((p.X - FaderLeft) / FaderPitch);
    }

    private static bool OnKnob(Point p) => (p - KnobCenter).Length <= KnobRadius + 5;

    private static Switch KeyAt(Point p)
    {
        foreach (var (key, r) in Keys)
            if (Inflated(r, 4).Contains(p)) return key;
        return Switch.None;
    }

    private static readonly (Switch Key, Rect Rect)[] Keys =
    {
        (Switch.In, InKey), (Switch.LowCut, LowCutKey), (Switch.Fbq, FbqKey),
        (Switch.Range, RangeKey), (Switch.Preset, PresetKey), (Switch.Flat, FlatKey),
    };

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        var p = e.GetPosition(this);
        var key = KeyAt(p);
        int band = FaderAt(p);
        if (key != Switch.None)
        {
            _pressed = key;
            CaptureMouse();
            Press(key);
            DrawKeys();
            e.Handled = true;
        }
        else if (band >= 0)
        {
            if (e.ClickCount == 2) _state.SetBand(band, 0);
            else
            {
                double capY = YFor(_state.GetBand(band));
                // Grab the cap where it is; a click elsewhere on the slot brings the cap there.
                _dragOffset = Inflated(CapRect(FaderX(band), capY), 3).Contains(p) ? p.Y - capY : 0;
                _dragBand = band;
                CaptureMouse();
                MoveFader(p.Y);
            }
            e.Handled = true;
        }
        else if (OnKnob(p))
        {
            if (e.ClickCount == 2) _state.Level = 0;
            else
            {
                _dragKnob = true;
                _dragStartY = p.Y;
                _dragStartLevel = _state.Level;
                CaptureMouse();
                DrawControls();
            }
            e.Handled = true;
        }
        base.OnMouseLeftButtonDown(e);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var p = e.GetPosition(this);
        if (_dragBand >= 0)
        {
            MoveFader(p.Y);
            return;
        }
        if (_dragKnob)
        {
            // 120 pixels of travel turns the knob end to end
            _state.Level = _dragStartLevel + (float)((_dragStartY - p.Y) * (EqualizerState.MaxLevel - EqualizerState.MinLevel) / 120);
            return;
        }
        var key = KeyAt(p);
        int band = FaderAt(p);
        string? tip = key switch
        {
            Switch.In => _state.On ? "The equalizer is in: click to take it out" : "The equalizer is out: click to put it in",
            Switch.LowCut => _state.LowCut ? "Low cut is on (below 75 Hz): click to turn it off" : "Low cut: take away rumble and boom below 75 Hz",
            Switch.Fbq => _state.Fbq ? "FBQ is on: the lights in the faders show the loudest bands. Click to turn it off"
                : "FBQ: light the faders to show which bands are loudest",
            Switch.Range => _state.Range == 12 ? "Faders reach ±12 dB: click for ±6 dB, for finer changes" : "Faders reach ±6 dB: click for ±12 dB",
            Switch.Preset => $"Next preset (now {_state.PresetName})",
            Switch.Flat => "Every fader and the level to 0 dB",
            _ when band >= 0 => $"{EqualizerState.FrequencyName(band)}: {Db(_state.GetBand(band))} · drag, scroll, or double-click for 0 dB",
            _ when OnKnob(p) => $"Level: {Db(_state.Level)} · drag up or down, scroll, or double-click for 0 dB",
            _ when MeterWindow.Contains(p) => "Level of the sound coming out of the equalizer (before the volume control)",
            _ => null,
        };
        bool control = key != Switch.None || band >= 0 || OnKnob(p);
        Cursor = control ? (band >= 0 || OnKnob(p) ? Cursors.SizeNS : Cursors.Hand) : null;
        if (!Equals(ToolTip, tip)) ToolTip = tip;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (IsMouseCaptured) ReleaseMouseCapture();
        EndDrag();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        EndDrag();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (!IsMouseCaptured) Cursor = null;
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        var p = e.GetPosition(this);
        int band = FaderAt(p);
        int notches = Math.Sign(e.Delta);
        if (band >= 0)
        {
            float step = _state.Range == 12 ? 1f : 0.5f;
            _state.SetBand(band, (float)(Math.Round(_state.GetBand(band) / step) * step + notches * step));
            e.Handled = true;
        }
        else if (OnKnob(p))
        {
            _state.Level = (float)Math.Round(_state.Level) + notches;
            e.Handled = true;
        }
        base.OnMouseWheel(e);
    }

    private void MoveFader(double y)
    {
        float db = DbFor(y - _dragOffset);
        if (Math.Abs(db) < _state.Range * 0.03f) db = 0; // a little detent at 0 dB
        _state.SetBand(_dragBand, db);
        DrawControls();
    }

    private void EndDrag()
    {
        bool redraw = _dragBand >= 0 || _dragKnob || _pressed != Switch.None;
        _dragBand = -1;
        _dragKnob = false;
        _pressed = Switch.None;
        if (!redraw) return;
        DrawKeys();
        DrawControls();
    }

    private void Press(Switch key)
    {
        switch (key)
        {
            case Switch.In: _state.On = !_state.On; break;
            case Switch.LowCut: _state.LowCut = !_state.LowCut; break;
            case Switch.Fbq: _state.Fbq = !_state.Fbq; break;
            case Switch.Range:
                _state.Range = _state.Range == 12 ? 6 : 12;
                ShowCaption("RANGE", $"±{_state.Range} dB");
                break;
            case Switch.Preset:
                PresetClicked?.Invoke(this, EventArgs.Empty);
                ShowCaption("PRESET", _state.PresetName);
                break;
            case Switch.Flat:
                _state.Flat();
                ShowCaption("FLAT", "0 dB");
                break;
        }
    }

    private static string Db(float db) => db == 0 ? "0 dB" : $"{(db > 0 ? "+" : "−")}{Math.Abs(db).ToString("0.#", CultureInfo.CurrentCulture)} dB";

    // ------------------------------------------------------------------ running

    private void UpdateRunning()
    {
        bool shown = IsLoaded && IsVisible;
        bool listen = shown && _isActive;
        if (listen && _lease == null)
        {
            _lease = AudioTap.Shared.Acquire();
        }
        else if (!listen && _lease != null)
        {
            var lease = _lease;
            _lease = null;
            Task.Run(lease.Dispose); // stopping the capture can take a moment
        }

        if (shown && !_rendering)
        {
            _rendering = true;
            _settleFrames = 0;
            _lastDraw = _clock.Elapsed.TotalSeconds;
            CompositionTarget.Rendering += OnFrame;
        }
        else if (!shown) StopRendering();
    }

    private void StopRendering()
    {
        if (!_rendering) return;
        _rendering = false;
        CompositionTarget.Rendering -= OnFrame;
    }

    private bool LightsFollowSound => _state.On && _state.Fbq;

    private void OnFrame(object? sender, EventArgs e)
    {
        // Draw 30 times a second, on the same frames as the VU meters and the spectrum analyzer.
        if (!DrawClock.Tick(e, ref _drawSlot)) return;
        double now = _clock.Elapsed.TotalSeconds;
        double dt = Math.Clamp(now - _lastDraw, 0, 0.1);
        _lastDraw = now;

        double gain = GainSource?.Invoke() ?? 1;
        bool listening = _lease != null && _isActive && gain > 1e-6;
        var peak = new double[] { -100, -100 };
        if (listening && ReadPeaks(gain, peak)) _lastAudio = now;
        bool sound = listening && now - _lastAudio < 0.25;

        for (int ch = 0; ch < 2; ch++)
        {
            double target = sound ? peak[ch] : -100;
            _meterDb[ch] = target >= _meterDb[ch] ? target : Math.Max(target, _meterDb[ch] - 26 * dt);
            if (target >= MeterThresholds[0]) _clipUntil[ch] = now + 1.0;
        }
        DrawMeter(now);

        if (LightsFollowSound)
        {
            bool fresh = sound && _analysis.Update(AudioTap.Shared, gain);
            if (fresh)
            {
                var l = _analysis.Left;
                var r = _analysis.Right;
                for (int k = 0; k < _monoPower.Length; k++) _monoPower[k] = 0.5 * (l[k] + r[k]);
                _octaves.Measure(_monoPower, _bandLevel);
            }
            else if (!sound) Array.Clear(_bandLevel);
            float loudest = _bandLevel.Max();
            for (int i = 0; i < _glow.Length; i++)
            {
                // The loudest band lights fully; the rest by how loud they are
                float target = _bandLevel[i] >= loudest && loudest > 0.3f ? 1 : Math.Clamp((_bandLevel[i] - 0.28f) / 0.6f, 0, 1);
                _glow[i] = target > _glow[i] ? _glow[i] + (target - _glow[i]) * 0.6f : Math.Max(target, _glow[i] - (float)(2.5 * dt));
            }
            DrawLights(force: false);
        }

        bool quiet = _meterDb[0] < -60 && _meterDb[1] < -60 && now > _clipUntil[0] && now > _clipUntil[1]
                     && (!LightsFollowSound || _glow.All(g => g < 0.01f));
        if (!_isActive && quiet)
        {
            if (++_settleFrames > 3) StopRendering();
        }
        else _settleFrames = 0;
    }

    /// <summary>The highest sample in each channel since the last frame, in dB of full scale, with the volume divided out.</summary>
    private bool ReadPeaks(double gain, double[] peakDb)
    {
        int frames = _samples.Length / 2;
        long total = AudioTap.Shared.ReadLatest(_samples, frames);
        long fresh = _lastFrames < 0 ? frames : total - _lastFrames;
        _lastFrames = total;
        if (fresh <= 0) return false;
        int n = (int)Math.Min(fresh, frames);
        float left = 0, right = 0;
        for (int i = (frames - n) * 2; i < _samples.Length; i += 2)
        {
            left = Math.Max(left, Math.Abs(_samples[i]));
            right = Math.Max(right, Math.Abs(_samples[i + 1]));
        }
        peakDb[0] = 20 * Math.Log10(left / gain + 1e-9);
        peakDb[1] = 20 * Math.Log10(right / gain + 1e-9);
        return true;
    }

    // ------------------------------------------------------------------ drawing

    private PlateColors Plate => PlateFor(VuTheme.Find(_plateKey).Plate);

    private void RenderAll()
    {
        _pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        _drawnRange = _state.Range;
        using (var dc = _background.RenderOpen()) DrawBackground(dc, Plate);
        DrawKeys();
        DrawControls();
        DrawLights(force: true);
        _drawnMeterMask = -1;
        DrawMeter(_clock.Elapsed.TotalSeconds);
        SyncAccess();
    }

    private void DrawBackground(DrawingContext dc, PlateColors plate)
    {
        var label = Brush(plate.Label);

        // LED meter window
        dc.DrawRoundedRectangle(Vertical(Hex(0x2C2C2F), Hex(0x0C0C0E)), Pen(Color.FromArgb(0xB0, 0, 0, 0), 1), MeterWindow, WindowRadius, WindowRadius);
        dc.DrawRoundedRectangle(null, Pen(Color.FromArgb(0x16, 255, 255, 255), 1), Inflated(MeterWindow, -1.5), 7, 7);
        dc.DrawRoundedRectangle(Vertical(Hex(0x101012), Hex(0x060607)), null, MeterFace, 4, 4);
        var meterInk = Brush(Hex(0x8C8C93));
        for (int k = 0; k < MeterLabels.Length; k++)
        {
            double y = MeterTop + k * MeterPitch;
            DrawCentered(dc, Text(MeterLabels[k], 6.5, meterInk, FontWeights.Bold), new Point(MeterLabelX, y));
            for (int ch = 0; ch < 2; ch++) DrawLed(dc, MeterLed(ch, k), LedColor(k), 0);
        }
        double channelRow = MeterTop + MeterLabels.Length * MeterPitch + 2;
        DrawCentered(dc, Text("L", 7, meterInk, FontWeights.Bold), new Point(LedLeftX, channelRow));
        DrawCentered(dc, Text("R", 7, meterInk, FontWeights.Bold), new Point(LedRightX, channelRow));

        // LEVEL knob: its scale, skirt and cap (the pointer moves, so it's drawn with the faders)
        foreach (int db in new[] { -12, -9, -6, -3, 0, 3, 6 })
        {
            bool major = db % 6 == 0;
            double a = KnobAngle(db);
            dc.DrawLine(Pen(plate.Label, major ? 1.3 : 0.9), OnCircle(KnobCenter, KnobRadius + 3, a), OnCircle(KnobCenter, KnobRadius + (major ? 7 : 5), a));
        }
        DrawCentered(dc, Text("−12", 7.5, label, FontWeights.Bold), OnCircle(KnobCenter, KnobRadius + 14, KnobAngle(-12)) + new Vector(-2, 0));
        DrawCentered(dc, Text("0", 7.5, label, FontWeights.Bold), OnCircle(KnobCenter, KnobRadius + 12, KnobAngle(0)));
        DrawCentered(dc, Text("+6", 7.5, label, FontWeights.Bold), OnCircle(KnobCenter, KnobRadius + 13, KnobAngle(6)) + new Vector(1, 0));
        DrawCentered(dc, Text("LEVEL", 7.5, label, FontWeights.Bold), new Point(KnobCenter.X, KnobCenter.Y + KnobRadius + 12));
        DrawKnob(dc);

        // Key names, engraved under the keys
        DrawCentered(dc, Text("IN / OUT", 7.5, label, FontWeights.Bold), new Point(Center(InKey).X, InKey.Bottom + 9));
        DrawCentered(dc, Text("LOW CUT", 7.5, label, FontWeights.Bold), new Point(Center(LowCutKey).X, LowCutKey.Bottom + 9));
        DrawCentered(dc, Text("FBQ", 7.5, label, FontWeights.Bold), new Point(Center(FbqKey).X, FbqKey.Bottom + 9));
        DrawCentered(dc, Text("RANGE", 7.5, label, FontWeights.Bold), new Point(Center(RangeKey).X, RangeKey.Bottom + 9));
        DrawCentered(dc, Text("PRESET", 7.5, label, FontWeights.Bold), new Point(Center(PresetKey).X, PresetKey.Bottom + 9));
        DrawCentered(dc, Text("FLAT", 7.5, label, FontWeights.Bold), new Point(Center(FlatKey).X, FlatKey.Bottom + 9));
        // "EQ MODE" over FBQ and RANGE, with a bracket
        var mode = Text("EQ MODE", 7.5, label, FontWeights.Bold);
        double modeX = (FbqKey.Left + RangeKey.Right) / 2, modeY = FbqKey.Top - 12;
        DrawCentered(dc, mode, new Point(modeX, modeY));
        var bracket = Pen(WithAlpha(plate.Label, 0xA0), 1);
        dc.DrawLine(bracket, new Point(FbqKey.Left + 2, modeY + 0.5), new Point(modeX - mode.Width / 2 - 4, modeY + 0.5));
        dc.DrawLine(bracket, new Point(modeX + mode.Width / 2 + 4, modeY + 0.5), new Point(RangeKey.Right - 2, modeY + 0.5));
        dc.DrawLine(bracket, new Point(FbqKey.Left + 2.5, modeY), new Point(FbqKey.Left + 2.5, modeY + 5));
        dc.DrawLine(bracket, new Point(RangeKey.Right - 2.5, modeY), new Point(RangeKey.Right - 2.5, modeY + 5));

        // Fader slots, the dB scale across them, and the band names underneath
        int range = _state.Range;
        var scale = new[] { range, range / 2, 0, -range / 2, -range };
        for (int s = 0; s < scale.Length; s++)
        {
            double y = Math.Round(YFor(scale[s])) + 0.5;
            bool zero = scale[s] == 0;
            var tick = Pen(WithAlpha(plate.Label, zero ? (byte)0xE0 : (byte)0x90), zero ? 1.2 : 1);
            for (int i = 0; i < EqualizerState.BandCount; i++)
            {
                double x = FaderX(i);
                dc.DrawLine(tick, new Point(x - 12, y), new Point(x - 4, y));
                dc.DrawLine(tick, new Point(x + 4, y), new Point(x + 12, y));
            }
            string text = scale[s] > 0 ? $"+{scale[s]}" : scale[s] < 0 ? $"−{-scale[s]}" : "0";
            var t = Text(text, 7.5, label, FontWeights.Bold);
            dc.DrawText(t, new Point(FaderLeft - 3 - t.Width, y - t.Baseline * 0.65));
        }
        var groove = Vertical(Color.FromArgb(0xE0, 0, 0, 0), Color.FromArgb(0xB0, 0, 0, 0));
        var lip = Pen(Color.FromArgb(plate.Light ? (byte)0xD0 : (byte)0x22, 255, 255, 255), 1);
        for (int i = 0; i < EqualizerState.BandCount; i++)
        {
            double x = FaderX(i);
            var slot = new Rect(x - 2, SlotTop, 4, SlotBottom - SlotTop);
            dc.DrawRoundedRectangle(groove, null, slot, 2, 2);
            dc.DrawLine(lip, new Point(x - 1.5, SlotBottom + 0.5), new Point(x + 1.5, SlotBottom + 0.5));
            DrawCentered(dc, Text(EqualizerState.Labels[i], 7.5, label, FontWeights.Bold), new Point(x, LabelRow));
        }
        var hz = Text("Hz", 7.5, label, FontWeights.Bold);
        dc.DrawText(hz, new Point(FaderLeft - 3 - hz.Width, LabelRow - hz.Baseline * 0.65));
    }

    private void DrawKnob(DrawingContext dc)
    {
        // Skirt: black with a knurled edge
        dc.DrawEllipse(Frozen(new RadialGradientBrush(Hex(0x34343A), Hex(0x0C0C0E)) { GradientOrigin = new Point(0.4, 0.3) }),
            Pen(Color.FromArgb(0xC0, 0, 0, 0), 1), KnobCenter, KnobRadius, KnobRadius);
        var knurl = Pen(Color.FromArgb(0x22, 255, 255, 255), 0.8);
        for (int k = 0; k < 48; k++)
        {
            double a = k * 7.5;
            dc.DrawLine(knurl, OnCircle(KnobCenter, KnobRadius - 3.5, a), OnCircle(KnobCenter, KnobRadius - 0.8, a));
        }
        // Cap: spun aluminum
        double cap = KnobRadius - 5;
        dc.DrawEllipse(Frozen(new LinearGradientBrush(Hex(0xF6F6F6), Hex(0x8A8A90), 50)), Pen(Color.FromArgb(0x80, 0, 0, 0), 0.8), KnobCenter, cap, cap);
        var ring = Pen(Color.FromArgb(0x16, 0, 0, 0), 0.6);
        for (double r = 3; r < cap - 1; r += 2.2) dc.DrawEllipse(null, ring, KnobCenter, r, r);
        dc.DrawEllipse(Frozen(new RadialGradientBrush(Color.FromArgb(0x70, 255, 255, 255), Color.FromArgb(0, 255, 255, 255))
        {
            Center = new Point(0.35, 0.3), GradientOrigin = new Point(0.35, 0.3), RadiusX = 0.5, RadiusY = 0.5,
        }), null, KnobCenter, cap, cap);
    }

    private void DrawKeys()
    {
        using var dc = _keys.RenderOpen();
        foreach (var (key, r) in Keys) DrawKey(dc, r, _pressed == key);

        DrawLamp(dc, KeyMiddle(Switch.In), Green, _state.On);
        DrawLamp(dc, KeyMiddle(Switch.LowCut), Amber, _state.LowCut);
        DrawLamp(dc, KeyMiddle(Switch.Fbq), Red, _state.Fbq);

        var ink = Brush(KeyInk);
        DrawCentered(dc, Text($"±{_state.Range}", 8, ink, FontWeights.Bold), KeyMiddle(Switch.Range));
        DrawCentered(dc, Text("0 dB", 7.5, ink, FontWeights.Bold), KeyMiddle(Switch.Flat));
        // PRESET: a "next" arrow
        var c = KeyMiddle(Switch.Preset);
        var arrow = new StreamGeometry();
        using (var ctx = arrow.Open())
        {
            ctx.BeginFigure(new Point(c.X - 4, c.Y - 4.5), true, true);
            ctx.LineTo(new Point(c.X + 3, c.Y), false, false);
            ctx.LineTo(new Point(c.X - 4, c.Y + 4.5), false, false);
        }
        arrow.Freeze();
        dc.DrawGeometry(ink, null, arrow);
        dc.DrawRectangle(ink, null, new Rect(c.X + 3.5, c.Y - 4.5, 1.6, 9));
    }

    private Point KeyMiddle(Switch key)
    {
        var r = Keys.First(k => k.Key == key).Rect;
        return new Point(r.X + r.Width / 2, r.Y + r.Height / 2 + (_pressed == key ? 1 : 0));
    }

    private static void DrawKey(DrawingContext dc, Rect r, bool pressed)
    {
        if (pressed)
        {
            DrawButtonDown(dc, r);
            return;
        }
        dc.DrawRoundedRectangle(Brush(Color.FromArgb(0x40, 0, 0, 0)), null, new Rect(r.X + 0.5, r.Y + 2, r.Width - 1, r.Height), 4, 4);
        DrawButton(dc, r);
    }

    /// <summary>A round indicator lamp, lit or dark, in the middle of a key.</summary>
    private static void DrawLamp(DrawingContext dc, Point at, Color color, bool lit)
    {
        const double radius = 3.2;
        if (lit)
        {
            dc.DrawEllipse(Frozen(new RadialGradientBrush(WithAlpha(color, 0x80), WithAlpha(color, 0))), null, at, radius * 3.2, radius * 3.2);
            dc.DrawEllipse(Frozen(new RadialGradientBrush
            {
                GradientOrigin = new Point(0.4, 0.35),
                GradientStops = { new GradientStop(Mix(color, Colors.White, 0.6), 0), new GradientStop(color, 0.7), new GradientStop(Mix(color, Colors.Black, 0.2), 1) },
            }), null, at, radius, radius);
        }
        else
        {
            dc.DrawEllipse(Frozen(new RadialGradientBrush(Mix(color, Colors.Black, 0.62), Mix(color, Colors.Black, 0.82)) { GradientOrigin = new Point(0.4, 0.35) }),
                Pen(Color.FromArgb(0x80, 0, 0, 0), 0.6), at, radius, radius);
        }
    }

    private void DrawControls()
    {
        using var dc = _controls.RenderOpen();

        // Knob pointer: a dark line on the cap and a white mark on the skirt
        double a = KnobAngle(_state.Level);
        dc.DrawLine(Pen(Hex(0x1C1C20), 2), OnCircle(KnobCenter, 3, a), OnCircle(KnobCenter, KnobRadius - 6.5, a));
        dc.DrawLine(Pen(Color.FromArgb(0xE8, 255, 255, 255), 1.6), OnCircle(KnobCenter, KnobRadius - 4, a), OnCircle(KnobCenter, KnobRadius - 1, a));

        var body = Vertical(Hex(0x4C4C52), Hex(0x151518));
        var edge = Pen(Color.FromArgb(0xD0, 0, 0, 0), 1);
        var grip = Pen(Color.FromArgb(0x26, 255, 255, 255), 1);
        var shadow = Brush(Color.FromArgb(0x50, 0, 0, 0));
        for (int i = 0; i < EqualizerState.BandCount; i++)
        {
            var cap = CapRect(FaderX(i), Math.Round(YFor(_state.GetBand(i))));
            dc.DrawRoundedRectangle(shadow, null, new Rect(cap.X + 1, cap.Y + 2, cap.Width, cap.Height), 2.5, 2.5);
            dc.DrawRoundedRectangle(body, edge, cap, 2.5, 2.5);
            dc.DrawLine(grip, new Point(cap.X + 3, cap.Y + 1.5), new Point(cap.Right - 3, cap.Y + 1.5));
            dc.DrawLine(grip, new Point(cap.X + 3, cap.Bottom - 2.5), new Point(cap.Right - 3, cap.Bottom - 2.5));
        }

        // While dragging, the value beside the control
        if (_dragBand >= 0)
        {
            double x = FaderX(_dragBand), y = Math.Round(YFor(_state.GetBand(_dragBand)));
            DrawTag(dc, Db(_state.GetBand(_dragBand)), new Point(x, y), toLeft: _dragBand >= EqualizerState.BandCount - 2);
        }
        else if (_dragKnob) DrawTag(dc, Db(_state.Level), new Point(KnobCenter.X + 6, KnobCenter.Y - KnobRadius - 4), toLeft: false);
    }

    private void DrawTag(DrawingContext dc, string text, Point at, bool toLeft)
    {
        var t = Text(text, 9, Brushes.White, FontWeights.SemiBold);
        double w = t.Width + 10, h = 15;
        double x = toLeft ? at.X - CapWidth / 2 - 4 - w : at.X + CapWidth / 2 + 4;
        var box = new Rect(x, at.Y - h / 2, w, h);
        dc.DrawRoundedRectangle(Brush(Color.FromArgb(0xE0, 0x0A, 0x0A, 0x0C)), Pen(Color.FromArgb(0x50, 255, 255, 255), 1), box, 3, 3);
        dc.DrawText(t, new Point(box.X + 5, box.Y + (h - t.Height) / 2));
    }

    /// <summary>The light along the middle of each fader cap: steady while the equalizer is in, or following its band with FBQ.</summary>
    private void DrawLights(bool force)
    {
        bool follow = LightsFollowSound;
        var levels = new int[EqualizerState.BandCount];
        for (int i = 0; i < levels.Length; i++) levels[i] = !_state.On ? 0 : follow ? (int)Math.Round(_glow[i] * 16) : 16;
        string key = string.Join(",", levels) + "|" + string.Join(",", Enumerable.Range(0, levels.Length).Select(i => Math.Round(YFor(_state.GetBand(i)))));
        if (!force && key == _drawnLights) return;
        _drawnLights = key;

        using var dc = _lights.RenderOpen();
        var dark = Hex(0x2A2A2E);
        for (int i = 0; i < levels.Length; i++)
        {
            double x = FaderX(i), y = Math.Round(YFor(_state.GetBand(i)));
            var line = new Rect(x - CapWidth / 2 + 3, y - 1.2, CapWidth - 6, 2.4);
            double b = levels[i] / 16.0;
            if (b > 0)
            {
                dc.DrawRoundedRectangle(Brush(WithAlpha(Green, (byte)(0x55 * b))), null, Inflated(line, 2.5), 2.5, 2.5);
            }
            dc.DrawRoundedRectangle(Brush(Mix(dark, Mix(Green, Colors.White, 0.25), b)), null, line, 1, 1);
        }
    }

    private static Rect MeterLed(int channel, int row)
    {
        double x = channel == 0 ? LedLeftX : LedRightX, y = MeterTop + row * MeterPitch;
        return new Rect(x - 4.5, y - 2.5, 9, 5);
    }

    private static Color LedColor(int row) => row == 0 ? Red : row <= 2 ? Amber : Green;

    private static void DrawLed(DrawingContext dc, Rect r, Color color, double lit)
    {
        if (lit > 0)
        {
            dc.DrawRoundedRectangle(Brush(WithAlpha(color, 0x50)), null, Inflated(r, 2), 3, 3);
            dc.DrawRoundedRectangle(Vertical(Mix(color, Colors.White, 0.35), color), null, r, 1, 1);
        }
        else
        {
            dc.DrawRoundedRectangle(Brush(Mix(color, Colors.Black, 0.78)), null, r, 1, 1);
        }
    }

    private void DrawMeter(double now)
    {
        int mask = 0;
        for (int ch = 0; ch < 2; ch++)
        {
            for (int k = 0; k < MeterThresholds.Length; k++)
            {
                bool lit = k == 0 ? now < _clipUntil[ch] : _meterDb[ch] >= MeterThresholds[k];
                if (lit) mask |= 1 << (ch * 8 + k);
            }
        }
        if (mask == _drawnMeterMask) return;
        _drawnMeterMask = mask;
        using var dc = _meter.RenderOpen();
        for (int ch = 0; ch < 2; ch++)
            for (int k = 0; k < MeterThresholds.Length; k++)
                if ((mask & (1 << (ch * 8 + k))) != 0) DrawLed(dc, MeterLed(ch, k), LedColor(k), 1);
    }

    /// <summary>Briefly names the preset (or range) that has just come up, over the faders.</summary>
    private void ShowCaption(string what, string name)
    {
        if (!IsLoaded || !IsVisible) return;
        var head = Text(what, 8, Brush(Color.FromArgb(0xA8, 0xFF, 0xFF, 0xFF)), FontWeights.Bold);
        var body = Text(name, 13, Brushes.White, FontWeights.SemiBold);
        double gap = 8, padX = 12, height = 26;
        double width = head.Width + gap + body.Width + 2 * padX;
        double midX = (FaderLeft + FaderRight) / 2, midY = TravelMid;
        var box = new Rect(midX - width / 2, midY - height / 2, width, height);

        var fade = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.HoldEnd };
        fade.KeyFrames.Add(new DiscreteDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        fade.KeyFrames.Add(new DiscreteDoubleKeyFrame(1, KeyTime.FromTimeSpan(CaptionHold)));
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(CaptionHold + CaptionFade)));

        using var dc = _caption.RenderOpen();
        dc.PushOpacity(1, fade.CreateClock());
        dc.DrawRoundedRectangle(Brush(Color.FromArgb(0xE0, 0x08, 0x08, 0x0A)), Pen(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF), 1), box, 5, 5);
        dc.DrawText(head, new Point(box.X + padX, midY - head.Height / 2 + 0.5));
        dc.DrawText(body, new Point(box.X + padX + head.Width + gap, midY - body.Height / 2));
        dc.Pop();
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>Knob angle in degrees clockwise from straight up: -135° at the bottom of the range, +135° at the top.</summary>
    private static double KnobAngle(double level) =>
        -135 + 270 * (Math.Clamp(level, EqualizerState.MinLevel, EqualizerState.MaxLevel) - EqualizerState.MinLevel) / (EqualizerState.MaxLevel - EqualizerState.MinLevel);

    private static Point OnCircle(Point c, double r, double degrees)
    {
        double a = degrees * Math.PI / 180;
        return new Point(c.X + r * Math.Sin(a), c.Y - r * Math.Cos(a));
    }

    private static Point Center(Rect r) => new(r.X + r.Width / 2, r.Y + r.Height / 2);

    private static Rect Inflated(Rect r, double by) => new(r.X - by, r.Y - by, r.Width + 2 * by, r.Height + 2 * by);

    private FormattedText Text(string text, double size, Brush brush, FontWeight weight) =>
        SpectrumDesign.Text(text, size, brush, weight, _pixelsPerDip);

    /// <summary>Draws text with its capitals centered on a point.</summary>
    private static void DrawCentered(DrawingContext dc, FormattedText text, Point center) =>
        dc.DrawText(text, new Point(center.X - text.Width / 2, center.Y - text.Baseline * 0.65));
}
