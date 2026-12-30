using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace EBike.App;

/// <summary>Fixed-capacity buffer keeping the newest points.</summary>
internal sealed class RingBuffer
{
    private readonly double[] _x;
    private readonly double[] _y;
    private int _head;

    public RingBuffer(int capacity)
    {
        _x = new double[capacity];
        _y = new double[capacity];
    }

    public int Count { get; private set; }

    public void Add(double x, double y)
    {
        _x[_head] = x;
        _y[_head] = y;
        _head = (_head + 1) % _x.Length;
        if (Count < _x.Length) Count++;
    }

    public void Clear()
    {
        _head = 0;
        Count = 0;
    }

    /// <summary>Logical index 0 = oldest stored point.</summary>
    public (double X, double Y) Get(int logicalIndex)
    {
        int oldest = ((_head - Count) % _x.Length + _x.Length) % _x.Length;
        int i = (oldest + logicalIndex) % _x.Length;
        return (_x[i], _y[i]);
    }
}

public sealed class ChartSeries
{
    internal RingBuffer Buffer { get; } = new(8000);

    public string Name { get; init; } = "";

    public Color Color { get; init; } = Colors.White;

    public string Unit { get; init; } = "";

    public void Add(double x, double y) => Buffer.Add(x, y);

    public void Clear() => Buffer.Clear();

    public double? LastValue => Buffer.Count > 0 ? Buffer.Get(Buffer.Count - 1).Y : null;
}

