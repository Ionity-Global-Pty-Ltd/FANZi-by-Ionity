using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Fanzi.FanControl.Controls;

/// <summary>One timestamped value of a chart series.</summary>
public readonly record struct ChartPoint(DateTime TimeUtc, double Value);

/// <summary>v15.0.5: a vertical marker/annotation on a <see cref="MetricsChart"/> (peak, top app, event).</summary>
public sealed record ChartMarker(DateTime TimeUtc, string Label, string ColorHex = "#FBBF24", bool Dashed = true);

/// <summary>One coloured line/area of a <see cref="MetricsChart"/>.</summary>
public sealed class ChartSeries
{
    public ChartSeries(string name, string colorHex, IReadOnlyList<ChartPoint> points, bool fill = true)
    {
        Name = name;
        ColorHex = colorHex;
        Points = points;
        Fill = fill;
    }

    public string Name { get; }
    public string ColorHex { get; }
    public IReadOnlyList<ChartPoint> Points { get; }
    public bool Fill { get; }
}

/// <summary>
/// v15: lightweight multi-series time chart drawn directly in <see cref="Render"/> (same approach as
/// ThermalHistoryChart, no chart library). Used for the 60-minute network usage timeline and the GPU
/// utilisation / VRAM history. Bind <see cref="Series"/> to a fresh list after every refresh.
/// </summary>
public sealed class MetricsChart : Control
{
    public static readonly StyledProperty<IReadOnlyList<ChartSeries>?> SeriesProperty =
        AvaloniaProperty.Register<MetricsChart, IReadOnlyList<ChartSeries>?>(nameof(Series));

    public static readonly StyledProperty<string?> TitleProperty =
        AvaloniaProperty.Register<MetricsChart, string?>(nameof(Title));

    /// <summary>"bytes", "percent" or "mb" - controls axis + legend formatting.</summary>
    public static readonly StyledProperty<string> ValueFormatProperty =
        AvaloniaProperty.Register<MetricsChart, string>(nameof(ValueFormat), "bytes");

    public static readonly StyledProperty<DateTime?> WindowStartUtcProperty =
        AvaloniaProperty.Register<MetricsChart, DateTime?>(nameof(WindowStartUtc));

    public static readonly StyledProperty<DateTime?> WindowEndUtcProperty =
        AvaloniaProperty.Register<MetricsChart, DateTime?>(nameof(WindowEndUtc));

    public static readonly StyledProperty<string> EmptyTextProperty =
        AvaloniaProperty.Register<MetricsChart, string>(nameof(EmptyText), "Waiting for samples...");

    /// <summary>Optional vertical markers with labels (peak download/upload, top app, events).</summary>
    public static readonly StyledProperty<IReadOnlyList<ChartMarker>?> MarkersProperty =
        AvaloniaProperty.Register<MetricsChart, IReadOnlyList<ChartMarker>?>(nameof(Markers));

    public IReadOnlyList<ChartMarker>? Markers
    {
        get => GetValue(MarkersProperty);
        set => SetValue(MarkersProperty, value);
    }

    public IReadOnlyList<ChartSeries>? Series
    {
        get => GetValue(SeriesProperty);
        set => SetValue(SeriesProperty, value);
    }

