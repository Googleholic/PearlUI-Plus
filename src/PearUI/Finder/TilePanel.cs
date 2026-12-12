using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace PearUI.Finder;

/// <summary>The icon view: rows of tiles of one size, of which only those on screen exist, so a folder of ten thousand photos opens at once.</summary>
internal sealed class TilePanel : VirtualizingPanel, IScrollInfo
{
    private static readonly Size FileTile = new(106, 112), DriveTile = new(244, 88);

    private Size _extent, _viewport;
    private double _offset;
    private int _perRow = 1;

    private ItemCollection Items => ItemsControl.GetItemsOwner(this).Items;
    private Size Tile => Items.Count > 0 && Items[0] is FinderItem { IsDrive: true } ? DriveTile : FileTile;

    protected override Size MeasureOverride(Size available)
    {
        var children = InternalChildren;   // asking for them is what makes the generator exist
        var gen = ItemContainerGenerator;
        int count = Items.Count;
        var tile = Tile;
        double width = double.IsInfinity(available.Width) ? 1000 : available.Width, height = double.IsInfinity(available.Height) ? 1000 : available.Height;
        _perRow = Math.Max(1, (int)(width / tile.Width));
        var extent = new Size(width, (count + _perRow - 1) / _perRow * tile.Height);
        var viewport = new Size(width, height);
        double offset = Math.Clamp(_offset, 0, Math.Max(0, extent.Height - viewport.Height));
        if (extent != _extent || viewport != _viewport || offset != _offset)
        {
            _extent = extent; _viewport = viewport; _offset = offset;
            ScrollOwner?.InvalidateScrollInfo();
        }

        // One row more above and below: the arrow keys move to a neighbour, which has to exist.
        int first = Math.Max(0, ((int)(_offset / tile.Height) - 1) * _perRow);
        int last = Math.Min(count - 1, ((int)((_offset + height) / tile.Height) + 2) * _perRow - 1);

        for (int i = children.Count - 1; i >= 0; i--)
        {
            int index = gen.IndexFromGeneratorPosition(new GeneratorPosition(i, 0));
            if (index >= first && index <= last || children[i].IsKeyboardFocusWithin) continue;   // losing the focused one would lose the keyboard
            ((children[i] as FrameworkElement)?.DataContext as FinderItem)?.LeftScreen();
            ((IRecyclingItemContainerGenerator)gen).Recycle(new GeneratorPosition(i, 0), 1);
            RemoveInternalChildRange(i, 1);
        }

        if (last >= first)
        {
            var start = gen.GeneratorPositionFromIndex(first);
            int at = start.Offset == 0 ? start.Index : start.Index + 1;
            using (gen.StartAt(start, GeneratorDirection.Forward, true))
                for (int i = first; i <= last; i++, at++)
                {
                    var child = (UIElement)gen.GenerateNext(out _);
                    if (at >= children.Count || children[at] != child)
                    {
                        if (at >= children.Count) AddInternalChild(child); else InsertInternalChild(at, child);
                        gen.PrepareItemContainer(child);
                    }
                    child.Measure(tile);
                }
        }
        return viewport;
    }

    protected override Size ArrangeOverride(Size final)
    {
        var tile = Tile;
        for (int i = 0; i < InternalChildren.Count; i++)
        {
            int index = ItemContainerGenerator.IndexFromGeneratorPosition(new GeneratorPosition(i, 0));
            if (index >= 0) InternalChildren[i].Arrange(new Rect(new Point(index % _perRow * tile.Width, index / _perRow * tile.Height - _offset), tile));
        }
        return final;
    }

    protected override void OnItemsChanged(object sender, ItemsChangedEventArgs e)
    {
        if (e.Action is NotifyCollectionChangedAction.Remove or NotifyCollectionChangedAction.Replace or NotifyCollectionChangedAction.Move && e.ItemUICount > 0)
            RemoveInternalChildRange(e.Position.Index, e.ItemUICount);
        base.OnItemsChanged(sender, e);
    }

    protected override void BringIndexIntoView(int index) => Reveal(index);

    private void Reveal(int index)
    {
        double h = Tile.Height, top = index / _perRow * h;
        if (top < _offset) SetVerticalOffset(top);
        else if (top + h > _offset + _viewport.Height) SetVerticalOffset(top + h - _viewport.Height);
    }

    // ---------------------------------------------------------------- scrolling
    public ScrollViewer ScrollOwner { get; set; }
    public bool CanHorizontallyScroll { get; set; }
    public bool CanVerticallyScroll { get; set; }
    public double ExtentWidth => _extent.Width;
    public double ExtentHeight => _extent.Height;
    public double ViewportWidth => _viewport.Width;
    public double ViewportHeight => _viewport.Height;
    public double HorizontalOffset => 0;
    public double VerticalOffset => _offset;

    public void SetHorizontalOffset(double offset) { }
    public void SetVerticalOffset(double offset)
    {
        offset = Math.Clamp(offset, 0, Math.Max(0, _extent.Height - _viewport.Height));
        if (offset == _offset) return;
        _offset = offset;
        ScrollOwner?.InvalidateScrollInfo();
        InvalidateMeasure();
    }

    public void LineUp() => SetVerticalOffset(_offset - 32);
    public void LineDown() => SetVerticalOffset(_offset + 32);
    public void MouseWheelUp() => SetVerticalOffset(_offset - 96);
    public void MouseWheelDown() => SetVerticalOffset(_offset + 96);
    public void PageUp() => SetVerticalOffset(_offset - _viewport.Height);
    public void PageDown() => SetVerticalOffset(_offset + _viewport.Height);
    public void LineLeft() { }
    public void LineRight() { }
    public void MouseWheelLeft() { }
    public void MouseWheelRight() { }
    public void PageLeft() { }
    public void PageRight() { }

    public Rect MakeVisible(Visual visual, Rect rectangle)
    {
        DependencyObject d = visual;
        while (d != null && VisualTreeHelper.GetParent(d) != this) d = VisualTreeHelper.GetParent(d);
        int i = d is UIElement child ? InternalChildren.IndexOf(child) : -1;
        int index = i < 0 ? -1 : ItemContainerGenerator.IndexFromGeneratorPosition(new GeneratorPosition(i, 0));
        if (index >= 0) Reveal(index);
        return rectangle;
    }
}
