using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using FfmpegGui.Core;

namespace FfmpegGui.App;

/// <summary>Шкала времени: деления, готовые клипы, маркеры начала и конца, положение просмотра.</summary>
public sealed class TimelineControl : FrameworkElement
{
    static readonly Brush Back = Frozen(new SolidColorBrush(Color.FromRgb(0x26, 0x26, 0x26)));
    static readonly Brush ClipBrush = Frozen(new SolidColorBrush(Color.FromArgb(0xAA, 0x3A, 0x8F, 0xE0)));
    static readonly Brush PendingBrush = Frozen(new SolidColorBrush(Color.FromArgb(0x66, 0x4C, 0xC2, 0x5A)));
    static readonly Pen TickPen = FrozenPen(Colors.Gray, 1);
    static readonly Pen StartPen = FrozenPen(Colors.LimeGreen, 2);
    static readonly Pen EndPen = FrozenPen(Colors.OrangeRed, 2);
    static readonly Pen HeadPen = FrozenPen(Colors.White, 2);

    static T Frozen<T>(T f) where T : Freezable { f.Freeze(); return f; }
    static Pen FrozenPen(Color c, double w) { var p = new Pen(new SolidColorBrush(c), w); p.Freeze(); return p; }

    double _duration = 1, _position;
    List<(double S, double E)> _clips = new();
    double? _pStart, _pEnd;

    public event Action<double>? PositionChanged;

    public double Duration
    {
        get => _duration;
        set { _duration = Math.Max(0.1, value); InvalidateVisual(); }
    }

    public double Position
    {
        get => _position;
        set { _position = Math.Clamp(value, 0, _duration); InvalidateVisual(); }
    }

    public double? PendingStart { get => _pStart; set { _pStart = value; InvalidateVisual(); } }
    public double? PendingEnd { get => _pEnd; set { _pEnd = value; InvalidateVisual(); } }

    public void SetClips(IEnumerable<(double S, double E)> clips)
    {
        _clips = clips.ToList();
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 2 || h < 2) return;
        dc.DrawRectangle(Back, null, new Rect(0, 0, w, h));
        double X(double t) => t / _duration * w;

        var ppd = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var steps = new double[] { 1, 2, 5, 10, 15, 30, 60, 120, 300, 600, 900, 1800, 3600, 7200 };
        var step = steps.FirstOrDefault(s => _duration / s <= Math.Max(2, w / 70));
        if (step == 0) step = 7200;
        for (var t = 0.0; t <= _duration + 0.001; t += step)
        {
            var x = X(t);
            dc.DrawLine(TickPen, new Point(x, 0), new Point(x, 9));
            var ft = new FormattedText(TimeText.Short(t), CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface("Segoe UI"), 10, Brushes.LightGray, ppd);
            dc.DrawText(ft, new Point(Math.Min(x + 2, Math.Max(0, w - ft.Width - 1)), 9));
        }

        foreach (var (s, e) in _clips)
            dc.DrawRectangle(ClipBrush, null, new Rect(X(s), 26, Math.Max(2, X(e) - X(s)), h - 26));
        if (_pStart is { } ps && _pEnd is { } pe)
            dc.DrawRectangle(PendingBrush, null, new Rect(X(ps), 26, Math.Max(2, X(pe) - X(ps)), h - 26));
        if (_pStart is { } a) dc.DrawLine(StartPen, new Point(X(a), 0), new Point(X(a), h));
        if (_pEnd is { } b) dc.DrawLine(EndPen, new Point(X(b), 0), new Point(X(b), h));
        dc.DrawLine(HeadPen, new Point(X(_position), 0), new Point(X(_position), h));
    }

    void SetFromMouse(MouseEventArgs e)
    {
        var x = e.GetPosition(this).X;
        Position = ActualWidth > 0 ? x / ActualWidth * _duration : 0;
        PositionChanged?.Invoke(_position);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        CaptureMouse();
        SetFromMouse(e);
        base.OnMouseLeftButtonDown(e);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (IsMouseCaptured) SetFromMouse(e);
        base.OnMouseMove(e);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        ReleaseMouseCapture();
        base.OnMouseLeftButtonUp(e);
    }
}
