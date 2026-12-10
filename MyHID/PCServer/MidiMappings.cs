using System.Globalization;
using System.Text.Json.Nodes;
using System.Windows.Input;

namespace MyHid.PCServer;

internal enum MidiAction { Press, Down, Up, Follow, Toggle, Sequence }
internal sealed record MidiBinding(string Key, MidiAction Action, string[]? Keys = null, int DelayMs = 100);
internal sealed record MidiKeyOption(string Label, string Key);

internal static class MidiMappings
{
    public static Dictionary<string, MidiBinding> Read(JsonNode? node)
    {
        var result = new Dictionary<string, MidiBinding>(StringComparer.OrdinalIgnoreCase);
        if (node is JsonObject mappings)
        {
            foreach (var (selector, mapping) in mappings)
            {
                if (mapping is not JsonObject entry) continue;
                string key = Configuration.Text(entry["key"]);
                if (key.Length > 0 && Enum.TryParse<MidiAction>(Configuration.Text(entry["action"]), true, out var action) &&
                    Enum.IsDefined(action))
                    result[selector] = new(key, action,
                        entry["keys"] is JsonArray keys ? keys.Select(k => Configuration.Text(k)).Where(k => k.Length > 0).Take(128).ToArray() : null,
                        (int)Math.Clamp(Configuration.Number(entry["delayMs"], 100), 0, 10000));
            }
        }
        else
        {
            foreach (string line in Configuration.Text(node).Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var pair = line.Split('=', 2, StringSplitOptions.TrimEntries);
                if (pair.Length == 2 && pair[1].Length > 0) result[pair[0]] = new(pair[1], MidiAction.Follow);
            }
        }
        return result;
    }

    public static JsonObject Write(Dictionary<string, MidiBinding> mappings) => new(mappings.Select(pair =>
        KeyValuePair.Create<string, JsonNode?>(pair.Key, new JsonObject
        {
            ["key"] = pair.Value.Key, ["action"] = pair.Value.Action.ToString().ToLowerInvariant(),
            ["keys"] = pair.Value.Keys is { } keys ? new JsonArray(keys.Select(k => (JsonNode?)JsonValue.Create(k)).ToArray()) : null,
            ["delayMs"] = pair.Value.DelayMs
        })));

    public static Dictionary<string, MidiBinding> ForApplication(JsonObject root, string app)
    {
        var result = Read(root["midiMappings"]);
        foreach (var pair in Read(root["midiApplications"]?[app])) result[pair.Key] = pair.Value;
        return result;
    }

    public static (string Kind, int Channel, int Number, bool Release)? GetInput(InputFrame frame)
    {
        if (frame.Kind != "midi" || frame.A is < 128 or > 239 || frame.B is < 0 or > 127 || frame.C is < 0 or > 127) return null;
        int channel = (frame.A & 15) + 1;
        return (frame.A >> 4) switch
        {
            8 => ("note", channel, frame.B, true),
            9 => ("note", channel, frame.B, frame.C == 0),
            11 => ("cc", channel, frame.B, frame.C == 0),
            12 => ("program", channel, frame.B, false),
            _ => null
        };
    }

    public static string Selector(string kind, int channel, int number) => $"{kind} {channel} {number}";

    public static string KeyId(Key key) => $"vk:{KeyInterop.VirtualKeyFromKey(key):X2}";
    public static bool TryVirtualKey(string text, out ushort value)
    {
        value = 0;
        return text.Length == 5 && text.StartsWith("vk:", StringComparison.OrdinalIgnoreCase) &&
            ushort.TryParse(text.AsSpan(3), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value) &&
            value is > 0 and < 255;
    }

    public static string FormatKey(string key)
    {
        if (!TryVirtualKey(key, out ushort value)) return key;
        var named = KeyInterop.KeyFromVirtualKey(value);
        return value is >= 0x30 and <= 0x39 ? ((char)value).ToString() : named == Key.None ? key : named.ToString();
    }

