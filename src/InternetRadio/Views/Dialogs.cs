using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using InternetRadio.Models;

namespace InternetRadio.Views;

public static class Dialogs
{
    public const string InfoIcon = "\uE946", QuestionIcon = "\uE9CE", WarningIcon = "\uE7BA";

    internal static Window? Owner =>
        Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive && w.IsVisible && w is not RadioWidget)
        ?? Application.Current.Windows.OfType<MainWindow>().FirstOrDefault(w => w.IsVisible);

    /// <summary>Asks a yes-or-no question; No is the default, so Enter doesn't remove or replace anything by accident.</summary>
    public static bool Confirm(string message, string title) =>
        Message(Owner, title, message, QuestionIcon, ["Yes", "No"], defaultButton: 1) == 0;

    public static void Info(string message) => Message(Owner, App.AppName, message, InfoIcon, ["OK"]);

    /// <summary>
    /// A message in the app's own look, light or dark like its other windows, in place of the plain Windows message
    /// box. A message in paragraphs leads with its first one. Enter picks <paramref name="defaultButton"/>; Esc, or
    /// closing the window, picks the last button. Returns the index of the button picked.
    /// </summary>
    public static int Message(Window? owner, string title, string message, string icon, string[] buttons, int defaultButton = 0)
    {
        if (owner is { IsVisible: false }) owner = null;
        var glyph = new TextBlock
        {
            Text = icon, FontSize = 30, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 18, 0),
            FontFamily = (FontFamily)Application.Current.FindResource("IconFont"),
        };
        glyph.SetResourceReference(TextBlock.ForegroundProperty, "AccentTextFillColorPrimaryBrush");

        var text = new StackPanel { MaxWidth = 380 };
        var paragraphs = message.Split("\n\n", 2);
        text.Children.Add(new TextBlock
        {
            Text = paragraphs[0], TextWrapping = TextWrapping.Wrap, FontSize = paragraphs.Length > 1 ? 15 : 14,
            FontWeight = paragraphs.Length > 1 ? FontWeights.SemiBold : FontWeights.Normal,
        });
        if (paragraphs.Length > 1)
            text.Children.Add(new TextBlock { Text = paragraphs[1], TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) });

        var body = new DockPanel { Margin = new Thickness(0, 0, 0, 22) };
        DockPanel.SetDock(glyph, Dock.Left);
        body.Children.Add(glyph);
        body.Children.Add(text);

        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var panel = new StackPanel { Margin = new Thickness(24, 22, 24, 20), MinWidth = 300 };
        panel.Children.Add(body);
        panel.Children.Add(row);

        var window = new Window
        {
            Title = title,
            Content = panel,
            SizeToContent = SizeToContent.WidthAndHeight,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            Owner = owner,
            WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
        };
        int picked = buttons.Length - 1;
        Button? focus = null;
        for (int i = 0; i < buttons.Length; i++)
        {
            int index = i;
            var button = new Button
            {
                Content = buttons[i], MinWidth = 96, Margin = new Thickness(i == 0 ? 0 : 8, 0, 0, 0),
                IsDefault = i == defaultButton, IsCancel = i == buttons.Length - 1,
            };
            button.Click += (_, _) =>
            {
                picked = index;
                window.DialogResult = true;
            };
            if (i == defaultButton) focus = button;
            row.Children.Add(button);
        }
        window.Loaded += (_, _) => focus?.Focus();
        window.ShowDialog();
        return picked;
    }

    /// <summary>Asks for a line of text. Returns null when canceled.</summary>
    public static string? Prompt(string title, string message, string initial)
    {
        var box = new TextBox { Text = initial, Margin = new Thickness(0, 10, 0, 18), MinWidth = 320 };
        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 90, Margin = new Thickness(0, 0, 8, 0) };
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 90 };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        var panel = new StackPanel { Margin = new Thickness(24, 20, 24, 20) };
        panel.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, MaxWidth = 360 });
        panel.Children.Add(box);
        panel.Children.Add(buttons);

        var window = new Window
        {
            Title = title,
            Content = panel,
            SizeToContent = SizeToContent.WidthAndHeight,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = Owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
            Owner = Owner,
            ShowInTaskbar = false,
        };
        ok.Click += (_, _) => window.DialogResult = true;
        window.Loaded += (_, _) =>
        {
            box.Focus();
            box.SelectAll();
        };
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) window.DialogResult = true;
        };
        return window.ShowDialog() == true ? box.Text.Trim() : null;
    }

    /// <summary>Shows the station editor. Returns the edited copy, or null when canceled.</summary>
    public static Station? EditStation(Station station, bool isNew)
    {
        var editor = new StationEditorWindow(station, isNew) { Owner = Owner };
        if (editor.Owner == null) editor.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        return editor.ShowDialog() == true ? editor.Station : null;
    }
}
