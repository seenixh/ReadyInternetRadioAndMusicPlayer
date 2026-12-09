using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace InternetRadio.Controls;

/// <summary>
/// Makes the units the radio draws itself (the VU meters, the spectrum analyzer and the equalizer) reachable by screen
/// readers and other accessibility tools. Each one is a named group holding its keys; a key that's only drawn gets a
/// stand-in over it that draws nothing and lets clicks through, so tools can find it, read it and press it (or, for a
/// fader or knob, read and set its value). From the keyboard, the radio's shortcut keys press them, like its other keys.
/// </summary>
internal static class DeckAccess
{
    /// <summary>A button over a drawn key, for accessibility tools only: it draws nothing and lets clicks through.</summary>
    public static Button StandIn(Rect key, string name, string? shortcut, Action press)
    {
        var button = Place(new Button(), key, name, shortcut);
        button.Click += (_, _) => press();
        return button;
    }

    /// <summary>A stand-in for a drawn key that's on or off: tools read its state and switch it.</summary>
    public static ToggleButton ToggleStandIn(Rect key, string name, string? shortcut, Action<bool> set)
    {
        var toggle = Place(new ToggleButton(), key, name, shortcut);
        toggle.Checked += (_, _) => set(true);
        toggle.Unchecked += (_, _) => set(false);
        return toggle;
    }

    /// <summary>A stand-in for a drawn fader or knob: tools read its value and set it.</summary>
    public static Slider SliderStandIn(Rect area, string name, Action<double> set)
    {
        var slider = Place(new Slider(), area, name, null);
        slider.ValueChanged += (_, e) => set(e.NewValue);
        return slider;
    }

    private static T Place<T>(T control, Rect at, string name, string? shortcut) where T : Control
    {
        control.Template = new ControlTemplate(typeof(T)) { VisualTree = new FrameworkElementFactory(typeof(Border)) };
        control.Width = at.Width;
        control.Height = at.Height;
        control.MinWidth = control.MinHeight = 0;
        control.Margin = new Thickness(at.X, at.Y, 0, 0);
        control.HorizontalAlignment = HorizontalAlignment.Left;
        control.VerticalAlignment = VerticalAlignment.Top;
        control.IsHitTestVisible = false;
        control.Focusable = false;
        AutomationProperties.SetName(control, name);
        if (shortcut != null) AutomationProperties.SetAcceleratorKey(control, shortcut);
        return control;
    }

    /// <summary>A unit's place in the accessibility tree: a group named for it, holding its keys.</summary>
    public sealed class GroupPeer(FrameworkElement owner, string name) : FrameworkElementAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Group;
        protected override string GetClassNameCore() => Owner.GetType().Name;
        protected override string GetNameCore() => base.GetNameCore() is { Length: > 0 } set ? set : name;
        protected override bool IsControlElementCore() => true;
        protected override bool IsContentElementCore() => true;
    }
}
