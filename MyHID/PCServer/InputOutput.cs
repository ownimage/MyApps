using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows.Input;

namespace MyHid.PCServer;

internal readonly record struct InputFrame(string Kind, int A = 0, int B = 0, int C = 0, int D = 0, int E = 0);
internal readonly record struct OutputCode(ushort Key, uint Down = 0, uint Up = 0, int Data = 0);

internal sealed class InputOutput(Action<string> log, Action<OutputCode, bool>? testSink = null)
{
    private readonly Dictionary<string, Dictionary<string, OutputCode[]>> _holds = new();
    private readonly Dictionary<OutputCode, int> _counts = new();
    private readonly object _sync = new();
    private bool _enabled = true;
    private sealed class SequenceQueue
    {
        public readonly CancellationTokenSource Cancel = new();
        public Task Tail = Task.CompletedTask;
    }
    private readonly Dictionary<string, SequenceQueue> _sequences = new();
    public bool Debug { get; set; }

    public void Enable(bool enabled)
    {
        lock (_sync)
        {
            _enabled = enabled;
            if (!enabled)
                foreach (var owner in _holds.Keys.Concat(_sequences.Keys).Distinct().ToArray()) Release(owner);
        }
    }

    public void Act(string owner, string id, string binding, string action)
    {
        lock (_sync)
        {
            if (!_enabled) return;
            if (action == "toggle")
                action = _holds.TryGetValue(owner, out var toggled) && toggled.ContainsKey(id) ? "up" : "down";
            if (action == "up")
            {
                if (_holds.TryGetValue(owner, out var active) && active.Remove(id, out var previous))
                    for (int i = previous.Length - 1; i >= 0; i--) Change(previous[i], false);
                return;
            }

            var codes = Parse(binding);
            if (codes.Length == 0) return;
            if (action == "down")
            {
                if (!_holds.TryGetValue(owner, out var active))
                    _holds[owner] = active = new();
                if (!active.TryAdd(id, codes)) return;
            }

            foreach (var code in codes) Change(code, true);
            if (action == "tap")
                for (int i = codes.Length - 1; i >= 0; i--) Change(codes[i], false);
            if (Debug) log($"{owner}: {action} {MidiMappings.FormatChord(binding)}");
        }
    }

    public void Release(string owner)
    {
        lock (_sync)
        {
            if (_sequences.Remove(owner, out var sequence)) { sequence.Cancel.Cancel(); sequence.Cancel.Dispose(); }
            if (!_holds.Remove(owner, out var items)) return;
            foreach (var codes in items.Values)
                for (int i = codes.Length - 1; i >= 0; i--) Change(codes[i], false);
        }
    }

    public void Sequence(string owner, IReadOnlyList<string> keys, int delayMs)
    {
        lock (_sync)
        {
            if (!_enabled || keys.Count == 0) return;
            if (!_sequences.TryGetValue(owner, out var queue)) _sequences[owner] = queue = new();
            queue.Tail = RunSequence(queue.Tail, owner, keys, Math.Clamp(delayMs, 0, 10000), queue.Cancel.Token);
        }
    }

