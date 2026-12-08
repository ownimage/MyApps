using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using Microsoft.Win32;

namespace MyHid.PCServer;

internal enum MouseMode { Off, Monitor, Gated, Mirror }
internal sealed record RawMouseDevice(string Path, string Name);

internal sealed class WindowsCapture : IDisposable
{
    private readonly HwndSource _window;
    private readonly Action<InputFrame> _publish;
    private readonly HookProc _hookProc;
    private nint _hook;
    private readonly Dictionary<nint, RawMouseDevice> _devices = new();
    private bool _rotate, _translate;
    private int _hookHeld, _swallowed;
    private MouseMode _mode;
    public int RotateButton { get; private set; } = 4;
    public int TranslateButton { get; private set; } = 5;
    public bool PassButtons { get; private set; }
    public string Filter { get; private set; } = "";
    private bool _exactFilter;
    public MouseProbe Probe { get; } = new();
    public string LastDevice { get; private set; } = "";
    public long Reports { get; private set; }
    public string LastReport { get; private set; } = "";
    private int _x, _y, _wheel;

    public WindowsCapture(HwndSource window, Action<InputFrame> publish)
    {
        _window = window;
        _publish = publish;
        _hookProc = Hook;
        var registration = new RawDevice { Page = 1, Usage = 2, Flags = 0x2100, Window = window.Handle };
        if (!RegisterRawInputDevices(ref registration, 1, (uint)Marshal.SizeOf<RawDevice>()))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        window.AddHook(WindowMessage);
    }

