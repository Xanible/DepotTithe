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
    // #0B0D10 -> 0x00100D0B
    // #27303C -> 0x003C3027
    private const int ObsidianCaptionColorRef = 0x00100D0B;
    private const int SteelBorderColorRef = 0x003C3027;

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

            int caption = ObsidianCaptionColorRef;
            _ = DwmSetWindowAttribute(hwnd, DWMWA_CAPTION_COLOR, ref caption, sizeof(int));

            int border = SteelBorderColorRef;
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
