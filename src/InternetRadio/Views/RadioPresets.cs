using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using InternetRadio.Models;
using InternetRadio.Services;
using InternetRadio.ViewModels;

namespace InternetRadio.Views;

/// <summary>
/// What the radio's preset buttons do besides playing, on both radio styles: hold one down to put the station playing
/// on it, right-click it for a window of your favorites to choose one from, and a brief note over it says what went on
/// it. A preset button's style sets <c>RadioPresets.IsKey</c>; its DataContext is its <see cref="PresetKey"/>.
/// The random key's window and notes use the same cards.
/// </summary>
public static class RadioPresets
{
    /// <summary>How long a button is held down to put the station playing on it.</summary>
    private static readonly TimeSpan HoldTime = TimeSpan.FromSeconds(0.8);
    /// <summary>How long a note stays over the button.</summary>
    private static readonly TimeSpan NoteTime = TimeSpan.FromSeconds(3.2);
    private const double Shadow = 12; // the see-through margin a card's shadow is drawn in

    public static readonly DependencyProperty IsKeyProperty = DependencyProperty.RegisterAttached(
        "IsKey", typeof(bool), typeof(RadioPresets), new PropertyMetadata(false, OnIsKeyChanged));

    public static bool GetIsKey(DependencyObject d) => (bool)d.GetValue(IsKeyProperty);
    public static void SetIsKey(DependencyObject d, bool value) => d.SetValue(IsKeyProperty, value);

    private static readonly ConditionalWeakTable<Button, KeyHandler> Handlers = new();

