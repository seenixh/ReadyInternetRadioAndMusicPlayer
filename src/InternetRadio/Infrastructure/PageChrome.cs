using System.Windows;

namespace InternetRadio.Infrastructure;

/// <summary>
/// Tells a page it's shown under tabs (Stations, History), so its own title is hidden: the selected tab already names
/// it. Set on the element that shows the page; the pages inside inherit it.
/// </summary>
public static class PageChrome
{
    public static readonly DependencyProperty InTabsProperty = DependencyProperty.RegisterAttached(
        "InTabs", typeof(bool), typeof(PageChrome), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits));

    public static bool GetInTabs(DependencyObject element) => (bool)element.GetValue(InTabsProperty);
    public static void SetInTabs(DependencyObject element, bool value) => element.SetValue(InTabsProperty, value);

    /// <summary>Set on a tab while it's dragged: it's drawn lifted off the strip, over the other tabs.</summary>
    public static readonly DependencyProperty LiftedProperty = DependencyProperty.RegisterAttached(
        "Lifted", typeof(bool), typeof(PageChrome), new PropertyMetadata(false));

    public static bool GetLifted(DependencyObject element) => (bool)element.GetValue(LiftedProperty);
    public static void SetLifted(DependencyObject element, bool value) => element.SetValue(LiftedProperty, value);
}
