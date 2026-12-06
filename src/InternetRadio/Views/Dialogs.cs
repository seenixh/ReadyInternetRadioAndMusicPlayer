using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using InternetRadio.Models;

namespace InternetRadio.Views;

public static class Dialogs
{
    private static Window? Owner =>
        Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive && w.IsVisible && w is not RadioWidget)
        ?? Application.Current.Windows.OfType<MainWindow>().FirstOrDefault(w => w.IsVisible);

    public static bool Confirm(string message, string title)
    {
        var owner = Owner;
        var result = owner != null
            ? MessageBox.Show(owner, message, title, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No)
            : MessageBox.Show(message, title, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
        return result == MessageBoxResult.Yes;
    }

    public static void Info(string message)
    {
        var owner = Owner;
        if (owner != null) MessageBox.Show(owner, message, App.AppName, MessageBoxButton.OK, MessageBoxImage.Information);
        else MessageBox.Show(message, App.AppName, MessageBoxButton.OK, MessageBoxImage.Information);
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