    public string? Title
    {
        get => GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string ValueFormat
    {
        get => GetValue(ValueFormatProperty);
        set => SetValue(ValueFormatProperty, value);
    }

    public DateTime? WindowStartUtc
    {
        get => GetValue(WindowStartUtcProperty);
        set => SetValue(WindowStartUtcProperty, value);
    }

    public DateTime? WindowEndUtc
    {
        get => GetValue(WindowEndUtcProperty);
        set => SetValue(WindowEndUtcProperty, value);
    }

    public string EmptyText
    {
        get => GetValue(EmptyTextProperty);
        set => SetValue(EmptyTextProperty, value);
    }

    static MetricsChart()
    {
        AffectsRender<MetricsChart>(SeriesProperty, TitleProperty, ValueFormatProperty,
            WindowStartUtcProperty, WindowEndUtcProperty, EmptyTextProperty, MarkersProperty);
    }

    // Instances (not static): Avalonia brushes, pens and typefaces must be created on the UI thread.
    private readonly IBrush BackgroundBrush = new SolidColorBrush(Color.Parse("#99060D1A"));
    private readonly IPen BorderPen = new Pen(new SolidColorBrush(Color.Parse("#192B4A")), 1);
    private readonly IPen GridPen = new Pen(new SolidColorBrush(Color.Parse("#16253F")), 1);
    private readonly IPen FaintPen = new Pen(new SolidColorBrush(Color.Parse("#12203A")), 1, new DashStyle(new double[] { 2, 4 }, 0));
    private readonly IBrush LabelBrush = new SolidColorBrush(Color.Parse("#7C9DBF"));
    private readonly IBrush TitleBrush = new SolidColorBrush(Color.Parse("#D6E6FA"));
    private readonly Typeface Regular = new(FontFamily.Parse("Inter, Segoe UI, sans-serif"), FontStyle.Normal, FontWeight.Normal);
    private readonly Typeface Bold = new(FontFamily.Parse("Inter, Segoe UI, sans-serif"), FontStyle.Normal, FontWeight.Bold);

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var bounds = new Rect(Bounds.Size);
        if (bounds.Width < 40 || bounds.Height < 30) return;

        context.DrawRectangle(BackgroundBrush, BorderPen, bounds.Deflate(0.5), 8, 8);

        var series = (Series ?? Array.Empty<ChartSeries>()).Where(s => s is not null).ToList();
        var allPoints = series.SelectMany(s => s.Points).ToList();
        DateTime start = WindowStartUtc ?? (allPoints.Count > 0 ? allPoints.Min(p => p.TimeUtc) : DateTime.UtcNow.AddMinutes(-60));
        DateTime end = WindowEndUtc ?? (allPoints.Count > 0 ? allPoints.Max(p => p.TimeUtc) : DateTime.UtcNow);
        if (end <= start) end = start.AddMinutes(1);

        double top = 8, bottom = bounds.Bottom - 22, left = 52, right = bounds.Right - 10;
        if (Title is { Length: > 0 })
        {
            var title = Text(Title, 11, Bold, TitleBrush);
            context.DrawText(title, new Point(10, 6));
            top = 24;
        }
        // Legend (top-right).
        double legendX = bounds.Right - 10;
        for (int i = series.Count - 1; i >= 0; i--)
        {
            var s = series[i];
            // Legend shows the series name only: summing percent/VRAM minutes would be a meaningless number.
            var ft = Text(s.Name, 10, Regular, new SolidColorBrush(ParseColor(s.ColorHex)));
            legendX -= ft.Width;
            if (legendX < left + 40) break;
            context.DrawText(ft, new Point(legendX, 6));
            var swatch = new Rect(legendX - 12, 10, 8, 8);
            context.DrawRectangle(new SolidColorBrush(ParseColor(s.ColorHex)), null, swatch, 2, 2);
            legendX -= 22;
        }

        var plot = new Rect(left, top, Math.Max(1, right - left), Math.Max(1, bottom - top));
        double max = allPoints.Count > 0 ? allPoints.Max(p => p.Value) : 0;
        if (max <= 0) max = 1;
        // Round the axis maximum up to a friendly step.
        double step = NiceStep(max / 3.0);
        max = Math.Ceiling(max / step) * step;

        // Horizontal grid + value labels.
        for (double v = 0; v <= max + step * 0.01; v += step)
        {
            double y = Math.Round(plot.Bottom - v / max * plot.Height) + 0.5;
            context.DrawLine(v == 0 ? GridPen : FaintPen, new Point(plot.Left, y), new Point(plot.Right, y));
            var label = Text(FormatValue(v, ValueFormat), 9.5, Regular, LabelBrush);
            context.DrawText(label, new Point(plot.Left - 6 - label.Width, y - label.Height / 2));
        }

        // Vertical grid + local-time labels (5 ticks).
        var span = end - start;
        for (int i = 0; i <= 4; i++)
        {
            double fraction = i / 4.0;
            double x = Math.Round(plot.Left + fraction * plot.Width) + 0.5;
            if (i > 0 && i < 4) context.DrawLine(FaintPen, new Point(x, plot.Top), new Point(x, plot.Bottom));
            string stamp = start.AddTicks((long)(span.Ticks * fraction)).ToLocalTime().ToString(span.TotalHours >= 23.9 ? "HH:mm" : "HH:mm", CultureInfo.InvariantCulture);
            var label = Text(stamp, 9.5, Regular, LabelBrush);
            double lx = Math.Clamp(x - label.Width / 2, plot.Left, plot.Right - label.Width);
            context.DrawText(label, new Point(lx, plot.Bottom + 5));
        }

        if (allPoints.Count == 0 || allPoints.All(p => p.Value <= 0))
        {
            var empty = Text(EmptyText ?? "Waiting for samples...", 11, Regular, LabelBrush);
            context.DrawText(empty, new Point(plot.Center.X - empty.Width / 2, plot.Center.Y - empty.Height / 2));
            return;
        }

        foreach (var s in series.OrderBy(s => s.Fill ? 0 : 1))
        {
            if (s.Points.Count == 0) continue;
            var color = ParseColor(s.ColorHex);
            var ordered = s.Points.OrderBy(p => p.TimeUtc).ToList();

            double X(DateTime t) => plot.Left + (t - start).Ticks / (double)span.Ticks * plot.Width;
            double Y(double v) => plot.Bottom - Math.Clamp(v / max, 0, 1) * plot.Height;

            // Build a smooth-ish polyline; area fill closes along the baseline.
            if (s.Fill)
            {
                // Clamp to plot horizontally: the first point extends to the left edge and the last to the right edge.
                var first = ordered[0];
                var last = ordered[^1];
                var geo = new StreamGeometry();
                using (var g = geo.Open())
                {
                    g.BeginFigure(new Point(plot.Left, plot.Bottom), true);
                    g.LineTo(new Point(plot.Left, Y(first.Value)));
                    foreach (var p in ordered) g.LineTo(new Point(X(p.TimeUtc), Y(p.Value)));
                    g.LineTo(new Point(plot.Right, Y(last.Value)));
                    g.LineTo(new Point(plot.Right, plot.Bottom));
                    g.EndFigure(true);
                }
                var fillBrush = new LinearGradientBrush
                {
                    StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                    EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                    GradientStops =
                    {
                        new GradientStop(WithAlpha(color, 0.42), 0),
                        new GradientStop(WithAlpha(color, 0.04), 1),
                    },
                };
                context.DrawGeometry(fillBrush, null, geo);
            }

            var line = new StreamGeometry();
            using (var g = line.Open())
            {
                bool started = false;
                foreach (var p in ordered)
                {
                    var pt = new Point(X(p.TimeUtc), Y(p.Value));
                    if (!started) { g.BeginFigure(pt, false); started = true; }
                    else g.LineTo(pt);
                }
                if (started) g.EndFigure(false);
            }
            context.DrawGeometry(null, new Pen(new SolidColorBrush(WithAlpha(color, 0.30)), 5), line);
            context.DrawGeometry(null, new Pen(new SolidColorBrush(color), 1.8), line);
        }

        // v15.0.5: vertical markers with labels (peak download/upload, top app, events), clamped into the plot.
        var markers = Markers?
            .Where(m => m is not null && m.TimeUtc >= start.AddSeconds(-1) && m.TimeUtc <= end.AddSeconds(1))
            .OrderBy(m => m.TimeUtc)
            .Take(6)
            .ToList();
        if (markers is { Count: > 0 })
        {
            double lastLabelRight = double.NegativeInfinity;
            foreach (var m in markers)
            {
                var color = ParseColor(m.ColorHex);
                double fraction = Math.Clamp((m.TimeUtc - start).Ticks / (double)Math.Max(1, span.Ticks), 0, 1);
                double x = Math.Round(plot.Left + fraction * plot.Width) + 0.5;
                var pen = new Pen(new SolidColorBrush(WithAlpha(color, 0.75)), 1.2,
                    m.Dashed ? new DashStyle(new double[] { 4, 3 }, 0) : null);
                context.DrawLine(pen, new Point(x, plot.Top + 2), new Point(x, plot.Bottom));
                // Small diamond at the top of the marker line.
                var geo = new StreamGeometry();
                using (var g = geo.Open())
                {
                    g.BeginFigure(new Point(x, plot.Top), true);
                    g.LineTo(new Point(x + 4, plot.Top + 5));
                    g.LineTo(new Point(x, plot.Top + 10));
                    g.LineTo(new Point(x - 4, plot.Top + 5));
                    g.EndFigure(true);
                }
                context.DrawGeometry(new SolidColorBrush(color), null, geo);

                if (string.IsNullOrWhiteSpace(m.Label)) continue;
                var labelText = Text(m.Label, 9, Bold, new SolidColorBrush(color));
                double lx = Math.Clamp(x + 4, plot.Left + 2, plot.Right - labelText.Width - 2);
                if (lx < lastLabelRight + 4) lx = Math.Min(plot.Right - labelText.Width - 2, lastLabelRight + 6);
                double ly = plot.Top + 12;
                var bg = new Rect(lx - 2, ly - 1, labelText.Width + 4, labelText.Height + 2);
                context.DrawRectangle(new SolidColorBrush(Color.Parse("#CC060D1A")), null, bg, 3, 3);
                context.DrawText(labelText, new Point(lx, ly));
                lastLabelRight = lx + labelText.Width;
            }
        }
    }

