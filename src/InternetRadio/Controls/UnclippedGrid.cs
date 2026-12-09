using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace InternetRadio.Controls;

/// <summary>
/// A grid that never cuts off what its children draw past its edges, unless asked to (ClipToBounds). WPF clips an
/// element with a layout transform to its own bounds whenever rounding leaves it a hair smaller than it asked to be,
/// which cut the soft shadows around the vintage radio's pieces off square at their sides.
/// </summary>
public class UnclippedGrid : Grid
{
    protected override Geometry? GetLayoutClip(Size layoutSlotSize) => ClipToBounds ? base.GetLayoutClip(layoutSlotSize) : null;
}
