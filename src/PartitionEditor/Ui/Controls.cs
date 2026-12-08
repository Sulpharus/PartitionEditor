using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using PartitionEditor.Core;

namespace PartitionEditor.Ui;

/// <summary>"FsNtfs" → the palette brush "B.FsNtfs".</summary>
public sealed class ColorKeyToBrush : IValueConverter
{
    public static Brush Get(string key) => Application.Current.TryFindResource("B." + key) as Brush ?? Brushes.Gray;
    public object Convert(object value, Type t, object p, CultureInfo c) => Get(value as string ?? "FsRaw");
    public object ConvertBack(object v, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}

public sealed class SizeBoth : IValueConverter
{
    public static readonly SizeBoth Instance = new();
    public object Convert(object value, Type t, object p, CultureInfo c) => value is long l ? Units.FormatBoth(l) : "";
    public object ConvertBack(object v, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}

/// <summary>(fraction, width) → fraction × width.</summary>
public sealed class FractionWidth : IMultiValueConverter
{
    public static readonly FractionWidth Instance = new();
    public object Convert(object[] v, Type t, object p, CultureInfo c) =>
        v.Length == 2 && v[0] is double f && v[1] is double w ? Math.Max(0, f * w) : 0.0;
    public object[] ConvertBack(object v, Type[] t, object p, CultureInfo c) => throw new NotSupportedException();
}

public sealed class BoolToVisibility : IValueConverter
{
    public bool Invert { get; set; }
    public object Convert(object value, Type t, object p, CultureInfo c) => (value is true) ^ Invert ? Visibility.Visible : Visibility.Collapsed;
    public object ConvertBack(object v, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}

public sealed class NullToVisibility : IValueConverter
{
    public bool Invert { get; set; }
    public object Convert(object? value, Type t, object p, CultureInfo c) => (value != null && value is not "") ^ Invert ? Visibility.Visible : Visibility.Collapsed;
    public object ConvertBack(object v, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}

public sealed class HealthToBrush : IValueConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c) => (value as string) switch
    {
        "Healthy" => ColorKeyToBrush.Get("Success"),
        "Warning" => ColorKeyToBrush.Get("Warning"),
        "Unhealthy" => ColorKeyToBrush.Get("Danger"),
        _ => ColorKeyToBrush.Get("TextMuted"),
    };
    public object ConvertBack(object v, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}

/// <summary>
/// Lays children out horizontally in proportion to <see cref="MapSegment.Size"/>, but never narrower than
/// <see cref="MinItemWidth"/> — otherwise a 16 MiB MSR partition on a 4 TB disk would be invisible.
/// </summary>
public sealed class MapPanel : Panel
{
    public double MinItemWidth { get; set; } = 64;

    private double[] Widths(double available)
    {
        int n = InternalChildren.Count;
        var sizes = new double[n];
        for (int i = 0; i < n; i++)
            sizes[i] = InternalChildren[i] is FrameworkElement { DataContext: MapSegment s } ? Math.Max(1, s.Size) : 1;
        var widths = new double[n];
        if (n == 0 || double.IsInfinity(available)) return widths;
        if (n * MinItemWidth >= available)
        {
            for (int i = 0; i < n; i++) widths[i] = available / n;
            return widths;
        }
        var fixedMin = new bool[n];
        for (int iter = 0; iter < n; iter++)
        {
            double remainingW = available - fixedMin.Count(f => f) * MinItemWidth;
            double remainingS = 0;
            for (int i = 0; i < n; i++) if (!fixedMin[i]) remainingS += sizes[i];
            bool changed = false;
            for (int i = 0; i < n; i++)
            {
                if (fixedMin[i]) { widths[i] = MinItemWidth; continue; }
                widths[i] = remainingW * sizes[i] / remainingS;
                if (widths[i] < MinItemWidth) { fixedMin[i] = true; changed = true; }
            }
            if (!changed) break;
        }
        return widths;
    }

    protected override Size MeasureOverride(Size available)
    {
        var w = Widths(double.IsInfinity(available.Width) ? 800 : available.Width);
        double h = 0;
        for (int i = 0; i < InternalChildren.Count; i++)
        {
            InternalChildren[i].Measure(new Size(w[i], available.Height));
            h = Math.Max(h, InternalChildren[i].DesiredSize.Height);
        }
        return new Size(double.IsInfinity(available.Width) ? w.Sum() : available.Width, h);
    }

    protected override Size ArrangeOverride(Size final)
    {
        var w = Widths(final.Width);
        double x = 0;
        for (int i = 0; i < InternalChildren.Count; i++)
        {
            InternalChildren[i].Arrange(new Rect(x, 0, w[i], final.Height));
            x += w[i];
        }
        return final;
    }
}
