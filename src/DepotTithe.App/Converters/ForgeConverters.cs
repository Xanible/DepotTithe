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

public sealed class BadgeBrushConverter : IValueConverter
{
    private static readonly SolidColorBrush SuccessFg = CreateFrozen("#5BA87A");
    private static readonly SolidColorBrush SuccessBg = CreateFrozen("#13261C");
    private static readonly SolidColorBrush WarningFg = CreateFrozen("#E0A53A");
    private static readonly SolidColorBrush WarningBg = CreateFrozen("#2B2111");
    private static readonly SolidColorBrush DangerFg = CreateFrozen("#E04652");
    private static readonly SolidColorBrush DangerBg = CreateFrozen("#2E1418");
    private static readonly SolidColorBrush NeutralFg = CreateFrozen("#D4A03C");
    private static readonly SolidColorBrush NeutralBg = CreateFrozen("#10141B");
    private static readonly SolidColorBrush InfoFg = CreateFrozen("#9AA5B4");

    public bool IsBackground { get; set; }

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        return value switch
        {
            "Success" => IsBackground ? SuccessBg : SuccessFg,
            "Warning" => IsBackground ? WarningBg : WarningFg,
            "Danger" => IsBackground ? DangerBg : DangerFg,
            PreflightCheckStatus.Passed => IsBackground ? SuccessBg : SuccessFg,
            PreflightCheckStatus.Warning => IsBackground ? WarningBg : WarningFg,
            PreflightCheckStatus.Blocked => IsBackground ? DangerBg : DangerFg,
            SteamDiagnosticSeverity.Info => IsBackground ? NeutralBg : InfoFg,
            SteamDiagnosticSeverity.Warning => IsBackground ? WarningBg : WarningFg,
            SteamDiagnosticSeverity.Error => IsBackground ? DangerBg : DangerFg,
            bool b => b
                ? (IsBackground ? SuccessBg : SuccessFg)
                : (IsBackground ? DangerBg : DangerFg),
            _ => IsBackground ? NeutralBg : NeutralFg,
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
