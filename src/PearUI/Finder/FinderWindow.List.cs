using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using PearUI.Actions;
using PearUI.Core;
using PearUI.Native;
using PearUI.Shell;
using PearUI.Themes;

namespace PearUI.Finder;

/// <summary>The file list: how its icons and rows look, and their order.</summary>
internal sealed partial class FinderWindow
{
    // ---------------------------------------------------------------- the list (icons or rows)
    private const string Xmlns = "xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'";

    /// <summary>The blue folder: two shapes, a back with a tab and a lighter front, drawn at any size.</summary>
    private static string FolderArt(int size) =>
        $"<Viewbox Width='{size}' Height='{(int)Math.Round(size * 0.82)}' Visibility='{{Binding FolderVisibility}}' HorizontalAlignment='Center' VerticalAlignment='Center'><Canvas Width='64' Height='52'>" +
        "<Path Data='M4,2 H22 L29,9 H60 A4,4 0 0 1 64,13 V46 A4,4 0 0 1 60,50 H4 A4,4 0 0 1 0,46 V6 A4,4 0 0 1 4,2 Z' Fill='#3B93DC'/>" +
        "<Path Data='M0,17 A4,4 0 0 1 4,13 H60 A4,4 0 0 1 64,17 V46 A4,4 0 0 1 60,50 H4 A4,4 0 0 1 0,46 Z'><Path.Fill><LinearGradientBrush StartPoint='0,0' EndPoint='0,1'><GradientStop Color='#7CCBFF' Offset='0'/><GradientStop Color='#43A6F5' Offset='1'/></LinearGradientBrush></Path.Fill></Path>" +
        "</Canvas></Viewbox>";

    private static string Slot(int size, int glyph) =>
        $"<Grid Width='{size + 8}' Height='{size + 8}' FlowDirection='LeftToRight'>" +
        $"<Image Source='{{Binding {(size > 32 ? "Icon" : "SmallIcon")}}}' Width='{size}' Height='{size}' Stretch='Uniform' Visibility='{{Binding FileIconVisibility}}' RenderOptions.BitmapScalingMode='HighQuality'/>" +
        FolderArt(size) +
        $"<TextBlock Text='&#xEDA2;' FontFamily='{{DynamicResource Font.Icons}}' FontSize='{glyph}' Foreground='{{DynamicResource Brush.Accent}}' HorizontalAlignment='Center' VerticalAlignment='Center' Visibility='{{Binding DriveVisibility}}'/>" +
        "</Grid>";

    private static DataTemplate IconTemplate() => (DataTemplate)XamlReader.Parse(
        $"<DataTemplate {Xmlns}><Grid Margin='4,4,4,2' Background='Transparent' ToolTip='{{Binding Name}}'>" +
        // Files and folders: the icon with its name under it.
        "<StackPanel Width='98' Visibility='{Binding NonDriveVisibility}'>" +
        Slot(56, 44).Replace("<Grid ", "<Grid HorizontalAlignment='Center' ") +
        "<DockPanel HorizontalAlignment='Center' Margin='2,4,2,2'><Image Source='{Binding GitSign}' ToolTip='{Binding GitTip}' Visibility='{Binding GitVisibility}' Height='9' Margin='0,4,3,0' VerticalAlignment='Top'/><Image Source='{Binding TagDots}' Height='10' Margin='0,4,3,0' VerticalAlignment='Top'/>" +
        "<TextBlock Text='{Binding Name}' TextAlignment='Center' TextWrapping='Wrap' TextTrimming='CharacterEllipsis' MaxHeight='34' FontSize='12'/></DockPanel>" +
        "</StackPanel>" +
        // A drive (in This PC): a wide card, as in Windows, that is just its name, a bar of how full it is, and "x free of y".
        "<Border Width='236' Padding='14,10,14,12' CornerRadius='9' Background='#14808080' Visibility='{Binding DriveVisibility}'><StackPanel>" +
        "<TextBlock Text='{Binding Name}' FontSize='13' FontWeight='SemiBold' TextTrimming='CharacterEllipsis'/>" +
        "<Grid Height='9' Margin='0,9,0,8' FlowDirection='LeftToRight'><Border CornerRadius='4.5' Background='#33808080'/>" +
        "<Border CornerRadius='4.5' HorizontalAlignment='Left' Width='{Binding UsedWidthWide}' Background='{Binding UsedBrush}'/></Grid>" +
        "<TextBlock Text='{Binding UsageText}' FontSize='11.5' Opacity='0.65'/>" +
        "</StackPanel></Border>" +
        "</Grid></DataTemplate>");

