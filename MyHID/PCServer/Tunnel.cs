using System.Diagnostics;
using System.Text.RegularExpressions;

namespace MyHid.PCServer;

internal sealed partial class Tunnel(Action<string> available, Action<string> status) : IDisposable
{
    private Process? _process;
    public bool Running => _process is { HasExited: false };

    public void Start()
    {
        Stop();
        var executable = Environment.GetEnvironmentVariable("MYHID_CLOUDFLARED") ?? "cloudflared";
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true
        };
        foreach (string arg in new[] { "tunnel", "--url", $"http://127.0.0.1:{PhoneServer.Port}" })
            start.ArgumentList.Add(arg);
        var process = new Process { StartInfo = start, EnableRaisingEvents = true };
        process.OutputDataReceived += OnOutput;
        process.ErrorDataReceived += OnOutput;
        process.Exited += (_, _) => { if (ReferenceEquals(process, _process)) status("Cloudflare tunnel exited."); };
        try
        {
            _process = process;
            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            status("Starting Cloudflare tunnel…");
        }
        catch
        {
            _process = null;
            process.Dispose();
            throw;
        }

        void OnOutput(object sender, DataReceivedEventArgs args)
        {
            if (args.Data is null || !ReferenceEquals(sender, _process)) return;
            var url = TunnelUrl().Match(args.Data);
            if (url.Success) available(url.Value);
        }
    }

    public void Stop()
    {
        var process = _process;
        _process = null;
        if (process is null) return;
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) { }
        finally { process.Dispose(); }
    }

    public void Dispose() => Stop();

    [GeneratedRegex(@"https://[a-z0-9-]+\.trycloudflare\.com", RegexOptions.IgnoreCase)]
    private static partial Regex TunnelUrl();
}
