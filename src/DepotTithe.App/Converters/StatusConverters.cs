using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using DepotTithe.Core.Operations;
using DepotTithe.Core.Steam;

namespace DepotTithe.App.Converters;

public sealed class BoolToVisibilityConverter : IValueConverter
{
    public bool Invert { get; set; }

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        bool flag = value is bool b && b;
        if (Invert)
        {
            flag = !flag;
        }

        return flag ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class StatusBadgeBrushConverter : IValueConverter
{
    private static readonly SolidColorBrush SuccessFg = CreateFrozen("#3FB978");
    private static readonly SolidColorBrush SuccessBg = CreateFrozen("#14291E");
    private static readonly SolidColorBrush WarningFg = CreateFrozen("#D99B38");
    private static readonly SolidColorBrush WarningBg = CreateFrozen("#2A2213");
    private static readonly SolidColorBrush DangerFg = CreateFrozen("#DC5B63");
    private static readonly SolidColorBrush DangerBg = CreateFrozen("#2D171A");
    private static readonly SolidColorBrush AccentFg = CreateFrozen("#4FD1C5");
    private static readonly SolidColorBrush AccentBg = CreateFrozen("#182A2B");
    private static readonly SolidColorBrush MutedFg = CreateFrozen("#9EA7B4");
    private static readonly SolidColorBrush MutedBg = CreateFrozen("#21252F");

    public bool IsBackground { get; set; }

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        return value switch
        {
            "Success" => IsBackground ? SuccessBg : SuccessFg,
            "Warning" => IsBackground ? WarningBg : WarningFg,
            "Danger" => IsBackground ? DangerBg : DangerFg,
            "Accent" => IsBackground ? AccentBg : AccentFg,
            PreflightCheckStatus.Passed => IsBackground ? SuccessBg : SuccessFg,
            PreflightCheckStatus.Warning => IsBackground ? WarningBg : WarningFg,
            PreflightCheckStatus.Blocked => IsBackground ? DangerBg : DangerFg,
            SteamDiagnosticSeverity.Info => IsBackground ? MutedBg : MutedFg,
            SteamDiagnosticSeverity.Warning => IsBackground ? WarningBg : WarningFg,
            SteamDiagnosticSeverity.Error => IsBackground ? DangerBg : DangerFg,
            bool b => b
                ? (IsBackground ? SuccessBg : SuccessFg)
                : (IsBackground ? DangerBg : DangerFg),
            _ => IsBackground ? MutedBg : MutedFg,
        };
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();

    private static SolidColorBrush CreateFrozen(string hex)
    {
        SolidColorBrush brush = new((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }
}