    public void Configure(MouseMode mode, int rotate, int translate, bool passButtons, string filter, bool exact = false)
    {
        // The low-level hook cannot identify the originating mouse. Only suppress
        // normal Windows events when no device filter is active.
        bool blockWindowsMouse = mode == MouseMode.Gated && filter.Length == 0;
        if (blockWindowsMouse && _hook == 0)
        {
            _hook = SetWindowsHookEx(14, _hookProc, GetModuleHandle(null), 0);
            if (_hook == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        if (!blockWindowsMouse && _hook != 0)
        {
            UnhookWindowsHookEx(_hook);
            _hook = 0;
        }
        _mode = mode;
        _exactFilter = exact;
        (RotateButton, TranslateButton, PassButtons, Filter) = (rotate, translate, passButtons, filter);
        Probe.Cancel();
        Reset();
    }

    public IReadOnlyList<RawMouseDevice> Devices()
    {
        uint count = 0;
        uint size = (uint)Marshal.SizeOf<RawDeviceEntry>();
        if (GetRawInputDeviceList(null, ref count, size) == uint.MaxValue || count == 0) return [];
        // A plug/unplug can change the size between the two calls. The next
        // device refresh can retry without replacing the current selection.
        var entries = new RawDeviceEntry[count];
        uint read = GetRawInputDeviceList(entries, ref count, size);
        if (read == uint.MaxValue) return _devices.Values.ToArray();
        return entries.Take((int)read).Where(entry => entry.Type == 0)
            .Select(entry => Device(entry.Handle)).Where(device => device.Path.Length > 0)
            .DistinctBy(device => device.Path, StringComparer.OrdinalIgnoreCase)
            .OrderBy(device => device.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(device => device.Path, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private RawMouseDevice Device(nint handle)
    {
        if (_devices.TryGetValue(handle, out var device)) return device;
        uint chars = 0;
        GetRawInputDeviceInfo(handle, 0x20000007, null, ref chars);
        if (chars == 0) return new("", "Unknown mouse");
        var buffer = new System.Text.StringBuilder((int)chars);
        if (GetRawInputDeviceInfo(handle, 0x20000007, buffer, ref chars) == uint.MaxValue)
            return new("", "Unknown mouse");
        string path = buffer.ToString();
        return _devices[handle] = new(path, DeviceName(path));
    }

    private static string DeviceName(string path)
    {
        string[] parts = path.Split('#');
        if (parts.Length < 4 || parts[0].Length < 5) return path;
        string instance = string.Join("\\", parts[0][4..], parts[1], parts[2]);
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\" + instance);
            string? name = key?.GetValue("FriendlyName") as string ?? key?.GetValue("DeviceDesc") as string;
            if (!string.IsNullOrWhiteSpace(name))
            {
                if (!name.StartsWith('@')) return name;
                int separator = name.IndexOf(';');
                if (separator >= 0 && separator + 1 < name.Length) return name[(separator + 1)..];
            }
        }
        catch (Exception error) when (error is UnauthorizedAccessException or System.Security.SecurityException) { }
        return parts[1];
    }

    private int Gate => _rotate ? 1 : _translate ? 2 : 0;

    private void Reset()
    {
        _x = _y = _wheel = 0;
        _rotate = _translate = false;
        _hookHeld = _swallowed = 0;
        _publish(new("resetMouse"));
    }

    public void Tick()
    {
        if (_mode != MouseMode.Gated || Gate == 0) return;
        _publish(new("axis", Gate, _x, _y, _wheel));
        _x = _y = _wheel = 0;
    }

    private void SetGate(int button, bool down)
    {
        int previous = Gate;
        if (button == RotateButton) _rotate = down;
        if (button == TranslateButton) _translate = down;
        if (previous != Gate)
        {
            if (previous != 0 && (_x != 0 || _y != 0 || _wheel != 0))
                _publish(new("axis", previous, _x, _y, _wheel));
            _x = _y = _wheel = 0;
            _publish(new("axis", Gate));
        }
    }

    private nint Hook(int code, nint message, nint data)
    {
        if (code >= 0 && (Marshal.ReadInt32(data, 12) & 1) == 0)
        {
            int msg = (int)message;
            int button = msg switch
            {
                0x201 or 0x202 => 1, 0x204 or 0x205 => 2, 0x207 or 0x208 => 3,
                0x20B or 0x20C => 3 + (Marshal.ReadInt32(data, 8) >> 16), _ => 0
            };
            if (button != 0 && (button == RotateButton || button == TranslateButton))
            {
                int bit = 1 << button;
                bool down = msg is 0x201 or 0x204 or 0x207 or 0x20B;
                if (down)
                {
                    _hookHeld |= bit;
                    if (!PassButtons)
                    {
                        _swallowed |= bit;
                        return 1;
                    }
                }
                else
                {
                    _hookHeld &= ~bit;
                    bool swallow = (_swallowed & bit) != 0;
                    _swallowed &= ~bit;
                    if (swallow) return 1;
                }
            }
            if (_hookHeld != 0 && msg is 0x200 or 0x20A or 0x20E) return 1;
        }
        return CallNextHookEx(_hook, code, message, data);
    }

    private nint WindowMessage(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == 0xFE)
        {
            _devices.Remove(lParam);
            if (wParam == 2) Reset();
        }
        if (message != 0xFF || (_mode == MouseMode.Off && !Probe.Active)) return 0;
        var size = (uint)Marshal.SizeOf<RawMouseInput>();
        if (GetRawInputData(lParam, 0x10000003, out var raw, ref size, (uint)Marshal.SizeOf<RawHeader>()) != size ||
            raw.Header.Type != 0 || raw.Header.Device == 0) return 0;
        var device = Device(raw.Header.Device);
        int x = (raw.Flags & 1) == 0 ? raw.X : 0;
        int y = (raw.Flags & 1) == 0 ? raw.Y : 0;
        if (Probe.Active) Probe.Observe(device.Path, x, y, raw.Buttons, Environment.TickCount64);
        if (_mode == MouseMode.Off || !MouseProbe.MatchesDevice(device.Path, Filter, _exactFilter)) return 0;
        LastDevice = device.Path;
        Reports++;
        int wheel = (raw.Buttons & 0x400) != 0 ? raw.ButtonData : 0;
        int horizontal = (raw.Buttons & 0x800) != 0 ? raw.ButtonData : 0;
        if (_mode == MouseMode.Monitor)
            LastReport = $"dx {x}   dy {y}   wheel {wheel}   horizontal {horizontal}   buttons 0x{raw.Buttons & 1023:X}";
        if (_mode == MouseMode.Gated)
        {
            for (int n = 1; n <= 5; n++)
            {
                if ((raw.Buttons & (1 << ((n - 1) * 2))) != 0) SetGate(n, true);
                if ((raw.Buttons & (2 << ((n - 1) * 2))) != 0) SetGate(n, false);
            }
            if (Gate != 0)
            {
                _x += x;
                _y += y;
                _wheel += wheel;
            }
        }
        if (_mode == MouseMode.Mirror)
        {
            int buttons = raw.Buttons & 1023;
            if (x != 0 || y != 0 || wheel != 0 || horizontal != 0 || buttons != 0)
                _publish(new("mouse", x, y, wheel, horizontal, buttons));
        }
        return 0;
    }

    public void Dispose()
    {
        Configure(MouseMode.Off, RotateButton, TranslateButton, false, "");
        _window.RemoveHook(WindowMessage);
        var remove = new RawDevice { Page = 1, Usage = 2, Flags = 1 };
        RegisterRawInputDevices(ref remove, 1, (uint)Marshal.SizeOf<RawDevice>());
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawDevice { public ushort Page, Usage; public uint Flags; public nint Window; }
    [StructLayout(LayoutKind.Sequential)]
    private struct RawDeviceEntry { public nint Handle; public uint Type; }
    [StructLayout(LayoutKind.Sequential)]
    private struct RawHeader { public uint Type, Size; public nint Device, Param; }
    [StructLayout(LayoutKind.Sequential)]
    private struct RawMouseInput
    {
        public RawHeader Header;
        public ushort Flags, Padding, Buttons;
        public short ButtonData;
        public uint RawButtons;
        public int X, Y;
        public uint Extra;
    }
    private delegate nint HookProc(int code, nint message, nint data);
    [DllImport("user32", SetLastError = true)] private static extern bool RegisterRawInputDevices(ref RawDevice item, uint count, uint size);
    [DllImport("user32")] private static extern uint GetRawInputDeviceList([Out] RawDeviceEntry[]? entries, ref uint count, uint size);
    [DllImport("user32")] private static extern uint GetRawInputData(nint input, uint command, out RawMouseInput data, ref uint size, uint header);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern uint GetRawInputDeviceInfo(nint handle, uint command, System.Text.StringBuilder? data, ref uint size);
    [DllImport("user32", SetLastError = true)] private static extern nint SetWindowsHookEx(int id, HookProc callback, nint instance, uint thread);
    [DllImport("user32")] private static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32")] private static extern nint CallNextHookEx(nint hook, int code, nint message, nint data);
    [DllImport("kernel32", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandle(string? name);
}

internal sealed class MidiCapture(Action<InputFrame> publish) : IDisposable
{
    private const uint MimData = 0x3C3;
    private nint _handle;
    private MidiProc? _callback;
    private int _currentIndex = -1;
    public string Selected { get; private set; } = "";
    public string Status { get; private set; } = "Off";

    public static IReadOnlyList<(int Index, string Name)> Devices()
    {
        var result = new List<(int, string)>();
        for (var i = 0; i < midiInGetNumDevs(); i++)
            if (midiInGetDevCaps((nuint)i, out var caps, (uint)Marshal.SizeOf<MidiCaps>()) == 0)
                result.Add((i, caps.Name));
        return result;
    }

    public void Configure(string selected)
    {
        if (Selected == selected) return;
        Dispose();
        Selected = selected;
        Refresh(Devices());
    }

    public void Refresh(IReadOnlyList<(int Index, string Name)> devices)
    {
        if (Selected.Length == 0) return;
        var matches = devices.Where(device => device.Name == Selected).ToArray();
        if (_handle != 0 && matches.Length == 1 && matches[0].Index == _currentIndex) return;
        Dispose();
        if (matches.Length != 1)
        {
            Status = matches.Length == 0 ? $"Waiting for {Selected}" : $"Multiple devices named {Selected}";
            return;
        }
        _callback = OnMidi;
        uint error = midiInOpen(out _handle, (uint)matches[0].Index, _callback, 0, 0x30000);
        if (error == 0) error = midiInStart(_handle);
        if (error != 0)
        {
            Dispose();
            Status = $"MIDI open/start error {error}";
            return;
        }
        _currentIndex = matches[0].Index;
        Status = $"Capturing {Selected}";
    }

    internal void OnMidi(nint handle, uint message, nuint instance, nuint packed, nuint timestamp)
    {
        if (message == MimData)
            publish(new("midi", (int)(packed & 255), (int)((packed >> 8) & 127), (int)((packed >> 16) & 127)));
    }

    public void Dispose()
    {
        if (_handle != 0)
        {
            midiInStop(_handle);
            midiInClose(_handle);
            _handle = 0;
            publish(new("resetMidi"));
        }
        _callback = null;
        _currentIndex = -1;
        Status = "Off";
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MidiCaps
    {
        public ushort Manufacturer, Product;
        public uint Version;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
        public uint Support;
    }

    private delegate void MidiProc(nint handle, uint message, nuint instance, nuint packed, nuint timestamp);
    [DllImport("winmm")] private static extern int midiInGetNumDevs();
    [DllImport("winmm", CharSet = CharSet.Unicode)] private static extern uint midiInGetDevCaps(nuint id, out MidiCaps caps, uint size);
    [DllImport("winmm")] private static extern uint midiInOpen(out nint handle, uint id, MidiProc callback, nint instance, uint flags);
    [DllImport("winmm")] private static extern uint midiInStart(nint handle);
    [DllImport("winmm")] private static extern uint midiInStop(nint handle);
    [DllImport("winmm")] private static extern uint midiInClose(nint handle);
}