    private static void OnIsKeyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is Button button && e.NewValue is true && !Handlers.TryGetValue(button, out _))
            Handlers.Add(button, new KeyHandler(button));
    }

    // ------------------------------------------------------------------ the note

    private static Popup? _note;
    private static DispatcherTimer? _noteTimer;

    /// <summary>Shows a note over a preset button for a few seconds (a click on it closes it sooner).</summary>
    private static void ShowNote(FrameworkElement key, PresetNote note)
    {
        CloseNote();
        var text = new StackPanel { MaxWidth = 300 };
        text.Children.Add(new TextBlock { Text = note.Title, FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White });
        text.Children.Add(new TextBlock
        {
            Text = note.Text,
            FontSize = 12.5,
            Foreground = new SolidColorBrush(Color.FromArgb(0xD0, 0xFF, 0xFF, 0xFF)),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 2, 0, 0),
        });
        var card = Card(text, new Thickness(14, 9, 16, 11));
        card.Cursor = Cursors.Hand;
        card.MouseLeftButtonDown += (_, _) => CloseNote(); // a press that starts on it (not letting go of a held button)
        var popup = Over(key, card, staysOpen: true);
        _note = popup;
        popup.IsOpen = true;
        _noteTimer = new DispatcherTimer { Interval = NoteTime };
        _noteTimer.Tick += (_, _) => CloseNote();
        _noteTimer.Start();
    }

    private static void CloseNote()
    {
        _noteTimer?.Stop();
        _noteTimer = null;
        if (_note != null) _note.IsOpen = false;
        _note = null;
    }

    // ------------------------------------------------------------------ the random key, which uses the same cards

    /// <summary>A note over the random key: why it played nothing.</summary>
    public static void ShowRandomNote(FrameworkElement key, string text) => ShowNote(key, new PresetNote(0, "Random station", text));

    /// <summary>The random key's window, to choose the countries it picks from.</summary>
    public static void OpenRandomPicker(FrameworkElement key, WidgetViewModel vm)
    {
        CloseNote();
        var picker = new RandomPicker(vm);
        var shadowed = new Border { Child = Plain(picker), Margin = new Thickness(Shadow), Effect = new DropShadowEffect { BlurRadius = 14, ShadowDepth = 3, Direction = 270, Opacity = 0.5, Color = Colors.Black } };
        var popup = Over(key, shadowed, staysOpen: false);
        picker.CloseRequested += (_, _) => popup.IsOpen = false;
        picker.PlayRequested += async (_, _) =>
        {
            popup.IsOpen = false;
            if (await vm.PlayRandomAsync(note => ShowRandomNote(key, note)) is { } why) ShowRandomNote(key, why);
        };
        popup.Opened += (_, _) => picker.Focus();
        popup.IsOpen = true;
    }

    // ------------------------------------------------------------------ cards over a button

    /// <summary>
    /// A dark card like the radio map's key, with room around it for its shadow. It sets its own font, as a popup
    /// otherwise takes the bold little numbers of the button it's over.
    /// </summary>
    private static Border Card(UIElement content, Thickness padding) => Plain(new Border
    {
        Background = new SolidColorBrush(Color.FromRgb(0x16, 0x1A, 0x1F)),
        BorderBrush = new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(8),
        Padding = padding,
        Margin = new Thickness(Shadow),
        Effect = new DropShadowEffect { BlurRadius = 14, ShadowDepth = 3, Direction = 270, Opacity = 0.5, Color = Colors.Black },
        Child = content,
        UseLayoutRounding = true,
    });

    private static T Plain<T>(T element) where T : FrameworkElement
    {
        TextElement.SetFontFamily(element, new FontFamily("Segoe UI Variable Text, Segoe UI"));
        TextElement.SetFontWeight(element, FontWeights.Normal);
        TextElement.SetFontSize(element, 13);
        TextElement.SetForeground(element, Brushes.White);
        return element;
    }

    /// <summary>A popup centered over a button (or under it, when there's no room above).</summary>
    /// <remarks>
    /// The sizes the placement gets are in screen pixels, but the point it returns is in the button's own units, which
    /// the radio's size setting scales: hence the conversion.
    /// </remarks>
    private static Popup Over(FrameworkElement key, UIElement child, bool staysOpen) => new()
    {
        PlacementTarget = key,
        Placement = PlacementMode.Custom,
        CustomPopupPlacementCallback = (popup, target, _) =>
        {
            double toKey = key.ActualWidth > 0 ? key.ActualWidth / target.Width : 1;
            double shadow = Shadow * VisualTreeHelper.GetDpi(key).DpiScaleY, gap = 6;
            double x = (target.Width - popup.Width) / 2 * toKey;
            return
            [
                new CustomPopupPlacement(new Point(x, (-popup.Height + shadow - gap) * toKey), PopupPrimaryAxis.Horizontal),
                new CustomPopupPlacement(new Point(x, (target.Height - shadow + gap) * toKey), PopupPrimaryAxis.Horizontal),
            ];
        },
        AllowsTransparency = true,
        PopupAnimation = PopupAnimation.Fade,
        StaysOpen = staysOpen,
        Child = child,
    };

    // ------------------------------------------------------------------ one button

    private sealed class KeyHandler
    {
        private readonly Button _button;
        private readonly DispatcherTimer _hold;
        private WidgetViewModel? _vm;

        public KeyHandler(Button button)
        {
            _button = button;
            _hold = new DispatcherTimer { Interval = HoldTime };
            _hold.Tick += (_, _) => Held();
            button.PreviewMouseLeftButtonDown += (_, _) => { _hold.Stop(); _hold.Start(); };
            button.PreviewMouseLeftButtonUp += (_, _) => _hold.Stop();
            button.LostMouseCapture += (_, _) => _hold.Stop();
            // Its own window, not the radio's menu
            button.ContextMenuOpening += (_, e) =>
            {
                e.Handled = true;
                OpenFavorites();
            };
            button.Loaded += (_, _) => Hook();
            button.Unloaded += (_, _) => Unhook();
            if (button.IsLoaded) Hook();
        }

        private WidgetViewModel? Model() => Window.GetWindow(_button)?.DataContext as WidgetViewModel;

        private void Hook()
        {
            if (_vm != null || Model() is not { } vm) return;
            _vm = vm;
            vm.PresetNoted += OnNoted;
        }

        private void Unhook()
        {
            if (_vm != null) _vm.PresetNoted -= OnNoted;
            _vm = null;
        }

        private void OnNoted(object? sender, PresetNote note)
        {
            if (_button.DataContext is not PresetKey key || key.Number != note.Number || !_button.IsVisible) return;
            // A radio can have two buttons for a preset: with the visualizer on the whole radio, its own preset buttons
            // stand in for the radio's, faded out under it. The note goes over the one in view.
            var window = Window.GetWindow(_button);
            double shown = Shown(_button);
            foreach (var (other, _) in Handlers)
            {
                if (other != _button && other.IsVisible && other.DataContext is PresetKey k && k.Number == note.Number
                    && Window.GetWindow(other) == window && Shown(other) > shown) return;
            }
            ShowNote(_button, note);
        }

        /// <summary>How much of a button shows: its own opacity times its containers'.</summary>
        private static double Shown(DependencyObject element)
        {
            double opacity = 1;
            for (var d = element; d != null; d = VisualTreeHelper.GetParent(d))
                if (d is UIElement e) opacity *= e.Opacity;
            return opacity;
        }

        /// <summary>Held down long enough: the station playing goes on it.</summary>
        private void Held()
        {
            _hold.Stop();
            if (!_button.IsPressed || _button.DataContext is not PresetKey key || Model() is not { } vm) return;
            // The button comes back up now, so letting go of it doesn't play anything
            _button.ReleaseMouseCapture();
            vm.HoldPreset(key.Number);
        }

        /// <summary>The window of favorites to choose one from for this button.</summary>
        private void OpenFavorites()
        {
            if (_button.DataContext is not PresetKey key || Model() is not { } vm) return;
            CloseNote();
            var app = App.Instance;
            var onButtons = new Dictionary<string, List<int>>();
            for (int n = 1; n <= StationPresetsService.Count; n++)
                if (app.Presets.StationAt(n) is { } s)
                {
                    if (!onButtons.TryGetValue(s.Id, out var numbers)) onButtons[s.Id] = numbers = new List<int>();
                    numbers.Add(n);
                }
            var rows = app.Library.Stations.Where(s => s.IsFavorite)
                .OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(s => new PresetPickerRow(s, s.Name, Detail(s, onButtons.GetValueOrDefault(s.Id)), key.Station?.Id == s.Id))
                .ToList();

            var picker = new PresetPicker(key.Number, key.Station, rows, vm.SecondPresetRow);
            var shadowed = new Border { Child = Plain(picker), Margin = new Thickness(Shadow), Effect = new DropShadowEffect { BlurRadius = 14, ShadowDepth = 3, Direction = 270, Opacity = 0.5, Color = Colors.Black } };
            var popup = Over(_button, shadowed, staysOpen: false);
            picker.CloseRequested += (_, _) => popup.IsOpen = false;
            picker.Picked += (_, station) =>
            {
                popup.IsOpen = false;
                vm.PutOnPreset(key.Number, station);
            };
            picker.EmptyRequested += (_, _) =>
            {
                popup.IsOpen = false;
                vm.EmptyPreset(key.Number);
            };
            picker.FavoritesRequested += (_, _) =>
            {
                popup.IsOpen = false;
                app.ShowFavoritesPage();
            };
            picker.SecondRowToggled += (_, _) =>
            {
                popup.IsOpen = false;
                vm.SecondPresetRow = !vm.SecondPresetRow;
            };
            popup.Opened += (_, _) => picker.Focus();
            popup.IsOpen = true;
        }

        /// <summary>"On preset 2 · Germany · pop, rock" (the presets first, so a long line doesn't hide them)</summary>
        private static string Detail(Station s, List<int>? buttons)
        {
            var parts = new List<string>();
            if (buttons is { Count: > 0 })
                parts.Add((buttons.Count == 1 ? "On preset " : "On presets ") +
                          (buttons.Count == 1 ? $"{buttons[0]}" : string.Join(", ", buttons.Take(buttons.Count - 1)) + $" and {buttons[^1]}"));
            if (!string.IsNullOrWhiteSpace(s.Country)) parts.Add(s.Country!);
            var genres = string.Join(", ", s.TagsDisplay.Split(", ", StringSplitOptions.RemoveEmptyEntries).Take(2));
            if (genres.Length > 0) parts.Add(genres);
            return parts.Count > 0 ? string.Join(" · ", parts) : " ";
        }
    }
}
