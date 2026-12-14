using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using LlmInspector.Core.Collections;

namespace LlmInspector.App.Controls;

public sealed record ChartSeries(string Label, IReadOnlyList<ChartPoint> Values, Color Color,
    double MaxValue, DateTimeOffset EndUtc);

/// <summary>
/// Lightweight, Task-Manager-style real-time line chart rendered directly via DrawingContext.
/// </summary>
public sealed class TimeSeriesChartControl : Control
{
    public static readonly StyledProperty<IReadOnlyList<ChartSeries>?> SeriesProperty =
        AvaloniaProperty.Register<TimeSeriesChartControl, IReadOnlyList<ChartSeries>?>(nameof(Series));

    public static readonly StyledProperty<IBrush?> GridBrushProperty =
        AvaloniaProperty.Register<TimeSeriesChartControl, IBrush?>(nameof(GridBrush), new SolidColorBrush(Color.FromArgb(40, 140, 150, 165)));

    public static readonly StyledProperty<IBrush?> BorderLineBrushProperty =
        AvaloniaProperty.Register<TimeSeriesChartControl, IBrush?>(nameof(BorderLineBrush), new SolidColorBrush(Color.FromArgb(90, 120, 130, 145)));

    static TimeSeriesChartControl()
    {
        AffectsRender<TimeSeriesChartControl>(SeriesProperty, GridBrushProperty, BorderLineBrushProperty);
    }

    public IReadOnlyList<ChartSeries>? Series
    {
        get => GetValue(SeriesProperty);
        set => SetValue(SeriesProperty, value);
    }

    public IBrush? GridBrush
    {
        get => GetValue(GridBrushProperty);
        set => SetValue(GridBrushProperty, value);
    }

    public IBrush? BorderLineBrush
    {
        get => GetValue(BorderLineBrushProperty);
        set => SetValue(BorderLineBrushProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);

        Rect bounds = new(0, 0, Bounds.Width, Bounds.Height);
        if (bounds.Width < 10 || bounds.Height < 10)
        {
            return;
        }

        // Draw subtle grid lines (Task Manager style)
        var gridPen = new Pen(GridBrush ?? Brushes.Gray, 1);
        for (int i = 1; i <= 3; i++)
        {
            double y = bounds.Height * i / 4.0;
            context.DrawLine(gridPen, new Point(0, y), new Point(bounds.Width, y));
        }

        for (int i = 1; i <= 5; i++)
        {
            double x = bounds.Width * i / 6.0;
            context.DrawLine(gridPen, new Point(x, 0), new Point(x, bounds.Height));
        }

        var borderPen = new Pen(BorderLineBrush ?? Brushes.Gray, 1);
        context.DrawRectangle(null, borderPen, new Rect(0.5, 0.5, bounds.Width - 1, bounds.Height - 1));

        IReadOnlyList<ChartSeries>? seriesList = Series;
        if (seriesList is null || seriesList.Count == 0)
        {
            return;
        }

        foreach (ChartSeries series in seriesList)
        {
            if (series.Values.Count == 0)
                continue;

            double maxVal = series.MaxValue > 0 ? series.MaxValue : 100.0;
            var geometry = new StreamGeometry();
            var isolatedPoints = new List<Point>();
            using (StreamGeometryContext ctx = geometry.Open())
            {
                bool penDown = false;
                bool hasLine = false;
                ChartPoint previous = default;
                Point lastPoint = default;
                foreach (ChartPoint sample in series.Values)
                {
                    double fraction = ChartTimeline.XFraction(sample.TimestampUtc, series.EndUtc);
                    bool valid = double.IsFinite(sample.Value) && fraction >= 0 && fraction <= 1;
                    if (penDown && (!valid || !ChartTimeline.CanConnect(previous, sample)))
                    {
                        ctx.EndFigure(false);
                        if (!hasLine) isolatedPoints.Add(lastPoint);
                        penDown = false;
                    }
                    if (!valid)
                        continue;

                    double v = Math.Clamp(sample.Value, 0.0, maxVal);
                    var pt = new Point(fraction * bounds.Width,
                        bounds.Height - (v / maxVal) * (bounds.Height - 4) - 2);
                    if (!penDown)
                    {
                        ctx.BeginFigure(pt, false);
                        penDown = true;
                        hasLine = false;
                    }
                    else
                    {
                        ctx.LineTo(pt);
                        hasLine = true;
                    }
                    previous = sample;
                    lastPoint = pt;
                }
                if (penDown)
                {
                    ctx.EndFigure(false);
                    if (!hasLine) isolatedPoints.Add(lastPoint);
                }
            }

            var linePen = new Pen(new SolidColorBrush(series.Color), 1.75);
            context.DrawGeometry(null, linePen, geometry);
            foreach (Point point in isolatedPoints)
                context.DrawEllipse(linePen.Brush, null, point, 1.75, 1.75);
        }
    }
}