    internal static string FormatValue(double value, string format)
    {
        if (double.IsNaN(value) || double.IsInfinity(value)) value = 0;
        switch ((format ?? "bytes").ToLowerInvariant())
        {
            case "bytes":
                if (value < 1024) return value.ToString("F0", CultureInfo.InvariantCulture) + " B";
                if (value < 1024 * 1024) return (value / 1024).ToString("F1", CultureInfo.InvariantCulture) + " KB";
                if (value < 1024 * 1024 * 1024) return (value / 1024 / 1024).ToString("F2", CultureInfo.InvariantCulture) + " MB";
                return (value / 1024 / 1024 / 1024).ToString("F2", CultureInfo.InvariantCulture) + " GB";
            case "percent":
                return value.ToString("F0", CultureInfo.InvariantCulture) + "%";
            case "mb":
                if (value >= 1024) return (value / 1024).ToString("F1", CultureInfo.InvariantCulture) + " GB";
                return value.ToString("F0", CultureInfo.InvariantCulture) + " MB";
            default:
                return value.ToString("F0", CultureInfo.InvariantCulture);
        }
    }

    private static double NiceStep(double raw)
    {
        if (raw <= 0 || double.IsNaN(raw) || double.IsInfinity(raw)) return 1;
        double magnitude = Math.Pow(10, Math.Floor(Math.Log10(raw)));
        double normalized = raw / magnitude;
        double nice = normalized <= 1 ? 1 : normalized <= 2 ? 2 : normalized <= 2.5 ? 2.5 : normalized <= 5 ? 5 : 10;
        return nice * magnitude;
    }

    private static Color ParseColor(string hex)
    {
        try { return Color.Parse(string.IsNullOrWhiteSpace(hex) ? "#38BDF8" : hex); }
        catch { return Color.Parse("#38BDF8"); }
    }

    private static Color WithAlpha(Color c, double alpha) =>
        Color.FromArgb((byte)Math.Clamp(alpha * 255, 0, 255), c.R, c.G, c.B);

    private static FormattedText Text(string text, double size, Typeface typeface, IBrush brush) =>
        new(text ?? string.Empty, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, size, brush);
}
