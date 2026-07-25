using System.Windows;
using System.Windows.Media;

namespace Orbit.App.Controls;

/// <summary>Minimal filled area sparkline matching the jagged green chart in Design/ux.png.</summary>
public sealed class SparklineChart : FrameworkElement
{
    public static readonly DependencyProperty PointsProperty = DependencyProperty.Register(
        nameof(Points), typeof(System.Collections.IEnumerable), typeof(SparklineChart),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, OnPointsChanged));

    public System.Collections.IEnumerable? Points
    {
        get => (System.Collections.IEnumerable?)GetValue(PointsProperty);
        set => SetValue(PointsProperty, value);
    }

    public static readonly DependencyProperty LineBrushProperty = DependencyProperty.Register(
        nameof(LineBrush), typeof(Brush), typeof(SparklineChart),
        new FrameworkPropertyMetadata(Brushes.LimeGreen, FrameworkPropertyMetadataOptions.AffectsRender));

    public Brush LineBrush
    {
        get => (Brush)GetValue(LineBrushProperty);
        set => SetValue(LineBrushProperty, value);
    }

    private static void OnPointsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is SparklineChart chart && e.OldValue is System.Collections.Specialized.INotifyCollectionChanged oldNc)
        {
            oldNc.CollectionChanged -= chart.OnCollectionChanged;
        }
        if (d is SparklineChart chart2 && e.NewValue is System.Collections.Specialized.INotifyCollectionChanged newNc)
        {
            newNc.CollectionChanged += chart2.OnCollectionChanged;
        }
    }

    private void OnCollectionChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) =>
        InvalidateVisual();

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);

        var values = Points?.Cast<object>().Select(Convert.ToDouble).ToList();
        if (values is null || values.Count < 2 || ActualWidth <= 0 || ActualHeight <= 0) return;

        var min = values.Min();
        var max = values.Max();
        var range = max - min;
        if (range == 0) range = 1;

        var stepX = ActualWidth / (values.Count - 1);

        var linePoints = new PointCollection();
        for (var i = 0; i < values.Count; i++)
        {
            var x = i * stepX;
            var normalized = (values[i] - min) / range;
            var y = ActualHeight - normalized * ActualHeight;
            linePoints.Add(new Point(x, y));
        }

        var fillGeometry = new StreamGeometry();
        using (var ctx = fillGeometry.Open())
        {
            ctx.BeginFigure(new Point(0, ActualHeight), true, true);
            foreach (var p in linePoints) ctx.LineTo(p, true, false);
            ctx.LineTo(new Point(ActualWidth, ActualHeight), true, false);
        }
        fillGeometry.Freeze();

        // Derived from LineBrush rather than hardcoded green: the fill used to be a fixed
        // #1EEF24 gradient, so a LOSING period rendered as a green gain directly under a red
        // headline percentage — the chart contradicted the number above it.
        var accent = LineBrush is SolidColorBrush solid ? solid.Color : Colors.LimeGreen;
        var fillBrush = new LinearGradientBrush(
            Color.FromArgb(140, accent.R, accent.G, accent.B),
            Color.FromArgb(0, accent.R, accent.G, accent.B),
            new Point(0, 0), new Point(0, 1));
        dc.DrawGeometry(fillBrush, null, fillGeometry);

        var lineGeometry = new StreamGeometry();
        using (var ctx = lineGeometry.Open())
        {
            ctx.BeginFigure(linePoints[0], false, false);
            for (var i = 1; i < linePoints.Count; i++) ctx.LineTo(linePoints[i], true, false);
        }
        lineGeometry.Freeze();

        dc.DrawGeometry(null, new Pen(LineBrush, 1.55) { LineJoin = PenLineJoin.Round }, lineGeometry);
    }
}
