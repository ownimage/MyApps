namespace MyHid.PCServer;

internal enum MouseProbeKind { Identify, Rotate, Translate }

internal sealed class MouseProbe
{
    private readonly Dictionary<string, long> _motion = new(StringComparer.OrdinalIgnoreCase);
    private MouseProbeKind _kind;
    private string _filter = "";
    private bool _exact;
    private long _readyAt, _deadline, _settleAt;
    private Result? _button;

    public bool Active { get; private set; }
    public sealed record Result(MouseProbeKind Kind, string? Path, int Button = 0);

    public void Begin(MouseProbeKind kind, string filter, bool exact, long now)
    {
        Cancel();
        _kind = kind;
        _filter = filter;
        _exact = exact;
        _readyAt = now + 250;
        _deadline = now + 8000;
        Active = true;
    }

    public void Observe(string path, int x, int y, int buttons, long now)
    {
        if (!Active || path.Length == 0 || now < _readyAt || now >= _deadline) return;
        if (_kind == MouseProbeKind.Identify)
        {
            long distance = Math.Abs((long)x) + Math.Abs((long)y);
            if (distance == 0) return;
            _motion[path] = _motion.GetValueOrDefault(path) + distance;
            if (_settleAt == 0 && _motion[path] >= 12) _settleAt = now + 900;
            return;
        }
        if (_button is not null || !MatchesDevice(path, _filter, _exact)) return;
        for (int button = 3; button <= 5; button++)
            if ((buttons & (1 << ((button - 1) * 2))) != 0)
            {
                _button = new(_kind, path, button);
                return;
            }
    }

    public Result? Poll(long now)
    {
        if (!Active) return null;
        if (_button is null && now < _deadline && (_settleAt == 0 || now < _settleAt)) return null;
        var result = _button ?? new Result(_kind, _motion.Count == 0 ? null : _motion.MaxBy(pair => pair.Value).Key);
        Cancel();
        return result;
    }

    public void Cancel()
    {
        Active = false;
        _settleAt = 0;
        _button = null;
        _motion.Clear();
    }

    public static bool MatchesDevice(string path, string filter, bool exact) =>
        exact ? string.Equals(path, filter, StringComparison.OrdinalIgnoreCase) :
        path.Contains(filter, StringComparison.OrdinalIgnoreCase);
}
