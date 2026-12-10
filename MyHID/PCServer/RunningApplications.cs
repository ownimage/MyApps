using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MyHid.PCServer;

internal sealed record MidiApplicationOption(string Name, string Label, ImageSource? Icon,
    string? Executable = null, bool HasWindow = true, bool Saved = false);

internal static class RunningApplications
{
    public static IReadOnlyList<MidiApplicationOption> List(IEnumerable<string> saved)
    {
        var savedNames = saved.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var apps = new Dictionary<string, MidiApplicationOption>(StringComparer.OrdinalIgnoreCase);
        foreach (var process in Process.GetProcesses())
        using (process)
        {
            var (name, exe) = InputRouter.Describe(process);
            if (name.Length == 0) continue;
            bool hasWindow;
            try { hasWindow = process.MainWindowHandle != 0 && IsWindowVisible(process.MainWindowHandle); }
            catch (InvalidOperationException) { continue; }
            if (apps.TryGetValue(name, out var previous) && (previous.HasWindow || !hasWindow)) continue;
            apps[name] = new(name, name, Icon(exe), exe, hasWindow, savedNames.Contains(name));
        }
        foreach (string name in savedNames)
            if (!apps.ContainsKey(name)) apps[name] = new(name, name + " (not running)", null, HasWindow: false, Saved: true);
        return new[] { new MidiApplicationOption("", "All applications", null) }
            .Concat(apps.Values.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)).ToArray();
    }

    public static IReadOnlyList<MidiApplicationOption> Filter(IEnumerable<MidiApplicationOption> apps,
        string search, bool showBackground, string current)
    {
        search = search.Trim();
        return apps.Where(app => app.Name.Length == 0 ||
            ((showBackground || app.HasWindow || app.Saved || app.Name == current) &&
             (search.Length == 0 || app.Name.Contains(search, StringComparison.OrdinalIgnoreCase) ||
              Path.GetFileName(app.Executable ?? "").Contains(search, StringComparison.OrdinalIgnoreCase))))
            .ToArray();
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
    [DllImport("user32")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(nint window);
}
