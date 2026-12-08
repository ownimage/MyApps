using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MyHid.PCServer;

internal sealed class Configuration
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    internal static readonly string[] AxisNames = ["rx", "ry", "rz", "tx", "ty", "tz"];
    internal static readonly string StateFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MyHID", "PCServer");

    private readonly string _path;
    private readonly string _pairingPath;
    private JsonObject _root;
    private JsonObject _pairing;
    private readonly object _sync = new();
    public Configuration(string folder, string? path = null)
    {
        Directory.CreateDirectory(folder);
        _path = path ?? Path.Combine(folder, "config.json");
        _pairingPath = Path.Combine(folder, "pairing.json");
        string legacyPath = Path.Combine(folder, "settings.json");
        var legacy = File.Exists(legacyPath) && (!File.Exists(_path) || !File.Exists(_pairingPath))
            ? Load(legacyPath) : new JsonObject();
        _pairing = File.Exists(_pairingPath) ? Load(_pairingPath) : new JsonObject();
        foreach (string key in new[] { "pcPeer", "phoneToken" })
        {
            if (!File.Exists(_pairingPath) && legacy[key] is { } value) _pairing[key] = value.DeepClone();
            legacy.Remove(key);
        }
        if (_pairing.Count > 0 && !File.Exists(_pairingPath)) Save(_pairingPath, _pairing);
        bool exists = File.Exists(_path);
        _root = exists ? Load(_path) : legacy.Count > 0 ? legacy : Load(Path.Combine(AppContext.BaseDirectory, "defaults.json"));
        bool mappingsChanged = NormalizeMappings(_root);
        if (!exists || mappingsChanged) Save(_path, _root);
    }

    public static string AppConfigPath()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "PCServer.csproj")))
                return Path.Combine(directory.FullName, "config.json");
        return Path.Combine(AppContext.BaseDirectory, "config.json");
    }

    private static JsonObject Load(string path) => JsonNode.Parse(File.ReadAllText(path))!.AsObject();

    private static void Save(string path, JsonObject root)
    {
        File.WriteAllText(path + ".tmp", root.ToJsonString(Json));
        File.Move(path + ".tmp", path, true);
    }

    public T Read<T>(Func<JsonObject, T> read)
    {
        lock (_sync) return read(_root);
    }

    public void Change(Action<JsonObject> change)
    {
        lock (_sync)
        {
            var copy = (JsonObject)_root.DeepClone();
            change(copy);
            NormalizeMappings(copy);
            Save(_path, copy);
            _root = copy;
        }
    }

    private static bool NormalizeMappings(JsonObject root)
    {
        bool changed = false;
        if (root["midiMappings"] is not JsonObject)
        {
            root["midiMappings"] = MidiMappings.Write(MidiMappings.Read(root["midiMappings"]));
            changed = true;
        }
        if (root["layouts"] is not JsonObject layouts) return changed;
        foreach (var layout in layouts.Select(item => item.Value).OfType<JsonObject>())
        {
            var profile = layout["hid"] as JsonObject ?? layout["mouser"] as JsonObject;
            if (profile is null) continue;
            var axes = Object(profile, "axes");
            for (int i = 0; i < AxisNames.Length; i++)
            {
                var axis = Object(axes, AxisNames[i]);
                if (axis["positive"] is null)
                {
                    axis["positive"] = $"F{13 + i * 2}";
                    changed = true;
                }
                if (axis["negative"] is null)
                {
                    axis["negative"] = $"F{14 + i * 2}";
                    changed = true;
                }
            }
        }
        return changed;
    }

    public T ReadPairing<T>(Func<JsonObject, T> read)
    {
        lock (_sync) return read(_pairing);
    }

    public void ChangePairing(Action<JsonObject> change)
    {
        lock (_sync)
        {
            var copy = (JsonObject)_pairing.DeepClone();
            change(copy);
            Save(_pairingPath, copy);
            _pairing = copy;
        }
    }

    public static JsonObject Object(JsonObject root, string key)
    {
        if (root[key] is JsonObject item) return item;
        var result = new JsonObject();
        root[key] = result;
        return result;
    }

    public static string Text(JsonNode? node, string fallback = "") =>
        node is JsonValue v && v.TryGetValue<string>(out var result) ? result : fallback;
    public static bool Bool(JsonNode? node, bool fallback = false) =>
        node is JsonValue v && v.TryGetValue<bool>(out var result) ? result : fallback;
    public static double Number(JsonNode? node, double fallback)
    {
        if (node is not JsonValue value) return fallback;
        if (value.TryGetValue<double>(out double number) && double.IsFinite(number)) return number;
        if (value.TryGetValue<int>(out int integer)) return integer;
        return fallback;
    }
    public static JsonObject? Layout(JsonObject root, string app)
    {
        string key = Text(root["app-layouts"]?[app]);
        if (key.Length == 0 || root["layouts"]?[key] is not JsonObject item) return null;
        var layout = (JsonObject)item.DeepClone();
        layout["key"] = key;
        return layout;
    }
}