    private async Task RunSequence(Task previous, string owner, IReadOnlyList<string> keys, int delayMs, CancellationToken token)
    {
        try
        {
            await previous.ConfigureAwait(false);
            for (int i = 0; i < keys.Count; i++)
            {
                lock (_sync)
                {
                    if (token.IsCancellationRequested || !_enabled) return;
                    Act(owner, "sequence", keys[i], "tap");
                }
                if (i + 1 < keys.Count) await Task.Delay(delayMs, token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
    }

    public void Motion(int x, int y, int wheel, int horizontal = 0)
    {
        lock (_sync)
        {
            if (!_enabled) return;
            if (x != 0 || y != 0) Send(new MouseData { X = x, Y = y, Flags = 1 });
            if (wheel != 0) Send(new MouseData { Data = wheel, Flags = 0x800 });
            if (horizontal != 0) Send(new MouseData { Data = horizontal, Flags = 0x1000 });
        }
    }

    public static string MouseBinding(int number) => number switch
    {
        1 => "mouse-left", 2 => "mouse-right", 3 => "mouse-middle",
        4 => "mouse-x1", 5 => "mouse-x2", _ => ""
    };

    private void Change(OutputCode code, bool down)
    {
        int count = _counts.GetValueOrDefault(code);
        if (down) _counts[code] = count + 1;
        else if (count > 1) _counts[code] = count - 1;
        else _counts.Remove(code);
        if (down ? count != 0 : count != 1) return;

        if (testSink is not null)
        {
            testSink(code, down);
            return;
        }

        if (code.Key == 0)
        {
            Send(new MouseData { Flags = down ? code.Down : code.Up, Data = code.Data });
            return;
        }

        uint extended = code.Key is >= 0x21 and <= 0x28 or 0x2D or 0x2E ? 1u : 0u;
        Send(new NativeInput { Type = 1, Data = new() { Key = new()
        {
            VirtualKey = code.Key, Flags = extended | (down ? 0u : 2u)
        } } });
    }

    private static OutputCode[] Parse(string text)
    {
        if (text.Length is 0 or > 100) return [];
        var codes = new List<OutputCode>();
        string rest = text.Trim();
        while (true)
        {
            int plus = rest.IndexOf('+');
            string head = (plus < 0 ? rest : rest[..plus]).ToLowerInvariant();
            ushort modifier = head switch { "ctrl" => 0x11, "shift" => 0x10, "alt" => 0x12, "win" => 0x5B, _ => 0 };
            if (modifier == 0) break;
            codes.Add(new(modifier));
            rest = plus < 0 ? "" : rest[(plus + 1)..];
        }
        if (rest.Length == 0) return codes.Distinct().ToArray();
        OutputCode mouse = rest.ToLowerInvariant() switch
        {
            "mouse-left" => new(0, 2, 4), "mouse-right" => new(0, 8, 16),
            "mouse-middle" => new(0, 32, 64), "mouse-x1" => new(0, 128, 256, 1),
            "mouse-x2" => new(0, 128, 256, 2), _ => default
        };
        if (mouse.Down != 0) codes.Add(mouse);
        else if (MidiMappings.TryVirtualKey(rest, out ushort virtualKey)) codes.Add(new(virtualKey));
        else if (rest.Length == 1)
        {
            uint thread = GetWindowThreadProcessId(GetForegroundWindow(), out _);
            short vk = VkKeyScanEx(rest[0], GetKeyboardLayout(thread));
            if (vk == -1) return [];
            if ((vk & 0x100) != 0) codes.Add(new(0x10));
            if ((vk & 0x200) != 0) codes.Add(new(0x11));
            if ((vk & 0x400) != 0) codes.Add(new(0x12));
            codes.Add(new((ushort)(vk & 255)));
        }
        else
        {
            string name = rest.ToLowerInvariant() switch
            {
                "backspace" => "Back", "insert" => "Insert", "pageup" => "Prior", "pagedown" => "Next",
                "volume_mute" => "VolumeMute", "volume_down" => "VolumeDown", "volume_up" => "VolumeUp",
                "media_next_track" => "MediaNextTrack", "media_prev_track" => "MediaPreviousTrack",
                "media_stop" => "MediaStop", "media_play_pause" => "MediaPlayPause", _ => rest
            };
            if (char.IsAsciiDigit(name[0]) || !Enum.TryParse<Key>(name, true, out var key)) return [];
            int vk = KeyInterop.VirtualKeyFromKey(key);
            if (vk == 0) return [];
            codes.Add(new((ushort)vk));
        }
        return codes.Distinct().ToArray();
    }

    public static string BindingIdentity(string binding) =>
        string.Join(",", Parse(binding).Select(code => $"{code.Key}:{code.Down}:{code.Data}").Order());

    private void Send(MouseData mouse) => Send(new NativeInput { Data = new() { Mouse = mouse } });
    private void Send(NativeInput input)
    {
        if (SendInput(1, [input], Marshal.SizeOf<NativeInput>()) == 0 && Debug)
            log($"Windows rejected input: {new Win32Exception(Marshal.GetLastWin32Error()).Message}");
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeInput { public uint Type; public InputData Data; }
    [StructLayout(LayoutKind.Explicit)]
    private struct InputData
    {
        [FieldOffset(0)] public MouseData Mouse;
        [FieldOffset(0)] public KeyData Key;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct MouseData { public int X, Y, Data; public uint Flags, Time; public nint Extra; }
    [StructLayout(LayoutKind.Sequential)]
    private struct KeyData { public ushort VirtualKey, Scan; public uint Flags, Time; public nint Extra; }
    [DllImport("user32", SetLastError = true)] private static extern uint SendInput(uint count, NativeInput[] inputs, int size);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern short VkKeyScanEx(char key, nint layout);
    [DllImport("user32")] private static extern nint GetKeyboardLayout(uint thread);
    [DllImport("user32")] private static extern nint GetForegroundWindow();
    [DllImport("user32")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint processId);
}
