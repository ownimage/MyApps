using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;

namespace MyHid.PCServer;

internal sealed class InputRouter(Configuration config, InputOutput output, MidiLearn? learn = null)
{
    private readonly object _sync = new();
    private readonly Dictionary<string, AxisSession> _axes = new();
    private string _app = "";
    private JsonObject? _layout;
    private JsonObject? _profile;
    private bool _enabled;
    private int _maxPresses;
    private double _interval;
    private Dictionary<string, MidiBinding> _midiBindings = new(StringComparer.OrdinalIgnoreCase);

    public record Foreground(string Name, string? Exe, string? Icon, JsonObject? Layout);
    public Foreground Current { get { lock (_sync) return new(_app, _exe, null, _layout); } }
    private string? _exe;

    public void Refresh()
    {
        var foreground = GetApplication();
        RefreshApplication(foreground.Name, foreground.Exe);
    }

    internal void RefreshApplication(string name, string? exe = null)
    {
        var foreground = (Name: name, Exe: exe);
        lock (_sync)
        {
            config.Read(root =>
            {
                var mappings = MidiMappings.ForApplication(root, foreground.Name);
                if (_app != foreground.Name || !JsonNode.DeepEquals(MidiMappings.Write(mappings), MidiMappings.Write(_midiBindings)))
                    ApplyMidiMap(mappings);
                var layout = Configuration.Layout(root, foreground.Name);
                var profile = layout?["hid"] as JsonObject ?? layout?["mouser"] as JsonObject;
                bool enabled = Configuration.Bool(root["hid"]?["enabled"], true) && Configuration.Bool(profile?["enabled"]);
                if (_app != foreground.Name || !JsonNode.DeepEquals(profile, _profile) || enabled != _enabled)
                    _axes.Clear();
                (_app, _exe, _layout, _profile, _enabled) = (foreground.Name, foreground.Exe, layout, profile, enabled);
                _maxPresses = (int)Math.Clamp(Configuration.Number(root["hid"]?["max_presses_per_frame"], 3), 1, 20);
                _interval = Math.Clamp(Configuration.Number(root["hid"]?["min_press_interval_ms"], 10), 0, 1000);
                return 0;
            });
        }
    }

    public void ApplyMidiMap(Dictionary<string, MidiBinding> mappings)
    {
        lock (_sync)
        {
            _midiBindings = mappings;
            foreach (string source in new[] { "local", "peer" }) output.Release(source + "-midi");
        }
    }

    public void Release(string source)
    {
        lock (_sync)
        {
            output.Release(source + "-mouse");
            output.Release(source + "-midi");
            _axes.Remove(source);
        }
    }

    public void Receive(string source, InputFrame frame)
    {
        lock (_sync)
        {
            switch (frame.Kind)
            {
                case "resetMouse":
                    output.Release(source + "-mouse");
                    _axes.Remove(source);
                    break;
                case "resetMidi":
                    output.Release(source + "-midi");
                    break;
                case "mouse" when source == "peer":
                    output.Motion(Limit(frame.A), Limit(frame.B), Limit(frame.C), Limit(frame.D));
                    for (int button = 1; button <= 5; button++)
                    {
                        string key = InputOutput.MouseBinding(button);
                        if ((frame.E & (1 << ((button - 1) * 2))) != 0) output.Act(source + "-mouse", key, key, "down");
                        if ((frame.E & (2 << ((button - 1) * 2))) != 0) output.Act(source + "-mouse", key, key, "up");
                    }
                    break;
                case "axis":
                    FeedAxes(source, frame);
                    break;
                case "midi":
                    if (learn?.Observe(frame) != true) FeedMidi(source, frame);
                    break;
            }
        }
    }

    private static int Limit(int value) => Math.Clamp(value, -30_000, 30_000);

    private void FeedMidi(string source, InputFrame frame)
    {
        if (MidiMappings.GetInput(frame) is not { } input) return;
        var (kind, channel, number, release) = input;
        string id = MidiMappings.Selector(kind, channel, number);
        string owner = source + "-midi";
        if (release)
        {
            if (kind == "note") output.Act(owner, id, "", "up");
            return;
        }
        if (!_midiBindings.TryGetValue(id, out var binding) &&
            !_midiBindings.TryGetValue($"{kind} * {number}", out binding)) return;
        switch (binding.Action)
        {
            case MidiAction.Toggle:
                output.Act(owner, "toggle:" + id, binding.Key, "toggle");
                break;
            case MidiAction.Sequence:
                output.Sequence(owner, binding.Keys ?? [binding.Key], binding.DelayMs);
                break;
            case MidiAction.Down:
            case MidiAction.Up:
                string chord = InputOutput.BindingIdentity(binding.Key);
                if (chord.Length > 0)
                    output.Act(owner, "chord:" + chord, binding.Key, binding.Action == MidiAction.Down ? "down" : "up");
                break;
            default:
                output.Act(owner, id, binding.Key, binding.Action == MidiAction.Follow && kind == "note" ? "down" : "tap");
                break;
        }
    }

