using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media.Animation;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using MyDiskScanner.Core;
using MyDiskScanner.Services;

namespace MyDiskScanner.Controls;

/// <summary>
/// Affiche la treemap. Le rendu se fait hors du thread UI ; un redimensionnement
/// étire l'image existante puis la recalcule une fois la souris immobile.
/// </summary>
public sealed class TreemapView : Grid
{
    readonly Image _image = new() { Stretch = Stretch.Fill };
    readonly Canvas _overlay = new() { IsHitTestVisible = false };
    readonly Rectangle _sel = new()
    {
        Stroke = Brushes.White,
        StrokeThickness = 2,
        Fill = new SolidColorBrush(Color.FromArgb(48, 255, 255, 255)),
        Visibility = Visibility.Collapsed,
    };
    readonly Rectangle _selOuter = new()
    {
        Stroke = new SolidColorBrush(Color.FromArgb(160, 0, 0, 0)),
        StrokeThickness = 1,
        Visibility = Visibility.Collapsed,
    };
    // Survol : éclaircit l'élément sous la souris et contoure son dossier parent.
    readonly Rectangle _hoverRect = new()
    {
        Stroke = new SolidColorBrush(Color.FromArgb(230, 255, 255, 255)),
        StrokeThickness = 1.5,
        Fill = new SolidColorBrush(Color.FromArgb(70, 255, 255, 255)),
        RadiusX = 2,
        RadiusY = 2,
        Visibility = Visibility.Collapsed,
    };
    readonly Rectangle _hoverParent = new()
    {
        Stroke = new SolidColorBrush(Color.FromArgb(150, 255, 255, 255)),
        StrokeThickness = 1,
        StrokeDashArray = new DoubleCollection { 3, 2 },
        Visibility = Visibility.Collapsed,
    };
    readonly Border _tip = new()
    {
        CornerRadius = new CornerRadius(8),
        Padding = new Thickness(12, 8, 12, 9),
        BorderThickness = new Thickness(1),
        MaxWidth = 460,
        Visibility = Visibility.Collapsed,
        Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 16, ShadowDepth = 3, Opacity = 0.35 },
    };
    readonly TextBlock _tipName = new() { FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
    readonly TextBlock _tipSize = new() { FontSize = 12, Margin = new Thickness(0, 2, 0, 0) };
    readonly TextBlock _tipPath = new() { FontSize = 11, Margin = new Thickness(0, 4, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
    readonly TextBlock _tipHint = new() { FontSize = 11, Margin = new Thickness(0, 6, 0, 0), FontStyle = FontStyles.Italic };
    readonly DispatcherTimer _debounce;
    readonly DispatcherTimer _tipTimer = new() { Interval = TimeSpan.FromMilliseconds(550) };
    Point _lastMouse;

    TreemapResult? _result;
    CancellationTokenSource? _cts;
    FsNode? _selected, _hover;

    public FsNode? Root { get; set; }
    public Func<FsNode, int>? Colorizer { get; set; }
    public int BackgroundColor { get; set; } = 0x101113;

    public event Action<FsNode>? NodeClicked;
    public event Action<FsNode>? NodeDoubleClicked;
    public event Action<FsNode?>? NodeHovered;

    public TreemapView()
    {
        Background = Brushes.Transparent;
        ClipToBounds = true;
        RenderOptions.SetBitmapScalingMode(_image, BitmapScalingMode.LowQuality);
        Children.Add(_image);
        _overlay.Children.Add(_hoverParent);
        _overlay.Children.Add(_hoverRect);
        _overlay.Children.Add(_selOuter);
        _overlay.Children.Add(_sel);
        var tipPanel = new StackPanel();
        tipPanel.Children.Add(_tipName);
        tipPanel.Children.Add(_tipSize);
        tipPanel.Children.Add(_tipPath);
        tipPanel.Children.Add(_tipHint);
        _tipHint.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
        _tipTimer.Tick += (_, _) => ShowTip();
        _tip.Child = tipPanel;
        _tip.SetResourceReference(Border.BackgroundProperty, "CardBrush");
        _tip.SetResourceReference(Border.BorderBrushProperty, "DividerBrush");
        _tip.SetResourceReference(TextElement.ForegroundProperty, "TextBrush");
        _tipSize.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        _tipPath.SetResourceReference(TextBlock.ForegroundProperty, "SubtleTextBrush");
        _overlay.Children.Add(_tip);
        Children.Add(_overlay);

        _debounce = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(140) };
        _debounce.Tick += (_, _) => { _debounce.Stop(); Render(); };
        SizeChanged += (_, _) =>
        {
            UpdateSelection();
            ClearHover();
            _debounce.Stop();
            _debounce.Start();
        };
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        Render();
    }

    public void SetSelected(FsNode? node)
    {
        _selected = node;
        UpdateSelection();
    }

    public async void Render()
    {
        _cts?.Cancel();
        var root = Root;
        var colorizer = Colorizer;
        if (root == null || colorizer == null)
        {
            _image.Source = null;
            _result = null;
            UpdateSelection();
            return;
        }

        var dpi = VisualTreeHelper.GetDpi(this);
        int w = (int)Math.Round(ActualWidth * dpi.DpiScaleX);
        int h = (int)Math.Round(ActualHeight * dpi.DpiScaleY);
        if (w < 4 || h < 4) return;

        var cts = new CancellationTokenSource();
        _cts = cts;
        int bg = BackgroundColor;
        TreemapResult res;
        try
        {
            res = await Task.Run(() => TreemapRenderer.Render(root, w, h, colorizer, bg, cts.Token), cts.Token);
        }
        catch (OperationCanceledException) { return; }
        catch (Exception) { return; } // arbre modifié pendant le rendu : un nouveau rendu suivra
        if (cts != _cts) return;

        var wb = new WriteableBitmap(w, h, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Bgr32, null);
        wb.WritePixels(new Int32Rect(0, 0, w, h), res.Pixels, w * 4, 0);
        wb.Freeze();
        _image.Source = wb;
        _result = res;
        UpdateSelection();
        // Les rectangles ont changé : on recalcule le survol à la position actuelle de la souris.
        _hover = null;
        if (IsMouseOver) UpdateHover(Mouse.GetPosition(this));
        else ClearHover();
    }

    void UpdateSelection()
    {
        var r = _result;
        var n = _selected;
        while (n != null && r != null && !r.Rects.ContainsKey(n)) n = n.Parent;
        if (n == null || r == null || n == Root || ActualWidth <= 0)
        {
            _sel.Visibility = _selOuter.Visibility = Visibility.Collapsed;
            return;
        }
        var rect = r.Rects[n];
        double sx = ActualWidth / r.Width, sy = ActualHeight / r.Height;
        double x = rect.X1 * sx, y = rect.Y1 * sy, w = Math.Max(2, rect.W * sx), h = Math.Max(2, rect.H * sy);
        Place(_sel, x, y, w, h);
        Place(_selOuter, x - 1, y - 1, w + 2, h + 2);
        _sel.Visibility = _selOuter.Visibility = Visibility.Visible;
    }

    static void Place(FrameworkElement e, double x, double y, double w, double h)
    {
        Canvas.SetLeft(e, x);
        Canvas.SetTop(e, y);
        e.Width = w;
        e.Height = h;
    }

    FsNode? HitTest(Point p)
    {
        var r = _result;
        if (r == null || ActualWidth <= 0 || ActualHeight <= 0) return null;
        int x = (int)(p.X * r.Width / ActualWidth);
        int y = (int)(p.Y * r.Height / ActualHeight);
        return r.HitTest(x, y);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        var n = HitTest(e.GetPosition(this));
        if (n == null) return;
        if (e.ClickCount == 2) NodeDoubleClicked?.Invoke(n);
        else NodeClicked?.Invoke(n);
    }

    protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonDown(e);
        var n = HitTest(e.GetPosition(this));
        if (n != null) NodeClicked?.Invoke(n);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        UpdateHover(e.GetPosition(this));
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        ClearHover();
    }

    void UpdateHover(Point p)
    {
        var n = HitTest(p);
        if (n == null)
        {
            ClearHover();
            return;
        }

        if (n != _hover)
        {
            _hover = n;
            PlaceRect(_hoverRect, n, inflate: 0);
            var parent = n.Parent;
            if (parent != null && parent != Root && _result?.Rects.ContainsKey(parent) == true)
                PlaceRect(_hoverParent, parent, inflate: 0);
            else
                _hoverParent.Visibility = Visibility.Collapsed;

            _hoverRect.BeginAnimation(OpacityProperty, new DoubleAnimation(0.2, 1, TimeSpan.FromMilliseconds(110)));
            FillTip(n);
            NodeHovered?.Invoke(n);

            // L'infobulle n'apparaît qu'après un court arrêt sur le même élément.
            _tip.Visibility = Visibility.Collapsed;
            _tipTimer.Stop();
            _tipTimer.Start();
        }

        _lastMouse = p;
        if (_tip.Visibility == Visibility.Visible) PositionTip(p);
    }

    void ShowTip()
    {
        _tipTimer.Stop();
        if (_hover == null || !IsMouseOver) return;
        _tip.Visibility = Visibility.Visible;
        _tip.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(120)));
        PositionTip(_lastMouse);
    }

    /// <summary>L'infobulle suit la souris en restant dans la zone de la carte.</summary>
    void PositionTip(Point p)
    {
        _tip.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var size = _tip.DesiredSize;
        double x = p.X + 18, y = p.Y + 20;
        if (x + size.Width > ActualWidth - 4) x = p.X - size.Width - 14;
        if (y + size.Height > ActualHeight - 4) y = p.Y - size.Height - 14;
        Canvas.SetLeft(_tip, Math.Max(4, x));
        Canvas.SetTop(_tip, Math.Max(4, y));
    }

    void ClearHover()
    {
        _tipTimer.Stop();
        if (_hover == null && _tip.Visibility != Visibility.Visible) return;
        _hover = null;
        _hoverRect.Visibility = _hoverParent.Visibility = _tip.Visibility = Visibility.Collapsed;
        NodeHovered?.Invoke(null);
    }

    void FillTip(FsNode n)
    {
        _tipName.Text = n.IsDirectory ? n.Name.TrimEnd('\\') + "\\" : n.Name;
        var root = Root;
        string share = root is { Weight: > 0 } ? "  ·  " + Fmt.Percent((double)n.Weight / root.Weight) : "";
        string sizes = Loc.F("Map.Tip.Sizes", Fmt.Size(n.Allocated), Fmt.Size(n.Size));
        _tipSize.Text = n.IsFreeSpace
            ? Fmt.Size(n.Allocated) + share
            : n.IsDirectory
            ?$"{sizes}{share}\n{Loc.F("Map.Tip.Files", Fmt.Count(n.Files))}"
            : $"{sizes}{share}\n{Loc.F("Map.Tip.Modified", Fmt.Date(n.LastWriteUtc))}";
        _tipPath.Text = n.Parent?.FullPath ?? "";
        _tipPath.Visibility = _tipPath.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _tipHint.Text = n.IsDirectory || n.Parent != Root ? Loc.T("Map.Tip.Hint") : "";
        _tipHint.Visibility = _tipHint.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    void PlaceRect(Rectangle shape, FsNode n, double inflate)
    {
        var r = _result;
        if (r == null || !r.Rects.TryGetValue(n, out var rect) || ActualWidth <= 0)
        {
            shape.Visibility = Visibility.Collapsed;
            return;
        }
        double sx = ActualWidth / r.Width, sy = ActualHeight / r.Height;
        Place(shape, rect.X1 * sx - inflate, rect.Y1 * sy - inflate,
            Math.Max(3, rect.W * sx + inflate * 2), Math.Max(3, rect.H * sy + inflate * 2));
        shape.Visibility = Visibility.Visible;
    }
}