    private static DataTemplate RowTemplate() => (DataTemplate)XamlReader.Parse(
        $"<DataTemplate {Xmlns}><Grid Height='28' Background='Transparent'>" +
        "<Grid.ColumnDefinitions><ColumnDefinition Width='*'/><ColumnDefinition Width='168'/><ColumnDefinition Width='84'/><ColumnDefinition Width='150'/></Grid.ColumnDefinitions>" +
        "<Grid Margin='4,0,0,0'><Grid.ColumnDefinitions><ColumnDefinition Width='Auto'/><ColumnDefinition Width='*'/><ColumnDefinition Width='Auto'/></Grid.ColumnDefinitions>" +
        Slot(18, 16) +
        "<TextBlock Grid.Column='1' Text='{Binding Name}' Margin='6,0,8,0' VerticalAlignment='Center' TextTrimming='CharacterEllipsis'/>" +
        "<StackPanel Grid.Column='2' Orientation='Horizontal' VerticalAlignment='Center'><Image Source='{Binding TagDots}' Height='10' Margin='0,0,12,0'/>" +
        "<Image Source='{Binding GitSign}' ToolTip='{Binding GitTip}' Visibility='{Binding GitVisibility}' Height='9' Margin='0,0,12,0'/></StackPanel></Grid>" +
        "<TextBlock Grid.Column='1' Text='{Binding DateText}' Opacity='0.65' FontSize='12' VerticalAlignment='Center' TextTrimming='CharacterEllipsis'/>" +
        "<TextBlock Grid.Column='2' Text='{Binding SizeLabel}' Opacity='0.65' FontSize='12' VerticalAlignment='Center' HorizontalAlignment='Right' Margin='0,0,14,0'/>" +
        "<TextBlock Grid.Column='3' Text='{Binding Kind}' Opacity='0.65' FontSize='12' VerticalAlignment='Center' TextTrimming='CharacterEllipsis'/>" +
        "</Grid></DataTemplate>");