/// <summary>
/// Lightweight oscilloscope-style strip chart drawn directly with DrawingContext.
/// X is time in seconds; the visible window is [latest - WindowSeconds, latest].
/// </summary>
public sealed class ScopeChart : FrameworkElement
{
    private static readonly Brush Background = Frozen(new SolidColorBrush(Color.FromRgb(0x1B, 0x1E, 0x25)));
    private static readonly Pen BorderPen = Frozen(new Pen(new SolidColorBrush(Color.FromRgb(0x2C, 0x33, 0x40)), 1.0));
    private static readonly Pen GridPen = Frozen(new Pen(new SolidColorBrush(Color.FromRgb(0x27, 0x2D, 0x38)), 1.0));
    private static readonly Brush TitleBrush = Frozen(new SolidColorBrush(Color.FromRgb(0xD5, 0xDA, 0xE3)));
    private static readonly Brush LabelBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x7E, 0x88, 0x99)));
    private static readonly Brush HintBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x60, 0x69, 0x78)));

    private static readonly Typeface TitleFace = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    private static readonly Typeface TextFace = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

    public string Title { get; set; } = "";

    /// <summary>Visible time span in seconds.</summary>
    public double WindowSeconds { get; set; } = 10.0;

    public List<ChartSeries> Series { get; } = new();

    public void AddSeries(string name, Color color, string unit = "")
    {
        Series.Add(new ChartSeries { Name = name, Color = color, Unit = unit });
    }

    public void AddPoint(int seriesIndex, double x, double y) => Series[seriesIndex].Add(x, y);

    public void Clear()
    {
        foreach (var s in Series) s.Clear();
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 40 || h < 30) return;

        dc.DrawRectangle(Background, null, new Rect(0, 0, w, h));
        dc.DrawRectangle(null, BorderPen, new Rect(0.5, 0.5, w - 1.0, h - 1.0));

        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var title = new FormattedText(Title, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, TitleFace, 12.5, TitleBrush, dpi);
        dc.DrawText(title, new Point(10, 6));

        double left = 58, right = w - 12, top = 28, bottom = h - 20;

        // Latest X = right edge of the window.
        double xMax = double.NegativeInfinity;
        foreach (var s in Series)
        {
            if (s.Buffer.Count == 0) continue;
            var last = s.Buffer.Get(s.Buffer.Count - 1);
            if (last.X > xMax) xMax = last.X;
        }

        if (double.IsNegativeInfinity(xMax))
        {
            DrawCentered(dc, "尚無資料", w / 2, h / 2, HintBrush, dpi);
            return;
        }

        double window = Math.Max(0.001, WindowSeconds);
        double xMin = xMax - window;

        // Y range over the visible window.
        double yMin = double.PositiveInfinity, yMax = double.NegativeInfinity;
        foreach (var s in Series)
        {
            for (int i = 0; i < s.Buffer.Count; i++)
            {
                var (x, y) = s.Buffer.Get(i);
                if (x < xMin) continue;
                if (y < yMin) yMin = y;
                if (y > yMax) yMax = y;
            }
        }

        if (double.IsInfinity(yMin) || double.IsInfinity(yMax))
        {
            DrawCentered(dc, "尚無資料", w / 2, h / 2, HintBrush, dpi);
            return;
        }

        if (yMax - yMin < 1e-9)
        {
            yMin -= 1.0;
            yMax += 1.0;
        }
        else
        {
            double pad = (yMax - yMin) * 0.08;
            yMin -= pad;
            yMax += pad;
        }

        // Keep the zero line visible when data sits close to zero.
        if (yMin > 0 && yMin < (yMax - yMin) * 0.3) yMin = 0;
        if (yMax < 0 && yMax > (yMin - yMax) * 0.3) yMax = 0;

        double xScale = (right - left) / (xMax - xMin);
        double yScale = (bottom - top) / (yMax - yMin);

        // Horizontal grid + Y labels.
        const int divisions = 4;
        for (int k = 0; k <= divisions; k++)
        {
            double y = top + (bottom - top) * k / divisions;
            dc.DrawLine(GridPen, new Point(left, y), new Point(right, y));

            double value = yMax - (yMax - yMin) * k / divisions;
            var label = new FormattedText(FormatAxis(value), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, TextFace, 10.5, LabelBrush, dpi);
            dc.DrawText(label, new Point(left - 6 - label.Width, y - label.Height / 2));
        }

        // X labels (window edges).
        var xl = new FormattedText(FormatTime(xMin), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, TextFace, 10.5, LabelBrush, dpi);
        dc.DrawText(xl, new Point(left, bottom + 4));
        var xr = new FormattedText(FormatTime(xMax), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, TextFace, 10.5, LabelBrush, dpi);
        dc.DrawText(xr, new Point(right - xr.Width, bottom + 4));

        // Series polylines.
        foreach (var s in Series)
        {
            if (s.Buffer.Count == 0) continue;

            var geometry = new StreamGeometry();
            using (var ctx = geometry.Open())
            {
                bool started = false;
                double lastScreenX = double.NegativeInfinity;

                for (int i = 0; i < s.Buffer.Count; i++)
                {
                    var (x, y) = s.Buffer.Get(i);
                    if (x < xMin) continue;

                    double sx = left + (x - xMin) * xScale;
                    double sy = bottom - (y - yMin) * yScale;

                    if (!started)
                    {
                        ctx.BeginFigure(new Point(sx, sy), isFilled: false, isClosed: false);
                        started = true;
                        lastScreenX = sx;
                    }
                    else if (sx - lastScreenX >= 0.5)
                    {
                        ctx.LineTo(new Point(sx, sy), isStroked: true, isSmoothJoin: false);
                        lastScreenX = sx;
                    }
                }
            }

            geometry.Freeze();
            var pen = new Pen(new SolidColorBrush(s.Color), 1.6);
            pen.Freeze();
            dc.DrawGeometry(null, pen, geometry);
        }

        // Legend (top right): colour swatch + name + latest value.
        double legendX = right;
        foreach (var s in Series)
        {
            string text = s.LastValue is { } v
                ? $"{s.Name}  {FormatAxis(v)}{(s.Unit.Length > 0 ? " " + s.Unit : "")}"
                : $"{s.Name}  —";

            var ft = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, TextFace, 11, new SolidColorBrush(s.Color), dpi);
            legendX -= ft.Width + 14;
            double y = 9;

            var swatch = new Pen(new SolidColorBrush(s.Color), 2.0);
            dc.DrawLine(swatch, new Point(legendX, y + ft.Height / 2), new Point(legendX + 9, y + ft.Height / 2));
            dc.DrawText(ft, new Point(legendX + 14, y));
            legendX -= 8;
        }
    }

    private static void DrawCentered(DrawingContext dc, string text, double cx, double cy, Brush brush, double dpi)
    {
        var ft = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, TextFace, 12, brush, dpi);
        dc.DrawText(ft, new Point(cx - ft.Width / 2, cy - ft.Height / 2));
    }

    private static string FormatAxis(double v)
    {
        double a = Math.Abs(v);
        if (a >= 10000) return v.ToString("0", CultureInfo.InvariantCulture);
        if (a >= 100) return v.ToString("0", CultureInfo.InvariantCulture);
        if (a >= 1) return v.ToString("0.##", CultureInfo.InvariantCulture);
        return v.ToString("0.###", CultureInfo.InvariantCulture);
    }

    private static string FormatTime(double seconds) => seconds.ToString("0.0", CultureInfo.InvariantCulture) + " s";

    private static T Frozen<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }
}