    public static string FormatChord(string chord)
    {
        var (key, modifiers) = Split(chord);
        return Join(FormatKey(key), modifiers, display: true);
    }

    // Displayed letters name physical keys; uppercase D must not imply Shift+D.
    public static string NormalizeChord(string chord)
    {
        var (key, modifiers) = Split(chord);
        if (key.Length == 1 && char.IsAsciiLetterOrDigit(key[0]))
            key = $"vk:{(int)char.ToUpperInvariant(key[0]):X2}";
        return Join(key, modifiers);
    }

    public static IReadOnlyList<MidiKeyOption> KeyOptions { get; } =
        Enumerable.Range(13, 12).Concat(Enumerable.Range(1, 12))
        .Select(n => new MidiKeyOption($"F{n}", $"vk:{0x6F + n:X2}"))
        .Concat(new (string, Key)[]
        {
            ("Backspace", Key.Back), ("Tab", Key.Tab), ("Enter", Key.Enter), ("Escape", Key.Escape),
            ("Space", Key.Space), ("Delete", Key.Delete), ("Insert", Key.Insert),
            ("Home", Key.Home), ("End", Key.End), ("Page Up", Key.PageUp), ("Page Down", Key.PageDown),
            ("Left", Key.Left), ("Right", Key.Right), ("Up", Key.Up), ("Down", Key.Down),
            ("Volume mute", Key.VolumeMute), ("Volume down", Key.VolumeDown), ("Volume up", Key.VolumeUp),
            ("Next track", Key.MediaNextTrack), ("Previous track", Key.MediaPreviousTrack),
            ("Stop media", Key.MediaStop), ("Play/pause", Key.MediaPlayPause)
        }.Select(item => new MidiKeyOption(item.Item1, KeyId(item.Item2))))
        .Append(new("Modifiers only", "")).ToArray();

    public static (string Key, ModifierKeys Modifiers) Split(string chord)
    {
        var modifiers = ModifierKeys.None;
        while (true)
        {
            int separator = chord.IndexOf('+');
            string head = separator < 0 ? chord : chord[..separator];
            var modifier = head.ToLowerInvariant() switch
            {
                "ctrl" => ModifierKeys.Control, "alt" => ModifierKeys.Alt, "shift" => ModifierKeys.Shift,
                "win" => ModifierKeys.Windows, _ => ModifierKeys.None
            };
            if (modifier == ModifierKeys.None) return (chord, modifiers);
            modifiers |= modifier;
            chord = separator < 0 ? "" : chord[(separator + 1)..];
        }
    }

    public static string Join(string key, ModifierKeys modifiers, bool display = false)
    {
        var parts = new List<string>();
        if (modifiers.HasFlag(ModifierKeys.Control)) parts.Add(display ? "Ctrl" : "ctrl");
        if (modifiers.HasFlag(ModifierKeys.Alt)) parts.Add(display ? "Alt" : "alt");
        if (modifiers.HasFlag(ModifierKeys.Shift)) parts.Add(display ? "Shift" : "shift");
        if (modifiers.HasFlag(ModifierKeys.Windows)) parts.Add(display ? "Win" : "win");
        if (key.Length > 0) parts.Add(key);
        return string.Join("+", parts);
    }
}

internal sealed class MidiLearn
{
    private readonly object _sync = new();
    private bool _enabled;
    private string? _selector;

    public bool Active { get { lock (_sync) return _enabled; } }
    public string? Learned { get { lock (_sync) return _selector; } }

    public void Begin() { lock (_sync) { _selector = null; _enabled = true; } }
    public void Cancel() { lock (_sync) { _enabled = false; _selector = null; } }

    public bool Observe(InputFrame frame)
    {
        lock (_sync)
        {
            if (!_enabled || frame.Kind != "midi") return false;
            if (_selector is null && MidiMappings.GetInput(frame) is { Release: false } input)
                _selector = MidiMappings.Selector(input.Kind, input.Channel, input.Number);
            return true;
        }
    }
}