    private void ConfigureList()
    {
        _list.SetResourceReference(ForegroundProperty, "Brush.Text");
        _list.Background = Brushes.Transparent;
        _list.BorderThickness = new Thickness(0);
        _list.SelectionMode = SelectionMode.Extended;
        _list.AllowDrop = true;
        _list.Margin = new Thickness(6, 0, 6, 0);
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        _list.ItemContainerStyle = (Style)XamlReader.Parse(
            $"<Style {Xmlns} TargetType='ListBoxItem'>" +
            "<Setter Property='Padding' Value='0'/><Setter Property='Margin' Value='0'/><Setter Property='HorizontalContentAlignment' Value='Stretch'/>" +
            "<Setter Property='Foreground' Value='{DynamicResource Brush.Text}'/><Setter Property='FocusVisualStyle' Value='{x:Null}'/>" +
            "<Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ListBoxItem'>" +
            "<Border x:Name='Bd' CornerRadius='7' Background='Transparent'><ContentPresenter/></Border>" +
            "<ControlTemplate.Triggers>" +
            "<Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Bd' Property='Background' Value='#14808080'/></Trigger>" +
            "<Trigger Property='IsSelected' Value='True'><Setter TargetName='Bd' Property='Background' Value='#800A84FF'/></Trigger>" +
            "</ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter></Style>");

        _list.PreviewMouseLeftButtonDown += (_, e) => _dragStart = e.GetPosition(null);
        _list.PreviewMouseMove += OnListMouseMove;
        _list.MouseDoubleClick += (_, e) =>
        {
            if (ItemFrom(e.OriginalSource) is FinderItem it) { OpenItem(it); e.Handled = true; }
        };
        _list.PreviewMouseRightButtonDown += (_, e) =>
        {
            // Right-click on an item selects it first (unless it is already part of the selection), as in Finder.
            if (ContainerFrom(e.OriginalSource) is ListBoxItem c && !c.IsSelected) { _list.SelectedItems.Clear(); c.IsSelected = true; }
            else if (ContainerFrom(e.OriginalSource) == null) _list.SelectedItems.Clear();
        };
        _list.ContextMenuOpening += (_, e) =>
        {
            e.Handled = true;
            _list.ContextMenu = BuildContextMenu();
            _list.ContextMenu.PlacementTarget = _list;
            _list.ContextMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
            _list.ContextMenu.IsOpen = true;
        };
        _list.DragOver += (_, e) =>
        {
            e.Effects = !IsVirtual && e.Data.GetDataPresent(DataFormats.FileDrop)
                ? ((e.KeyStates & DragDropKeyStates.ShiftKey) != 0 ? DragDropEffects.Move : DragDropEffects.Copy) : DragDropEffects.None;
            e.Handled = true;
        };
        _list.Drop += (_, e) =>
        {
            if (IsVirtual || e.Data.GetData(DataFormats.FileDrop) is not string[] files || files.Length == 0) return;
            DropInto(e, _path);
        };
    }

    private void SetViewMode(bool icons)
    {
        _icons = icons;
        _list.FlowDirection = _rightToLeft && icons ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        _list.ItemTemplate = icons ? IconTemplate() : RowTemplate();
        _list.ItemsPanel = new ItemsPanelTemplate(new FrameworkElementFactory(icons ? typeof(TilePanel) : typeof(VirtualizingStackPanel)));
        _header.Visibility = icons ? Visibility.Collapsed : Visibility.Visible;
        PaintViewButtons();
    }

    private static DependencyObject Ancestor<T>(object o) where T : DependencyObject
    {
        var d = o as DependencyObject;
        while (d != null && d is not T) d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        return d;
    }
    private static ListBoxItem ContainerFrom(object source) => Ancestor<ListBoxItem>(source) as ListBoxItem;
    private static FinderItem ItemFrom(object source) => ContainerFrom(source)?.DataContext as FinderItem;

    private IEnumerable<FinderItem> Selected => FilesList.SelectedItems.Cast<FinderItem>().ToList();

    // ---------------------------------------------------------------- sorting
    private sealed class ItemComparer : System.Collections.IComparer
    {
        public string Key = "Name";
        public bool Asc = true;
        public int Compare(object a, object b)
        {
            var x = (FinderItem)a; var y = (FinderItem)b;
            if (x.IsDrive && y.IsDrive) return string.Compare(x.Path, y.Path, StringComparison.OrdinalIgnoreCase);   // drives in letter order: C: then D:
            if (x.IsDir != y.IsDir) return x.IsDir ? -1 : 1;   // folders first
            int r = Key switch
            {
                "Modified" => x.Modified.CompareTo(y.Modified),
                "Size" => x.SortSize.CompareTo(y.SortSize),
                "Kind" => string.Compare(x.Kind, y.Kind, StringComparison.CurrentCultureIgnoreCase),
                _ => StrCmpLogicalW(x.Name, y.Name),
            };
            if (r == 0) r = StrCmpLogicalW(x.Name, y.Name);
            return Asc ? r : -r;
        }
    }

    private void ApplySort()
    {
        foreach (var view in _cols.Select(c => c.View).Prepend(_view))
            if (view != null) view.CustomSort = new ItemComparer { Key = _sortKey, Asc = _sortAsc };
    }
}