    private void FeedAxes(string source, InputFrame frame)
    {
        if (!_enabled || frame.A is < 0 or > 2) return;
        if (!_axes.TryGetValue(source, out var session))
        {
            if (frame.A == 0) return;
            _axes[source] = session = new(_profile);
        }
        if (session.Mode != frame.A) session.Reset(frame.A);
        if (frame.A == 0) return;
        var (x, y, wheel) = frame.A == 1 ? (1, 0, 2) : (3, 5, 4);
        Feed(x, frame.B);
        Feed(y, frame.C);
        Feed(wheel, frame.D);

        void Feed(int index, int delta)
        {
            var axis = session.Axes[index];
            if (Math.Abs((double)delta) > axis.Deadband)
            {
                double change = Limit(delta) * axis.Gain;
                axis.Value += change;
                axis.Accumulator += change;
            }
            int count = (int)Math.Min(_maxPresses, Math.Floor(Math.Abs(axis.Accumulator) / axis.Step + 1e-9));
            if (count == 0) return;
            int sign = Math.Sign(axis.Accumulator);
            string key = sign > 0 ? axis.Positive : axis.Negative;
            long now = Environment.TickCount64;
            if (key.Length > 0 && now - axis.LastPress < _interval) return;
            axis.Accumulator -= sign * count * axis.Step;
            if (key.Length == 0) return;
            axis.LastPress = now;
            axis.Count += count;
            for (int i = 0; i < count; i++) output.Act(source + "-axis", key, key, "tap");
            while (session.Presses.Count > 0 && now - session.Presses.Peek().Time > 1000) session.Presses.Dequeue();
            session.Presses.Enqueue((now, count));
        }
    }

    public object HidState()
    {
        lock (_sync)
        {
            var session = _axes.GetValueOrDefault("peer") ?? _axes.GetValueOrDefault("local");
            return new
            {
                enabled = _enabled, mode = session?.Mode ?? 0, app = _app, layout = Configuration.Text(_layout?["key"]),
                pressesPerSecond = session?.Presses.Where(p => Environment.TickCount64 - p.Time <= 1000).Sum(p => p.Count) ?? 0,
                axes = Configuration.AxisNames.Select((name, i) => (name, i)).ToDictionary(
                    entry => entry.name, entry => new
                    {
                        value = session?.Axes[entry.i].Value ?? 0, presses = session?.Axes[entry.i].Count ?? 0
                    })
            };
        }
    }

    private sealed class AxisSession(JsonObject? profile)
    {
        public int Mode { get; private set; }
        public Axis[] Axes { get; } = Configuration.AxisNames.Select((name, index) => new Axis(profile?["axes"]?[name], index)).ToArray();
        public Queue<(long Time, int Count)> Presses { get; } = new();
        public void Reset(int mode)
        {
            Mode = mode;
            foreach (var axis in Axes)
            {
                axis.Value = axis.Accumulator = 0;
                axis.LastPress = -1000;
            }
        }
    }

    private sealed class Axis(JsonNode? node, int index)
    {
        public readonly string Positive = Configuration.Text(node?["positive"]);
        public readonly string Negative = Configuration.Text(node?["negative"]);
        public readonly double Gain = Math.Clamp(Configuration.Number(node?["gain"], index < 3 ? 0.05 : 0.0001), 0.000001, 10_000);
        public readonly double Step = Math.Clamp(Configuration.Number(node?["step"], index < 3 ? 5 : 0.01), 0.000001, 10_000);
        public readonly double Deadband = Math.Max(0, Configuration.Number(node?["deadband"], 0));
        public double Value, Accumulator;
        public long Count, LastPress = -1000;
    }

    public static (string Name, string? Exe) Describe(Process process)
    {
        try
        {
            string? path = process.MainModule?.FileName;
            string? name = path is null ? null : FileVersionInfo.GetVersionInfo(path).FileDescription;
            return (string.IsNullOrWhiteSpace(name) ? process.ProcessName : name, path);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException)
        {
            return ("", null);
        }
    }

    private static (string Name, string? Exe) GetApplication()
    {
        GetWindowThreadProcessId(GetForegroundWindow(), out uint id);
        try
        {
            using var process = Process.GetProcessById((int)id);
            return Describe(process);
        }
        catch (ArgumentException) { return ("", null); }
    }

    [DllImport("user32")] private static extern nint GetForegroundWindow();
    [DllImport("user32")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint id);
}
