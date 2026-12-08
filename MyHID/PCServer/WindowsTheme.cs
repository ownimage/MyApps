using Microsoft.Win32;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace MyHid.PCServer;

internal static class WindowsTheme
{
    private static Color[]? _last;
    private static readonly string[] Names =
        ["Page", "Surface", "Field", "Foreground", "Border", "Hover", "Pressed", "Accent", "OnAccent"];

    public static bool IsThemeMessage(int message) => message is 0x0015 or 0x001A or 0x031A or 0x0320;

    public static void Apply(Window window)
    {
        bool highContrast = SystemParameters.HighContrast;
        bool dark = !highContrast && Registry.GetValue(
            @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
            "AppsUseLightTheme", 1) is 0;
        Color accent = SystemParameters.WindowGlassColor;
        accent.A = 255;
        Color onAccent = RelativeLuminance(accent) > 0.179 ? Colors.Black : Colors.White;
        Color[] palette = highContrast
            ? [SystemColors.WindowColor, SystemColors.ControlColor, SystemColors.WindowColor,
                SystemColors.WindowTextColor, SystemColors.WindowTextColor, SystemColors.ControlColor,
                SystemColors.ControlColor, SystemColors.HighlightColor, SystemColors.HighlightTextColor]
            : dark
                ? [Rgb(0x202020), Rgb(0x282828), Rgb(0x303030), Rgb(0xF5F5F5), Rgb(0x707070),
                    Rgb(0x3D3D3D), Rgb(0x4A4A4A), accent, onAccent]
                : [Rgb(0xF3F3F3), Colors.White, Colors.White, Rgb(0x202020), Rgb(0x818181),
                    Rgb(0xE9E9E9), Rgb(0xDADADA), accent, onAccent];
        if (_last is null || !_last.SequenceEqual(palette))
        {
            var resources = Application.Current.Resources;
            for (int i = 0; i < Names.Length; i++)
            {
                var brush = new SolidColorBrush(palette[i]);
                brush.Freeze();
                resources[Names[i] + "Brush"] = brush;
            }
            _last = palette;
        }

        int enabled = dark ? 1 : 0;
        foreach (Window item in Application.Current.Windows)
        {
            nint handle = new WindowInteropHelper(item).Handle;
            if (handle != 0) DwmSetWindowAttribute(handle, 20, ref enabled, sizeof(int));
        }
        nint current = new WindowInteropHelper(window).Handle;
        if (current != 0) DwmSetWindowAttribute(current, 20, ref enabled, sizeof(int));
    }

    private static Color Rgb(uint rgb) => Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    private static double RelativeLuminance(Color color)
    {
        static double Linear(byte value)
        {
            double channel = value / 255d;
            return channel <= 0.04045 ? channel / 12.92 : Math.Pow((channel + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Linear(color.R) + 0.7152 * Linear(color.G) + 0.0722 * Linear(color.B);
    }

    [DllImport("dwmapi")]
    private static extern int DwmSetWindowAttribute(nint handle, uint attribute, ref int value, int size);
}
