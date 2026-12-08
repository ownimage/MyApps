using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MyHid.PCServer;

internal sealed class PhoneServer(Configuration config, PeerLink peer, InputRouter router, InputOutput output,
    X509Certificate2 certificate, Action<string> log, string? stateFolder = null)
{
    public const int Port = 5000;
    private const string Cookie = "myhid_pcserver";
    private const string EditorCookie = "myhid_pcserver_editor";
    private const string PhoneEntry = "/MyHID/connect";
    private const string EditorEntry = "/MyHID/editor";
    private const string HostedPairEntry = "/pair/hosted";
    private const string MyAppsOrigin = "https://ownimage.github.io";
    private readonly object _sync = new();
    private WebApplication? _app;
    private string? _invitation;
    private DateTime _expires;
    private string? _editorTicket, _editorSession;
    private DateTime _editorTicketExpires, _editorSessionExpires;
    private CancellationTokenSource? _controller;
    private string? _controllerToken;
    private readonly string _web = Path.Combine(AppContext.BaseDirectory, "web");
    private readonly string _icons = Path.Combine(stateFolder ?? Configuration.StateFolder, "icons");

    public bool Connected { get { lock (_sync) return _controller is not null; } }
    public bool Paired { get { lock (_sync) return Stored() is not null; } }

    public string CreateEditorAddress()
    {
        lock (_sync)
        {
            _editorTicket = PeerLink.Token();
            _editorTicketExpires = DateTime.UtcNow.AddMinutes(2);
            return $"http://127.0.0.1:{Port}{EditorEntry}?ticket={_editorTicket}";
        }
    }

    public string Invite(string origin)
    {
        lock (_sync)
        {
            if (Stored() is not null)
                throw new InvalidOperationException("Remove the current phone pairing to link a new browser.");
            _invitation = PeerLink.Token();
            _expires = DateTime.UtcNow.AddMinutes(5);
            return origin.TrimEnd('/') + "/pair#" + _invitation;
        }
    }

    public void Remove()
    {
        lock (_sync)
        {
            config.ChangePairing(root => root.Remove("phoneToken"));
            _invitation = null;
            _controller?.Cancel();
            output.Release("phone");
        }
    }

    private string? Stored() => config.ReadPairing(root => Configuration.Text(root["phoneToken"]) is { Length: > 0 } s ? s : null);

    public async Task Start(Action<WebApplicationBuilder>? transport = null)
    {
        Directory.CreateDirectory(_icons);
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            Args = [], ContentRootPath = AppContext.BaseDirectory
        });
        builder.Logging.ClearProviders();
        builder.Services.AddCors(options => options.AddPolicy("MyAppsPhone", policy => policy.WithOrigins(MyAppsOrigin)
            .WithMethods("GET", "POST").WithHeaders("Authorization", "Content-Type", "X-MyHID-Invitation")));
        transport?.Invoke(builder);
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.AddServerHeader = false;
            options.Limits.MaxRequestBodySize = 256 * 1024;
            options.Listen(IPAddress.Any, Port);
            options.ListenAnyIP(PeerLink.Port, ConfigurePeer);
        });

        var app = builder.Build();
        _app = app;
        app.UseWebSockets();
        app.UseWhen(context => context.Connection.LocalPort != PeerLink.Port &&
            (context.Request.Path == HostedPairEntry || context.Request.Path.StartsWithSegments("/api")),
            branch => branch.UseCors("MyAppsPhone"));
        app.Use(async (context, next) =>
        {
            if (context.Connection.LocalPort == PeerLink.Port)
            {
                var token = context.Request.Headers.Authorization.ToString();
                if (context.Request.Path != "/peer/v1" || !context.WebSockets.IsWebSocketRequest ||
                    !token.StartsWith("Bearer ", StringComparison.Ordinal))
                {
                    context.Response.StatusCode = 404;
                    return;
                }
                using var socket = await context.WebSockets.AcceptWebSocketAsync();
                await peer.Accept(socket, token[7..], context.RequestAborted);
                return;
            }

            bool api = context.Request.Path.StartsWithSegments("/api");
            if (api || context.Request.Path.StartsWithSegments("/socket.io"))
            {
                bool authorized = IsMyAppsRequest(context.Request)
                    ? api ? HasHostedCredential(context.Request) : context.WebSockets.IsWebSocketRequest
                    : SameOrigin(context.Request) && (IsPairedBrowser(context.Request) || (api && IsEditorBrowser(context)));
                if (!authorized)
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    return;
                }
                context.Response.Headers.CacheControl = "no-store";
            }
            await next(context);
        });

        app.UseStaticFiles(new StaticFileOptions
        {
            FileProvider = new PhysicalFileProvider(Path.Combine(_web, "shared")), RequestPath = "/shared"
        });
        app.UseStaticFiles(new StaticFileOptions
        {
            FileProvider = new PhysicalFileProvider(Path.Combine(_web, "MyHID", "js")),
            RequestPath = "/MyHID/js",
            OnPrepareResponse = context => context.Context.Response.Headers.CacheControl = "no-cache"
        });
        app.UseStaticFiles(new StaticFileOptions
        {
            FileProvider = new PhysicalFileProvider(_icons), RequestPath = "/app-icon-cache"
        });

        app.MapGet("/", () => Results.Redirect(PhoneEntry));
        app.MapGet("/MyHID/", (Delegate)ShowPhone);
        app.MapGet(PhoneEntry, (Delegate)ShowPhone);
        app.MapGet(EditorEntry, (Delegate)ShowEditor);
        foreach (var (name, type) in new (string, string)[]
        {
            ("manifest.json", "application/manifest+json"), ("icon.svg", "image/svg+xml"),
            ("icon-192.png", "image/png"), ("icon-512.png", "image/png")
        })
            app.MapGet("/MyHID/" + name, () => Results.File(Path.Combine(_web, "MyHID", name), type));
        app.MapGet("/pair", (HttpContext context) => Page(context, PairPage));
        app.MapGet("/phone-qr", (HttpContext context) => Page(context, QrPage));
        app.MapPost("/pair", (HttpContext context) => Pair(context, hosted: false));
        app.MapPost(HostedPairEntry, (HttpContext context) => Pair(context, hosted: true));
        app.MapGet("/socket.io/", PhoneSocket);
        app.MapGet("/api/mouse-capture", () => Results.Json(new { enabled = false }));
        app.MapGet("/api/layouts", () => Results.Json(new { layouts = Layouts() }));
        app.MapGet("/api/apps", () => Results.Json(new { apps = Applications() }));
        app.MapGet("/api/app-icons", () => Results.Json(new
        {
            icons = Directory.EnumerateFiles(_icons, "*.png").Select(path => "/app-icon-cache/" + Path.GetFileName(path)).ToArray()
        }));
        app.MapPost("/api/save-layout", SaveLayout);
        app.MapPost("/api/save-app-layout", SaveAssignment);
        app.MapPost("/api/save-layout-button", SaveButton);
        await app.StartAsync();
    }

    private void ConfigurePeer(ListenOptions endpoint)
    {
        endpoint.Protocols = HttpProtocols.Http1;
        endpoint.UseHttps(certificate);
    }

    public async Task Stop()
    {
        lock (_sync) _controller?.Cancel();
        if (_app is null) return;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        try { await _app.StopAsync(timeout.Token); }
        finally { await _app.DisposeAsync(); _app = null; }
    }

    private bool IsPairedBrowser(HttpRequest request)
    {
        string? credential = request.Cookies[Cookie];
        lock (_sync) return credential is not null && PeerLink.Matches(Stored(), credential);
    }

    private async Task<IResult> ShowPhone(HttpContext context)
    {
        if (!IsPairedBrowser(context.Request))
            return Page(context, UnpairedPage, StatusCodes.Status403Forbidden);
        return await RenderPhone(context, editor: false);
    }

    private static bool IsEditorOrigin(HttpContext context) =>
        context.Connection.RemoteIpAddress is { } address && IPAddress.IsLoopback(address) &&
        context.Request.Host.Host == "127.0.0.1" && context.Request.Host.Port == Port;

    private bool IsEditorBrowser(HttpContext context)
    {
        if (!IsEditorOrigin(context) || context.Request.Cookies[EditorCookie] is not { } credential) return false;
        lock (_sync) return DateTime.UtcNow <= _editorSessionExpires && PeerLink.Matches(_editorSession, credential);
    }

    private async Task<IResult> ShowEditor(HttpContext context)
    {
        if (IsEditorOrigin(context) && context.Request.Query.TryGetValue("ticket", out var ticket))
        {
            lock (_sync)
            {
                if (DateTime.UtcNow <= _editorTicketExpires && PeerLink.Matches(_editorTicket, ticket.ToString()))
                {
                    _editorTicket = null;
                    _editorSession = PeerLink.Token();
                    _editorSessionExpires = DateTime.UtcNow.AddHours(8);
                    context.Response.Cookies.Append(EditorCookie, _editorSession, new CookieOptions
                    {
                        HttpOnly = true, SameSite = SameSiteMode.Strict, Path = "/"
                    });
                    context.Response.Headers.CacheControl = "no-store";
                    context.Response.Headers["Referrer-Policy"] = "no-referrer";
                    return Results.Redirect(EditorEntry);
                }
            }
        }
        else if (IsEditorBrowser(context))
        {
            return await RenderPhone(context, editor: true);
        }

        return Page(context, EditorUnavailablePage, StatusCodes.Status403Forbidden);
    }

    private async Task<IResult> RenderPhone(HttpContext context, bool editor)
    {
        string content = await File.ReadAllTextAsync(Path.Combine(_web, "MyHID", "index.html"), context.RequestAborted);
        const string launchStart = "<!-- MyApps launch menu -->";
        const string launchEnd = "<!-- End MyApps launch menu -->";
        int start = content.IndexOf(launchStart, StringComparison.Ordinal);
        int end = content.IndexOf(launchEnd, StringComparison.Ordinal);
        if (start >= 0 && end > start) content = content.Remove(start, end + launchEnd.Length - start);
        string editorFlag = editor ? "window.myhidPCServerEditor = true;" : "";
        content = content.Replace("<head>",
            $"<head><base href=\"/MyHID/\"><script>window.myhidPCServer = true;{editorFlag}</script>", StringComparison.Ordinal);
        return Page(context, content);
    }

    private static bool IsMyAppsRequest(HttpRequest request) =>
        string.Equals(request.Headers.Origin.ToString(), MyAppsOrigin, StringComparison.Ordinal);

    private bool HasHostedCredential(HttpRequest request)
    {
        string header = request.Headers.Authorization.ToString();
        if (!header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return false;
        lock (_sync) return PeerLink.Matches(Stored(), header[7..]);
    }

    private IResult Pair(HttpContext context, bool hosted)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (!(hosted ? IsMyAppsRequest(context.Request) : SameOrigin(context.Request))) return Results.StatusCode(403);
        string code = context.Request.Headers["X-MyHID-Invitation"].ToString();
        lock (_sync)
        {
            if (Stored() is not null || DateTime.UtcNow > _expires || !PeerLink.Matches(_invitation, code))
                return Results.StatusCode(403);
            string credential = PeerLink.Token();
            config.ChangePairing(root => root["phoneToken"] = credential);
            _invitation = null;
            if (hosted) return Results.Ok(new { token = credential });
            context.Response.Cookies.Append(Cookie, credential, new CookieOptions
            {
                HttpOnly = true, SameSite = SameSiteMode.Strict, Path = "/",
                MaxAge = TimeSpan.FromDays(365),
                Secure = string.Equals(context.Request.Headers.Origin.ToString(),
                    "https://" + context.Request.Host, StringComparison.OrdinalIgnoreCase)
            });
        }
        return Results.Ok(new { open = PhoneEntry });
    }

    private static bool SameOrigin(HttpRequest request)
    {
        string fetchSite = request.Headers["Sec-Fetch-Site"].ToString();
        if (fetchSite is "cross-site" or "same-site") return false;
        string origin = request.Headers.Origin.ToString();
        if (origin.Length == 0) return true;
        return Uri.TryCreate(origin, UriKind.Absolute, out var uri) &&
            uri.Scheme is "http" or "https" &&
            string.Equals(uri.Authority, request.Host.Value, StringComparison.OrdinalIgnoreCase);
    }

    private static IResult Page(HttpContext context, string content, int status = StatusCodes.Status200OK)
    {
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers["Referrer-Policy"] = "no-referrer";
        return Results.Content(content, "text/html", statusCode: status);
    }

    private async Task PhoneSocket(HttpContext context)
    {
        if (!context.WebSockets.IsWebSocketRequest || context.Request.Query["EIO"] != "4" ||
            context.Request.Query["transport"] != "websocket")
        {
            context.Response.StatusCode = 400;
            return;
        }

        bool hosted = IsMyAppsRequest(context.Request);
        bool ownsPhone = false;
        using var life = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);

        try
        {
            using var socket = await context.WebSockets.AcceptWebSocketAsync();
            string id = Guid.NewGuid().ToString("N");
            await Wire.Send(socket, "0" + Wire.Encode(new
            {
                sid = id, upgrades = Array.Empty<string>(), pingInterval = 5000, pingTimeout = 5000, maxPayload = 8192
            }), life.Token);
            using var hello = CancellationTokenSource.CreateLinkedTokenSource(life.Token);
            hello.CancelAfter(TimeSpan.FromSeconds(5));
            string? packet = await Wire.Read(socket, hello.Token);
            if (packet is null || !packet.StartsWith("40", StringComparison.Ordinal)) return;
            var credential = hosted ? HostedSocketToken(packet) : context.Request.Cookies[Cookie];
            if (credential is null || !ClaimPhone(credential, life))
            {
                await Wire.Send(socket, "44" + Wire.Encode(new { message = "PCServer pairing required, or another phone is connected." }), life.Token);
                return;
            }
            ownsPhone = true;
            await Wire.Send(socket, "40" + Wire.Encode(new { sid = id }), life.Token);
            var read = ReadPhone(socket, credential, life.Token);
            var send = SendPhone(socket, read, life.Token);
            await Task.WhenAny(read.Done, send);
            life.Cancel();
            await Task.WhenAll(read.Done, send);
        }
        catch (Exception ex) when (ex is OperationCanceledException or WebSocketException or JsonException or IOException)
        {
            if (!life.IsCancellationRequested) log("Phone connection: " + ex.Message);
        }
        finally
        {
            if (ownsPhone)
            {
                lock (_sync)
                {
                    output.Release("phone");
                    _controller = null;
                    _controllerToken = null;
                }
            }
        }
    }

    private static string? HostedSocketToken(string packet)
    {
        if (!packet.StartsWith("40{", StringComparison.Ordinal)) return null;
        using var auth = JsonDocument.Parse(packet.AsMemory(2));
        return auth.RootElement.TryGetProperty("token", out var token) && token.ValueKind == JsonValueKind.String
            ? token.GetString()
            : null;
    }

    private bool ClaimPhone(string credential, CancellationTokenSource life)
    {
        lock (_sync)
        {
            if (_controller is not null || !PeerLink.Matches(Stored(), credential)) return false;
            _controller = life;
            _controllerToken = credential;
            return true;
        }
    }

    private sealed class PhoneReader
    {
        public long PongAt = Environment.TickCount64;
        public Task Done { get; set; } = Task.CompletedTask;
        public System.Threading.Channels.Channel<string> Replies { get; } =
            System.Threading.Channels.Channel.CreateBounded<string>(16);
    }

    private PhoneReader ReadPhone(WebSocket socket, string credential, CancellationToken token)
    {
        var state = new PhoneReader();
        state.Done = Read();
        return state;

        async Task Read()
        {
            while (await Wire.Read(socket, token) is { } packet)
            {
                if (packet == "41") return;
                if (packet == "3") Interlocked.Exchange(ref state.PongAt, Environment.TickCount64);
                if (!packet.StartsWith("42[", StringComparison.Ordinal)) continue;
                using var doc = JsonDocument.Parse(packet.AsMemory(2));
                if (doc.RootElement.GetArrayLength() < 2) continue;
                var command = doc.RootElement[0];
                var data = doc.RootElement[1];
                if (command.ValueKind != JsonValueKind.String || data.ValueKind != JsonValueKind.Object) continue;
                var name = command.GetString();
                if (name == "ping")
                {
                    state.Replies.Writer.TryWrite(Event("pong", new
                    {
                        t = data.TryGetProperty("t", out var time) ? time : (JsonElement?)null,
                        service = "myhid", foreground = router.Current.Name
                    }));
                }
                else if (data.TryGetProperty("key", out var value) && value.ValueKind == JsonValueKind.String)
                {
                    string key = value.GetString()!;
                    var action = name switch { "button_press" => "tap", "key_down" => "down", "key_up" => "up", _ => null };
                    if (action is null) continue;
                    lock (_sync)
                    {
                        if (!token.IsCancellationRequested && PeerLink.Matches(_controllerToken, credential))
                            output.Act("phone", key, key, action);
                    }
                }
            }
        }
    }

    private async Task SendPhone(WebSocket socket, PhoneReader state, CancellationToken token)
    {
        string? previous = null;
        long pingAt = Environment.TickCount64;
        using var tick = new PeriodicTimer(TimeSpan.FromMilliseconds(100));
        do
        {
            long now = Environment.TickCount64;
            if (now - Interlocked.Read(ref state.PongAt) > 10_000) return;
            if (now - pingAt >= 5000)
            {
                await Wire.Send(socket, "2", token);
                pingAt = now;
            }
            while (state.Replies.Reader.TryRead(out var reply)) await Wire.Send(socket, reply, token);
            var app = router.Current;
            string current = Event("app_change", app with { Icon = IconFor(app.Exe) });
            if (previous != current)
            {
                await Wire.Send(socket, current, token);
                previous = current;
            }
            await Wire.Send(socket, Event("hid_state", router.HidState()), token);
        }
        while (await tick.WaitForNextTickAsync(token));
    }

    private static string Event(string name, object data) => "42" + Wire.Encode(new object[] { name, data });

    private object[] Layouts() => config.Read(root =>
    {
        var layouts = root["layouts"] as JsonObject ?? new();
        var assignments = root["app-layouts"] as JsonObject ?? new();
        return layouts.Where(pair => pair.Value is JsonObject).Select(pair =>
        {
            var layout = (JsonObject)pair.Value!.DeepClone();
            layout["key"] = pair.Key;
            layout["displayName"] ??= pair.Key;
            layout["rows"] ??= 2;
            layout["cols"] ??= 3;
            layout["buttons"] ??= new JsonArray();
            layout["hid"] ??= new JsonObject();
            layout["usedBy"] = new JsonArray(assignments.Where(assignment => Configuration.Text(assignment.Value) == pair.Key)
                .Select(assignment => JsonValue.Create(assignment.Key)).ToArray<JsonNode?>());
            return (object)layout;
        }).ToArray();
    });

    private object[] Applications()
    {
        var apps = new Dictionary<string, (string? Exe, bool Background)>(StringComparer.OrdinalIgnoreCase);
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                var (name, path) = InputRouter.Describe(process);
                if (name.Length == 0) continue;
                bool background;
                try { background = process.MainWindowHandle == 0; }
                catch (InvalidOperationException) { continue; }
                if (!apps.ContainsKey(name) || !background) apps[name] = (path, background);
            }
        }
        return apps.OrderBy(app => app.Key).Select(app => (object)new
        {
            name = app.Key, icon = IconFor(app.Value.Exe), background = app.Value.Background,
            layout = config.Read(root => Configuration.Text(root["app-layouts"]?[app.Key]))
        }).ToArray();
    }

    private string? IconFor(string? exe)
    {
        if (exe is null) return null;
        string name = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(exe))) + ".png";
        string path = Path.Combine(_icons, name);
        if (!File.Exists(path))
        {
            try
            {
                if (ExtractIconEx(exe, 0, out nint icon, 0, 1) == 0 || icon == 0) return null;
                try
                {
                    var source = Imaging.CreateBitmapSourceFromHIcon(icon, System.Windows.Int32Rect.Empty,
                        BitmapSizeOptions.FromWidthAndHeight(48, 48));
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(source));
                    using var buffer = new MemoryStream();
                    encoder.Save(buffer);
                    lock (_sync)
                    {
                        if (!File.Exists(path)) File.WriteAllBytes(path, buffer.ToArray());
                    }
                }
                finally { DestroyIcon(icon); }
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or System.Runtime.InteropServices.ExternalException)
            {
                return null;
            }
        }
        return "/app-icon-cache/" + name;
    }

    [DllImport("shell32", CharSet = CharSet.Unicode)]
    private static extern uint ExtractIconEx(string fileName, int index, out nint largeIcon, nint smallIcon, uint count);
    [DllImport("user32")] private static extern bool DestroyIcon(nint icon);

    private IResult SaveLayout(JsonObject data)
    {
        string key = Configuration.Text(data["key"]).Trim();
        if (key.Length is 0 or > 128) return Results.BadRequest();
        if (data["hid"] is JsonObject hid && !ValidProfile(hid)) return Results.BadRequest("Invalid HID settings.");
        config.Change(root =>
        {
            var layout = Configuration.Object(Configuration.Object(root, "layouts"), key);
            layout["displayName"] = Configuration.Text(data["displayName"], key);
            layout["image"] = Configuration.Text(data["image"]);
            layout.Remove("orientation");
            foreach (var (dimension, fallback) in new[] { ("rows", 2), ("cols", 3) })
                layout[dimension] = (int)Math.Clamp(Configuration.Number(data[dimension], Configuration.Number(layout[dimension], fallback)), 1, 12);
            if (data["buttons"] is JsonArray buttons && buttons.Count <= 144) layout["buttons"] = buttons.DeepClone();
            layout["buttons"] ??= new JsonArray();
            if (data["hid"] is JsonObject incoming) layout["hid"] = incoming.DeepClone();
            layout["hid"] ??= new JsonObject();
        });
        return Results.Json(new { ok = true });
    }

    private static bool ValidProfile(JsonObject profile) =>
        (profile["axes"] is null || profile["axes"] is JsonObject axes &&
            axes.All(axis => axis.Value is JsonObject));

    private IResult SaveAssignment(JsonObject data)
    {
        string app = Configuration.Text(data["name"]);
        string layout = Configuration.Text(data["layout"]);
        if (app.Length == 0 || (layout.Length != 0 &&
            !config.Read(root => root["layouts"]?[layout] is JsonObject))) return Results.BadRequest();
        config.Change(root =>
        {
            var assignments = Configuration.Object(root, "app-layouts");
            if (layout.Length > 0) assignments[app] = layout;
        });
        return Results.Json(new { ok = true });
    }

    private IResult SaveButton(JsonObject data)
    {
        string key = Configuration.Text(data["layout"]);
        double indexValue = Configuration.Number(data["index"], -1);
        if (indexValue < 0 || indexValue >= 144 || indexValue != (int)indexValue) return Results.BadRequest();
        int index = (int)indexValue;
        if (!config.Read(root => root["layouts"]?[key] is JsonObject)) return Results.NotFound();
        config.Change(root =>
        {
            var layout = Configuration.Object(Configuration.Object(root, "layouts"), key);
            if (layout["buttons"] is not JsonArray buttons) layout["buttons"] = buttons = new();
            while (buttons.Count <= index) buttons.Add(new JsonObject());
            var button = new JsonObject();
            foreach (var name in new[] { "name", "image1", "image2", "key", "press" })
                button[name] = Configuration.Text(data[name], name == "press" ? "regular" : "");
            buttons[index] = button;
        });
        return Results.Json(new { ok = true });
    }

    private const string EditorUnavailablePage = """
        <!doctype html><html lang="en"><meta charset="utf-8"><meta name="viewport" content="width=device-width">
        <title>MyHID layout editor</title>
        <h1>Open the layout editor from PCServer</h1>
        <p>In the PCServer window, open PhoneButtons and choose Edit application layouts.</p>
        </html>
        """;

    private const string UnpairedPage = """
        <!doctype html><html lang="en"><meta charset="utf-8"><meta name="viewport" content="width=device-width">
        <title>Pair MyHID</title>
        <body style="font: 1.1rem system-ui; max-width: 30rem; margin: 3rem auto; padding: 1rem">
        <h1>Pair this browser</h1>
        <p>In PCServer, open PhoneButtons and choose Show pairing QR. Scan it with your phone and tap Pair phone.</p>
        <p>If pairing opened in a QR scanner's preview, open the invitation in your regular browser. If PCServer still shows a phone is paired, remove that pairing before creating a new invitation.</p>
        </body></html>
        """;

    private const string PairPage = """
        <!doctype html><html lang="en"><meta charset="utf-8"><meta name="viewport" content="width=device-width">
        <title>Pair MyHID</title>
        <body style="font: 1.1rem system-ui; max-width: 30rem; margin: 3rem auto; padding: 1rem">
        <h1>Pair MyHID</h1><p>Link this browser to the Windows PC that created this invitation.</p>
        <button id="pair" style="font: inherit; padding: .7rem">Pair phone</button><p id="status" role="status"></p>
        <script>
        const code = location.hash.slice(1);
        history.replaceState(null, "", location.pathname);
        document.getElementById("pair").onclick = async function () {
          this.disabled = true;
          try {
            const response = await fetch("/pair", { method: "POST", headers: { "X-MyHID-Invitation": code } });
            if (!response.ok) throw new Error("This invitation is unavailable. Create a new one in PCServer.");
            const result = await response.json();
            location.replace(result.open);
          } catch (error) {
            document.getElementById("status").textContent = error.message;
            this.disabled = false;
          }
        };
        </script></body></html>
        """;

    private const string QrPage = """
        <!doctype html><html lang="en"><meta charset="utf-8"><meta name="viewport" content="width=device-width">
        <title>MyHID phone invitation</title>
        <body style="font: 1.1rem system-ui; max-width: 30rem; margin: 3rem auto; padding: 1rem">
        <h1>Pair a phone</h1><p>Scan this QR code within five minutes and tap Pair phone.</p>
        <div id="qr"></div><p><a id="link">Open the invitation</a></p>
        <script src="/shared/vendor/qrcode.min.js"></script>
        <script>
        const invite = decodeURIComponent(location.hash.slice(1));
        history.replaceState(null, "", location.pathname);
        if (/^https?:\/\/[^/]+\/pair#[A-F0-9]{64}$/.test(invite)) {
          new QRCode(document.getElementById("qr"), { text: invite, width: 256, height: 256 });
          document.getElementById("link").href = invite;
        }
        </script></body></html>
        """;
}
