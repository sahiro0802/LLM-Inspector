using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace LlmInspector.App.Controls;

public sealed record ChartSeries(string Label, IReadOnlyList<double> Values, Color Color, double MaxValue = 100.0);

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

    public static readonly StyledProperty<int> MaxPointsProperty =
        AvaloniaProperty.Register<TimeSeriesChartControl, int>(nameof(MaxPoints), 60);

    static TimeSeriesChartControl()
    {
        AffectsRender<TimeSeriesChartControl>(SeriesProperty, GridBrushProperty, BorderLineBrushProperty, MaxPointsProperty);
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

    public int MaxPoints
    {
        get => GetValue(MaxPointsProperty);
        set => SetValue(MaxPointsProperty, value);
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

        int maxPoints = Math.Max(10, MaxPoints);
        double stepX = bounds.Width / (maxPoints - 1);

        foreach (ChartSeries series in seriesList)
        {
            if (series.Values.Count < 2)
            {
                continue;
            }

            double maxVal = series.MaxValue > 0 ? series.MaxValue : 100.0;
            int count = Math.Min(series.Values.Count, maxPoints);
            int startIdx = series.Values.Count - count;
            int xOffset = maxPoints - count;

            var geometry = new StreamGeometry();
            using (StreamGeometryContext ctx = geometry.Open())
            {
                bool penDown = false;
                for (int i = 0; i < count; i++)
                {
                    double raw = series.Values[startIdx + i];
                    if (double.IsNaN(raw) || double.IsInfinity(raw))
                    {
                        penDown = false;
                        continue;
                    }

                    double v = Math.Clamp(raw, 0.0, maxVal);
                    double x = (xOffset + i) * stepX;
                    double y = bounds.Height - (v / maxVal) * (bounds.Height - 4) - 2;
                    var pt = new Point(x, y);
                    if (!penDown)
                    {
                        ctx.BeginFigure(pt, false);
                        penDown = true;
                    }
                    else
                    {
                        ctx.LineTo(pt);
                    }
                }
            }

            var linePen = new Pen(new SolidColorBrush(series.Color), 1.75);
            context.DrawGeometry(null, linePen, geometry);
        }
    }
}
