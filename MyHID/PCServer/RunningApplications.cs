using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MyHid.PCServer;

internal sealed record MidiApplicationOption(string Name, string Label, ImageSource? Icon);

internal static class RunningApplications
{
    public static IReadOnlyList<MidiApplicationOption> List(IEnumerable<string> saved)
    {
        var apps = new Dictionary<string, MidiApplicationOption>(StringComparer.OrdinalIgnoreCase);
        foreach (var process in Process.GetProcesses())
        using (process)
        {
            var (name, exe) = InputRouter.Describe(process);
            if (name.Length == 0 || apps.ContainsKey(name)) continue;
            apps[name] = new(name, name, Icon(exe));
        }
        foreach (string name in saved)
            if (!apps.ContainsKey(name)) apps[name] = new(name, name + " (not running)", null);
        return new[] { new MidiApplicationOption("", "All applications", null) }
            .Concat(apps.Values.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)).ToArray();
    }

    internal static ImageSource? Icon(string? exe)
    {
        if (string.IsNullOrEmpty(exe)) return null;
        nint icon = 0;
        try
        {
            if (ExtractIconEx(exe, 0, out icon, 0, 1) == 0 || icon == 0) return null;
            var image = Imaging.CreateBitmapSourceFromHIcon(icon, Int32Rect.Empty, BitmapSizeOptions.FromWidthAndHeight(24, 24));
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (ex is ArgumentException or System.Runtime.InteropServices.ExternalException or System.IO.IOException)
        { return null; }
        finally { if (icon != 0) DestroyIcon(icon); }
    }

    [DllImport("shell32", CharSet = CharSet.Unicode)]
    private static extern uint ExtractIconEx(string fileName, int index, out nint largeIcon, nint smallIcon, uint count);
    [DllImport("user32")] private static extern bool DestroyIcon(nint icon);
}
