using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace DepotTithe.App.Views;

internal static class DarkTitleBarHelper
{
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_BORDER_COLOR = 34;
    private const int DWMWA_CAPTION_COLOR = 35;

    // COLORREF is 0x00BBGGRR:
    // #181A1F -> 0x001F1A18 (seamless match to TopBarSurface)
    // #262A33 -> 0x00332A26 (seamless match to HairlineBorder)
    private const int GraphiteCaptionColorRef = 0x001F1A18;
    private const int HairlineBorderColorRef = 0x00332A26;

    public static void Apply(Window window)
    {
        IntPtr hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        try
        {
            int enabled = 1;
            _ = DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref enabled, sizeof(int));

            int caption = GraphiteCaptionColorRef;
            _ = DwmSetWindowAttribute(hwnd, DWMWA_CAPTION_COLOR, ref caption, sizeof(int));

            int border = HairlineBorderColorRef;
            _ = DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref border, sizeof(int));
        }
        catch (Exception)
        {
            // Non-critical styling fallback on older Windows builds.
        }
    }

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);
}
