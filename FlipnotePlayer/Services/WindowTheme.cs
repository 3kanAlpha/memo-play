using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace FlipnotePlayer.Services;

internal static class WindowTheme
{
    private const int ImmersiveDarkMode = 20;
    private const int ImmersiveDarkModeBefore20H1 = 19;

    public static void UseDarkTitleBar(Window window)
    {
        window.SourceInitialized += (_, _) =>
        {
            nint handle = new WindowInteropHelper(window).Handle;
            int enabled = 1;
            int result = DwmSetWindowAttribute(handle, ImmersiveDarkMode, ref enabled, sizeof(int));
            if (result != 0)
                DwmSetWindowAttribute(handle, ImmersiveDarkModeBefore20H1, ref enabled, sizeof(int));
        };
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint windowHandle, int attribute, ref int value, int valueSize);
}
