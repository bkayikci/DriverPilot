using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using DriverPilot.Core.Health;
using DriverPilot.Core.Models;

namespace DriverPilot.App.Converters;

public sealed class BoolToVisibilityConverter : IValueConverter
{
    public bool Invert { get; set; }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var b = value switch
        {
            bool v => v,
            int i => i != 0,
            string s => !string.IsNullOrEmpty(s),
            null => false,
            _ => true,
        };
        if (Invert) b = !b;
        return b ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is Visibility v && (v == Visibility.Visible) != Invert;
}

public sealed class NullToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is null || (value is string s && s.Length == 0) ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>Maps health status / update severity to a semantic color.</summary>
public sealed class StatusBrushConverter : IValueConverter
{
    private static readonly Brush Ok = Frozen(0x2E, 0xA0, 0x43);
    private static readonly Brush Info = Frozen(0x38, 0x8B, 0xFD);
    private static readonly Brush Warn = Frozen(0xD2, 0x99, 0x22);
    private static readonly Brush Crit = Frozen(0xF8, 0x51, 0x49);

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value switch
    {
        HealthStatus.Ok => Ok,
        HealthStatus.Info => Info,
        HealthStatus.Warning => Warn,
        HealthStatus.Critical => Crit,
        UpdateSeverity.Critical => Crit,
        UpdateSeverity.Recommended => Info,
        UpdateSeverity.Optional => Brushes.Gray,
        DriverPilot.Core.Bios.BiosCheckLevel.Ok => Ok,
        DriverPilot.Core.Bios.BiosCheckLevel.Warning => Warn,
        DriverPilot.Core.Bios.BiosCheckLevel.Error => Crit,
        true => Ok,
        false => Crit,
        _ => Brushes.Gray,
    };

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();

    private static Brush Frozen(byte r, byte g, byte b)
    {
        var br = new SolidColorBrush(Color.FromRgb(r, g, b));
        br.Freeze();
        return br;
    }
}
