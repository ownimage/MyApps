using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Net.WebSockets;
using Microsoft.AspNetCore.Connections;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using MyHid.PCServer;

using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(35));
var token = limit.Token;
string folder = Path.Combine(Path.GetTempPath(), "MyHID-PCServer-test-" + Guid.NewGuid().ToString("N"));
bool useTcp = args.Contains("--tcp");
var memory = new MemoryTransport();
try
{
    CheckApplicationFilters();
    if (args.Contains("--applications-only")) return;
    if (args.Contains("--midi-only")) { await CheckMidiEnhancements(); return; }
    CheckDesktop(args.Contains("--desktop-images"));
    if (args.Contains("--desktop-only")) return;
    await CheckMidiEnhancements();
    CheckMouseProbe();
    CheckMidiDeviceCallback();
    var config = new Configuration(folder);
    var transitions = new ConcurrentQueue<(OutputCode Code, bool Down)>();
    var output = new InputOutput(Console.WriteLine, (code, down) => transitions.Enqueue((code, down)));
    var router = new InputRouter(config, output);
    var peer = new PeerLink(config, router, Console.WriteLine);
    using var certificate = PeerLink.Certificate(folder);
    var service = new PhoneServer(config, peer, router, output, certificate, Console.WriteLine, folder);
    try
    {
        await service.Start(useTcp ? null : builder =>
        {
            builder.Services.RemoveAll<IConnectionListenerFactory>();
            builder.Services.AddSingleton<IConnectionListenerFactory>(memory);
        });
        await Run();
    }
    finally
    {
        peer.Disconnect();
        await service.Stop();
    }

    async Task Run()
    {
        const string origin = "http://127.0.0.1:5000";
        var cookies = new CookieContainer();
        using var phoneTransport = Transport();
        phoneTransport.CookieContainer = cookies;
        using var browser = new HttpClient(phoneTransport, disposeHandler: false) { BaseAddress = new(origin) };
        Require((await browser.GetAsync("/MyHID/editor", token)).StatusCode == HttpStatusCode.Forbidden,
            "desktop editor requires a PCServer launch");
        Require((await browser.GetAsync("/api/layouts", token)).StatusCode == HttpStatusCode.Forbidden, "unpaired API blocked");
        const string hostedOrigin = "https://ownimage.github.io";
        using var hostedPreflight = new HttpRequestMessage(HttpMethod.Options, "/pair/hosted");
        hostedPreflight.Headers.Add("Origin", hostedOrigin);
        hostedPreflight.Headers.Add("Access-Control-Request-Method", "POST");
        hostedPreflight.Headers.Add("Access-Control-Request-Headers", "X-MyHID-Invitation");
        using var preflightReply = await browser.SendAsync(hostedPreflight, token);
        Require(preflightReply.IsSuccessStatusCode &&
            preflightReply.Headers.TryGetValues("Access-Control-Allow-Origin", out var allowedOrigins) &&
            allowedOrigins.Single() == hostedOrigin, "MyApps can exchange a PCServer invitation from its own origin");
        using var unpairedPage = await browser.GetAsync("/MyHID/", token);
        Require(unpairedPage.StatusCode == HttpStatusCode.Forbidden &&
            (await unpairedPage.Content.ReadAsStringAsync(token)).Contains("Show pairing QR"),
            "unpaired phone gets pairing instructions instead of attempting a socket connection");
        Require((await browser.GetAsync("/socket.io?EIO=4&transport=polling", token)).StatusCode == HttpStatusCode.Forbidden,
            "Socket.IO endpoint without trailing slash still requires pairing");
        Require((await browser.GetStringAsync("/MyHID/js/socket.js", token)).Contains("websocket"), "published phone assets");
        using var editorTransport = Transport();
        editorTransport.AllowAutoRedirect = false;
        using var editor = new HttpClient(editorTransport, disposeHandler: false) { BaseAddress = new(origin) };
        string editorLink = service.CreateEditorAddress();
        using var nonlocal = new HttpRequestMessage(HttpMethod.Get, editorLink);
        nonlocal.Headers.Host = "phone.example:5000";
        Require((await editor.SendAsync(nonlocal, token)).StatusCode == HttpStatusCode.Forbidden,
            "desktop editor cannot be opened through the phone origin");
        using var openedEditor = await editor.GetAsync(editorLink, token);
        Require(openedEditor.StatusCode == HttpStatusCode.Redirect &&
            openedEditor.Headers.Location?.OriginalString == "/MyHID/editor", "desktop link opens the editor and clears its ticket");
        Require((await editor.GetAsync(editorLink, token)).StatusCode == HttpStatusCode.Forbidden,
            "desktop editor ticket can only be used once");
        string editorPage = await editor.GetStringAsync("/MyHID/editor", token);
        Require(editorPage.Contains("window.myhidPCServerEditor = true") &&
            !editorPage.Contains(">Launch</a>"), "editor uses PhoneButtons with the app launcher removed");
        Require((await editor.PostAsJsonAsync("/api/save-layout",
            new { key = "desktop-test", displayName = "Desktop test", rows = 3 }, token)).IsSuccessStatusCode,
            "desktop editor can save a layout without pairing a phone");
        Require((await editor.GetAsync("/socket.io/?EIO=4&transport=websocket", token)).StatusCode == HttpStatusCode.Forbidden &&
            !service.Paired, "desktop editor neither consumes phone pairing nor grants input replay");
        Require((await editor.GetAsync("/PlanMyDay/", token)).StatusCode == HttpStatusCode.NotFound,
            "PCServer does not serve other MyApps applications");
        var qr = await browser.GetStringAsync("/phone-qr", token);
        Require(qr.Contains("new QRCode"), "QR page served");

        var invitation = new Uri(service.Invite(origin));
        using var pair = new HttpRequestMessage(HttpMethod.Post, "/pair");
        pair.Headers.Add("X-MyHID-Invitation", invitation.Fragment[1..]);
        using var paired = await browser.SendAsync(pair, token);
        Require(paired.IsSuccessStatusCode, "phone accepts invitation");
        string? phonePage = (string?)JsonNode.Parse(await paired.Content.ReadAsStringAsync(token))?["open"];
        Require(phonePage == "/MyHID/connect", "QR pairing opens a fresh PCServer-specific page");
        using var pairedPage = await browser.GetAsync(phonePage, token);
        string pairedHtml = await pairedPage.Content.ReadAsStringAsync(token);
        Require(pairedPage.Headers.CacheControl?.NoStore == true && pairedHtml.Contains("window.myhidPCServer = true") &&
            !pairedHtml.Contains(">Launch</a>"), "paired phone gets the uncached PCServer page without the app launcher");
        Require((await browser.GetAsync("/api/layouts", token)).IsSuccessStatusCode, "paired phone may read layouts");
        using var copied = new HttpRequestMessage(HttpMethod.Post, "/pair");
        copied.Headers.Add("X-MyHID-Invitation", invitation.Fragment[1..]);
        Require((await browser.SendAsync(copied, token)).StatusCode == HttpStatusCode.Forbidden, "phone invitation consumed");
        using var cross = new HttpRequestMessage(HttpMethod.Get, "/api/layouts");
        cross.Headers.Add("Origin", "https://other.example");
        Require((await browser.SendAsync(cross, token)).StatusCode == HttpStatusCode.Forbidden, "cross-origin API blocked");

        Require((await browser.PostAsJsonAsync("/api/save-layout",
            new { key = "test", displayName = "Test layout", rows = 4, hid = new
                { enabled = true, axes = new { rx = new { positive = "F15" } } } }, token)).IsSuccessStatusCode,
            "layout save");
        Require((await browser.PostAsJsonAsync("/api/save-layout-button",
            new { layout = "test", index = 2, name = "Test button", key = "F13", press = "hold" }, token)).IsSuccessStatusCode,
            "layout button save");
        var layouts = JsonNode.Parse(await browser.GetStringAsync("/api/layouts", token))!["layouts"]!.AsArray();
        Require(layouts.Any(layout => (string?)layout?["key"] == "desktop-test"), "phone sees layouts saved by the desktop browser");
        Require(layouts.Single(x => (string?)x?["key"] == "test")?["buttons"]?[2]?["name"]?.GetValue<string>() ==
            "Test button", "saved button visible");
        Require((await browser.PostAsJsonAsync("/api/save-app-layout",
            new { name = "Test app", layout = "test" }, token)).IsSuccessStatusCode, "phone app assignment save");
        string settingsPath = Path.Combine(folder, "config.json");
        Require(File.Exists(settingsPath), "PhoneButtons saves to config.json");
        var saved = JsonNode.Parse(File.ReadAllText(settingsPath))!;
        Require((string?)saved["layouts"]?["test"]?["buttons"]?[2]?["key"] == "F13" &&
            (string?)saved["layouts"]?["test"]?["hid"]?["axes"]?["rx"]?["positive"] == "F15" &&
            (string?)saved["layouts"]?["test"]?["hid"]?["axes"]?["tz"]?["negative"] == "F24" &&
            (string?)saved["app-layouts"]?["Test app"] == "test" && saved["phoneToken"] is null,
            "config.json contains phone mappings and excludes pairing credentials");

        using var phone = new ClientWebSocket();
        phone.Options.SetRequestHeader("Origin", origin);
        await phone.ConnectAsync(new("ws://127.0.0.1:5000/socket.io/?EIO=4&transport=websocket"), browser, token);
        Require((await Wire.Read(phone, token))?.StartsWith("0{") == true, "Engine.IO open");
        await Wire.Send(phone, "40", token);
        Require((await Wire.Read(phone, token))?.StartsWith("40{") == true, "Socket.IO namespace open");

        string invitationCode = peer.Invitation("192.0.2.42", certificate);
        var pcInvite = PeerLink.ParseInvitation("  " + invitationCode + "\r\n");
        Require(pcInvite.Address == "192.0.2.42" &&
            pcInvite.Fingerprint == certificate.GetCertHashString(HashAlgorithmName.SHA256),
            "PC invitation carries the LAN address and TLS fingerprint in one code");
        try
        {
            _ = PeerLink.ParseInvitation(invitationCode[..^1]);
            throw new InvalidOperationException("FAIL: truncated invitation accepted");
        }
        catch (ArgumentException) { Console.WriteLine("PASS: truncated PC invitation rejected"); }
        using var pc = new ClientWebSocket();
        using var pcTransport = Transport();
        pcTransport.SslOptions.RemoteCertificateValidationCallback = (_, cert, _, _) =>
            cert?.GetCertHashString(HashAlgorithmName.SHA256) == pcInvite.Fingerprint;
        using var pcHttp = new HttpMessageInvoker(pcTransport, disposeHandler: false);
        pc.Options.SetRequestHeader("Authorization", "Bearer " + pcInvite.Token);
        var target = new UriBuilder("wss", useTcp ? "127.0.0.1" : pcInvite.Address!, PeerLink.Port, "/peer/v1").Uri;
        await pc.ConnectAsync(target, pcHttp, token);
        Require(await Wire.Read(pc, token) == "pcserver/1", "pinned PC pairing handshake");
        await WaitFor(() => service.Connected && peer.Connected, "phone and PC occupy separate slots");
        peer.Publish(new("midi", 0xB0, 1, 127));
        var returnFrame = Wire.Decode<InputFrame>((await Wire.Read(pc, token))!);
        Require(returnFrame == new InputFrame("midi", 0xB0, 1, 127), "receiver can also forward captures to its peer");

        router.ApplyMidiMap(MidiMappings.Read(JsonValue.Create("note * 60 = F13")));
        await Wire.Send(pc, Wire.Encode(new InputFrame("midi", 0x90, 60, 100)), token);
        await WaitFor(() => transitions.Any(item => item.Code.Key == 0x7C && item.Down), "remote MIDI note reached replay");
        await Wire.Send(phone, """42["key_down",{"key":"F14"}]""", token);
        await WaitFor(() => transitions.Any(item => item.Code.Key == 0x7D && item.Down), "phone hold reached replay");
        await Wire.Send(phone, """42["ping",{"t":123}]""", token);
        await ReadUntil(phone, """42["pong",""");
        await Wire.Send(pc, Wire.Encode(new InputFrame("mouse", E: 1)), token);
        await WaitFor(() => transitions.Any(item => item.Code.Down == 2 && item.Down), "remote mouse down reached replay");
        pc.Abort();
        await WaitFor(() => transitions.Any(item => item.Code.Key == 0x7C && !item.Down) &&
            transitions.Any(item => item.Code.Down == 2 && !item.Down), "PC disconnect releases MIDI and mouse");
        Require(!transitions.Any(item => item.Code.Key == 0x7D && !item.Down), "phone hold survives peer disconnect");
        service.Remove();
        await WaitFor(() => transitions.Any(item => item.Code.Key == 0x7D && !item.Down), "phone revocation releases held keys");
        Require((await browser.GetAsync("/api/layouts", token)).StatusCode == HttpStatusCode.Forbidden, "revoked phone blocked");
        await WaitFor(() => !service.Connected, "local phone slot is available again");

        string hostedInvitation = new Uri(service.Invite("https://pcserver.example")).Fragment[1..];
        using var hostedTransport = Transport();
        using var hosted = new HttpClient(hostedTransport, disposeHandler: false) { BaseAddress = new(origin) };
        using var foreignPair = new HttpRequestMessage(HttpMethod.Post, "/pair/hosted");
        foreignPair.Headers.Add("Origin", "https://other.example");
        foreignPair.Headers.Add("X-MyHID-Invitation", hostedInvitation);
        Require((await hosted.SendAsync(foreignPair, token)).StatusCode == HttpStatusCode.Forbidden,
            "another origin cannot redeem a hosted invitation");
        hosted.DefaultRequestHeaders.Add("Origin", hostedOrigin);
        using var hostPair = new HttpRequestMessage(HttpMethod.Post, "/pair/hosted");
        hostPair.Headers.Add("X-MyHID-Invitation", hostedInvitation);
        using var hostPairReply = await hosted.SendAsync(hostPair, token);
        Require(hostPairReply.IsSuccessStatusCode && !hostPairReply.Headers.Contains("Set-Cookie") &&
            hostPairReply.Headers.GetValues("Access-Control-Allow-Origin").Single() == hostedOrigin,
            "hosted phone pairing returns a credential without cookies");
        string controllerToken = (string)JsonNode.Parse(await hostPairReply.Content.ReadAsStringAsync(token))!["token"]!;
        Require((await hosted.GetAsync("/api/layouts", token)).StatusCode == HttpStatusCode.Forbidden,
            "MyApps origin alone cannot read layouts");
        hosted.DefaultRequestHeaders.Authorization = new("Bearer", controllerToken);
        Require((await hosted.GetAsync("/api/layouts", token)).IsSuccessStatusCode, "hosted phone can read layouts with its credential");

        var socketUri = new Uri("ws://127.0.0.1:5000/socket.io/?EIO=4&transport=websocket");
        using var badSocket = new ClientWebSocket();
        badSocket.Options.SetRequestHeader("Origin", hostedOrigin);
        await badSocket.ConnectAsync(socketUri, hosted, token);
        await Wire.Read(badSocket, token);
        await Wire.Send(badSocket, "40", token);
        Require((await Wire.Read(badSocket, token))?.StartsWith("44{") == true && !service.Connected,
            "unauthenticated hosted socket cannot claim the phone slot");
        using var hostedSocket = new ClientWebSocket();
        hostedSocket.Options.SetRequestHeader("Origin", hostedOrigin);
        await hostedSocket.ConnectAsync(socketUri, hosted, token);
        Require((await Wire.Read(hostedSocket, token))?.StartsWith("0{") == true, "hosted WebSocket opens Engine.IO");
        await Wire.Send(hostedSocket, "40" + Wire.Encode(new { token = controllerToken }), token);
        Require((await Wire.Read(hostedSocket, token))?.StartsWith("40{") == true, "hosted phone authenticates to Socket.IO");
        await Wire.Send(hostedSocket, """42["key_down",{"key":"F22"}]""", token);
        await WaitFor(() => transitions.Any(item => item.Code.Key == 0x85 && item.Down), "hosted phone input reaches replay");
        service.Remove();
        await WaitFor(() => transitions.Any(item => item.Code.Key == 0x85 && !item.Down), "revoking hosted pairing releases held input");
        Require((await hosted.GetAsync("/api/layouts", token)).StatusCode == HttpStatusCode.Forbidden,
            "revoking hosted pairing also blocks its API credential");

        router.ApplyMidiMap(MidiMappings.Read(JsonValue.Create("cc 1 64 = F15")));
        router.Receive("local", new("midi", 0xB0, 64, 127));
        Require(transitions.Count(item => item.Code.Key == 0x7E) == 2, "local MIDI uses the same replay engine");
        var learn = new MidiLearn();
        learn.Begin();
        Require(learn.Observe(new("midi", 0xF8)) && learn.Observe(new("midi", 0x90, 61, 0)) &&
            learn.Learned is null, "learn ignores MIDI clock and note releases");
        Require(learn.Observe(new("midi", 0x91, 60, 100)) &&
            learn.Observe(new("midi", 0x92, 61, 100)) && learn.Learned == "note 2 60", "learn takes the first MIDI control");
        learn.Cancel();
        Require(!learn.Observe(new("midi", 0x91, 60, 100)), "learn stops after cancellation");

        string chord = MidiMappings.Join(MidiMappings.KeyId(Key.F20), ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Shift);
        var mapped = new Dictionary<string, MidiBinding>
        {
            ["note 2 60"] = new(chord, MidiAction.Down),
            ["note 2 61"] = new("alt+shift+ctrl+F20", MidiAction.Up),
            ["program 2 10"] = new("F21", MidiAction.Press)
        };
        config.Change(root => root["midiMappings"] = MidiMappings.Write(mapped));
        var reopened = new Configuration(folder);
        var restored = reopened.Read(root => MidiMappings.Read(root["midiMappings"]));
        Require(restored.OrderBy(pair => pair.Key).SequenceEqual(mapped.OrderBy(pair => pair.Key)),
            "keyboard actions and modifiers persist in config.json");
        router.ApplyMidiMap(restored);
        router.Receive("local", new("midi", 0x91, 60, 100));
        router.Receive("local", new("midi", 0x81, 60, 0));
        Require(transitions.Any(item => item.Code.Key == 0x83 && item.Down) &&
            !transitions.Any(item => item.Code.Key == 0x83 && !item.Down), "Key down survives MIDI note release");
        router.Receive("local", new("midi", 0x91, 61, 100));
        Require(transitions.Any(item => item.Code.Key == 0x83 && !item.Down), "Key up releases the chord from a separate MIDI control");
        router.Receive("local", new("midi", 0xC1, 10));
        Require(transitions.Count(item => item.Code.Key == 0x84) == 2, "Press taps the mapped key");
        Require(new Configuration(folder).Read(root => root["layouts"]?["test"]?["rows"]?.GetValue<int>()) == 4,
            "settings persisted through reload");
    }

    SocketsHttpHandler Transport()
    {
        var handler = new SocketsHttpHandler { UseProxy = false };
        if (!useTcp) handler.ConnectCallback = memory.Connect;
        return handler;
    }

    async Task ReadUntil(WebSocket socket, string prefix)
    {
        while (await Wire.Read(socket, token) is { } packet)
        {
            if (packet.StartsWith(prefix, StringComparison.Ordinal)) return;
            if (packet == "2") await Wire.Send(socket, "3", token);
        }
        throw new InvalidOperationException("Connection ended before " + prefix);
    }

    async Task WaitFor(Func<bool> ready, string message)
    {
        for (int i = 0; i < 100 && !ready(); i++) await Task.Delay(20, token);
        Require(ready(), message);
    }

    static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("FAIL: " + message);
        Console.WriteLine("PASS: " + message);
    }

    static void CheckApplicationFilters()
    {
        MidiApplicationOption[] apps = [new("", "All applications", null),
            new("Visible app", "Visible app", null, "visible.exe"),
            new("Background app", "Background app", null, "worker.exe", HasWindow: false),
            new("Saved app", "Saved app (not running)", null, HasWindow: false, Saved: true),
            new("Document editor", "Document editor", null, "WINWORD.EXE")];
        var visible = RunningApplications.Filter(apps, "", false, "");
        Require(visible.Select(app => app.Name).SequenceEqual(new[] { "", "Visible app", "Saved app", "Document editor" }),
            "application filter defaults to open windows plus saved mappings");
        Require(RunningApplications.Filter(apps, " ViSiBlE ", false, "").Last().Name == "Visible app" &&
            RunningApplications.Filter(apps, "word.exe", false, "").Last().Name == "Document editor",
            "application search matches partial names and executable names without case sensitivity");
        Require(RunningApplications.Filter(apps, "worker", false, "").Count == 1 &&
            RunningApplications.Filter(apps, "worker", true, "").Last().Name == "Background app",
            "background toggle includes matching background processes");
        Require(RunningApplications.Filter(apps, "saved", false, "").Last().Name == "Saved app" &&
            RunningApplications.Filter(apps, "no match", true, "").Single().Name == "",
            "saved apps remain searchable while All applications is always available");
    }

    static async Task CheckMidiEnhancements()
    {
        string path = Path.Combine(Path.GetTempPath(), "PCServer-midi-" + Guid.NewGuid().ToString("N"));
        try
        {
            Require(MidiMappings.FormatChord("ctrl+alt+shift+win+vk:44") == "Ctrl+Alt+Shift+Win+D" &&
                MidiMappings.FormatChord("ctrl+shift") == "Ctrl+Shift",
                "readable chords capitalize every modifier including modifier-only bindings");
            var debugLines = new List<string>();
            var debugOutput = new InputOutput(debugLines.Add, (_, _) => { }) { Debug = true };
            debugOutput.Act("local-midi", "test", "alt+vk:44", "tap");
            Require(debugLines.Single().Contains("Alt+D") && !debugLines.Single().Contains("vk:"),
                "input activity log displays readable MIDI chords");
            var config = new Configuration(path);
            var events = new ConcurrentQueue<(ushort Key, bool Down, long Time)>();
            var output = new InputOutput(_ => { }, (code, down) => events.Enqueue((code.Key, down, Environment.TickCount64)));
            var router = new InputRouter(config, output);
            var mappings = MidiMappings.Read(JsonNode.Parse("""
                {"note 1 60":{"key":"F13","action":"toggle"},
                 "note 1 61":{"key":"F14","action":"sequence","keys":["F14","ctrl+F15","F16"],"delayMs":45}}
                """));
            Require(mappings.ContainsKey("note 1 60"), "toggle action is loaded from configuration");
            router.ApplyMidiMap(mappings);
            router.Receive("local", new("midi", 0x90, 60, 100));
            router.Receive("local", new("midi", 0x80, 60));
            Require(events.Select(e => (e.Key, e.Down)).SequenceEqual(new[] { ((ushort)0x7C, true) }),
                "first toggle press holds key through note release");
            router.Receive("local", new("midi", 0x90, 60, 100));
            Require(events.Last().Key == 0x7C && !events.Last().Down && events.Count == 2,
                "second toggle press releases key");
            router.Receive("local", new("midi", 0x80, 60));
            router.Receive("local", new("midi", 0x90, 60, 100));
            router.Receive("local", new("resetMidi"));
            Require(!events.Last().Down, "MIDI reset releases toggled key");
            events.Clear();
            router.Receive("local", new("midi", 0x90, 61, 100));
            router.Receive("local", new("midi", 0x80, 61));
            await Task.Delay(180);
            Require(events.Select(e => (e.Key, e.Down)).SequenceEqual(new[] {
                ((ushort)0x7D,true), ((ushort)0x7D,false), ((ushort)0x11,true), ((ushort)0x7E,true),
                ((ushort)0x7E,false), ((ushort)0x11,false), ((ushort)0x7F,true), ((ushort)0x7F,false) }),
                "sequence emits ordered key chords after note release");
            var downs = events.Where(e => e.Down && e.Key != 0x11).ToArray();
            Require(downs[1].Time - downs[0].Time >= 40 && downs[2].Time - downs[1].Time >= 40,
                "configured delay separates sequence steps");
            events.Clear();
            router.Receive("local", new("midi", 0x90, 61, 100));
            router.Release("local");
            await Task.Delay(120);
            Require(events.Count == 2, "disconnect cancels remaining sequence steps");
            events.Clear();
            router.Receive("local", new("midi", 0x90, 61, 100));
            output.Enable(false);
            output.Enable(true);
            await Task.Delay(120);
            Require(events.Count == 2, "pausing replay cancels pending sequence even after replay resumes");
            config.Change(root =>
            {
                root["midiMappings"] = MidiMappings.Write(mappings);
                root["midiApplications"] = JsonNode.Parse("""
                    {"Editor":{"note 1 60":{"key":"F19","action":"toggle"}}}
                    """);
            });
            router.RefreshApplication("Editor");
            events.Clear();
            router.Receive("local", new("midi", 0x90, 60, 100));
            Require(events.Single().Key == 0x82 && events.Single().Down,
                "foreground application overrides the global MIDI control");
            router.RefreshApplication("Other app");
            Require(!events.Last().Down && events.Last().Key == 0x82,
                "switching application releases held toggle");
            events.Clear();
            router.Receive("local", new("midi", 0x90, 60, 100));
            Require(events.Single().Key == 0x7C && events.Single().Down,
                "unmapped application uses global defaults");
            router.RefreshApplication("Editor");
            events.Clear();
            router.Receive("local", new("midi", 0x90, 61, 100));
            router.RefreshApplication("Other app");
            await Task.Delay(120);
            Require(events.Count == 2 && events.First().Key == 0x7D,
                "application inherits other controls and switching cancels its sequence");
            var reopened = new Configuration(path);
            Require(reopened.Read(root => MidiMappings.ForApplication(root, "Editor")["note 1 60"].Key) == "F19",
                "application mapping survives configuration reload");
            var defaultDelay = MidiMappings.Read(JsonNode.Parse("""{"note 1 62":{"key":"F13","action":"sequence","keys":["F13","F14"]}}"""));
            Require((int?)MidiMappings.Write(defaultDelay)["note 1 62"]?["delayMs"] == 100,
                "sequence delay defaults to 100ms");
            var saved = MidiMappings.Write(mappings);
            Require((int?)saved["note 1 61"]?["delayMs"] == 45 && saved["note 1 61"]?["keys"]?.AsArray().Count == 3,
                "sequence steps and delay persist");
        }
        finally { if (Directory.Exists(path)) Directory.Delete(path, true); }
    }

    static void CheckMidiDeviceCallback()
    {
        var learn = new MidiLearn();
        var frames = new List<InputFrame>();
        using var capture = new MidiCapture(frame =>
        {
            frames.Add(frame);
            learn.Observe(frame);
        });

        learn.Begin();
        capture.OnMidi(0, 0x3C3, 0, 0x643C91, 0); // MIM_DATA, channel 2 note 60 at velocity 100.
        Require(frames.SequenceEqual(new[] { new InputFrame("midi", 0x91, 60, 100) }) &&
            learn.Learned == "note 2 60", "WinMM hardware note reaches MIDI learn");

        learn.Begin();
        capture.OnMidi(0, 0x3C3, 0, 0x7F40B0, 0); // MIM_DATA, channel 1 controller 64.
        Require(learn.Learned == "cc 1 64", "WinMM hardware controller reaches MIDI learn");

        learn.Begin();
        capture.OnMidi(0, 0x3C3, 0, 0x09C0, 0); // MIM_DATA, channel 1 program 9.
        Require(learn.Learned == "program 1 9", "WinMM hardware program change reaches MIDI learn");

        int beforeLongData = frames.Count;
        capture.OnMidi(0, 0x3C4, 0, 0x643C91, 0); // MIM_LONGDATA carries a buffer pointer.
        Require(frames.Count == beforeLongData, "WinMM long data is not decoded as a short MIDI message");
    }

    static void CheckMouseProbe()
    {
        const string first = "mouse-a", second = "mouse-a-extended";
        var probe = new MouseProbe();
        probe.Begin(MouseProbeKind.Identify, first, exact: true, now: 0);
        probe.Observe(first, 1000, 0, 0, now: 200);
        probe.Observe(first, 20, 0, 0, now: 260);
        probe.Observe(second, -20, 20, 0, now: 500);
        Require(probe.Poll(600) is null && probe.Poll(1160) == new MouseProbe.Result(MouseProbeKind.Identify, second),
            "Identify ignores the start click, samples every mouse, and selects the one that moved most");

        probe.Begin(MouseProbeKind.Rotate, first, exact: true, now: 0);
        probe.Observe(second, 0, 0, 1 << 6, now: 300);
        probe.Observe(first, 0, 0, 1, now: 400);
        Require(probe.Poll(450) is null, "button learn ignores other mice and left clicks");
        probe.Observe(first, 0, 0, 1 << 8, now: 500);
        Require(probe.Poll(500) == new MouseProbe.Result(MouseProbeKind.Rotate, first, 5), "button learn reports MB5");
        probe.Begin(MouseProbeKind.Identify, "", exact: false, now: 0);
        Require(probe.Poll(8000) == new MouseProbe.Result(MouseProbeKind.Identify, null), "identify times out without motion");
        Require(MouseProbe.MatchesDevice(second, first, exact: false) && !MouseProbe.MatchesDevice(second, first, exact: true),
            "exact dropdown selections distinguish devices and old substring filters still work");
    }

    static IEnumerable<DependencyObject> VisualChildren(DependencyObject parent)
    {
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(parent, i);
            yield return child;
            foreach (var nested in VisualChildren(child)) yield return nested;
        }
    }

    static void CheckDesktop(bool captureImages)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                var app = new App();
                app.InitializeComponent();
                var window = new MainWindow();
                WindowsTheme.Apply(window);
                var tabs = ((Grid)window.Content).Children.OfType<TabControl>().Single();
                Require(tabs.Items.Cast<TabItem>().Select(tab => (string)tab.Header)
                    .SequenceEqual(new[] { "Server", "Pairing", "Mouse", "MIDI", "PhoneButtons" }), "desktop tabs in order");
                var pairingPanel = (StackPanel)((ScrollViewer)((TabItem)tabs.Items[1]).Content).Content;
                Require(pairingPanel.Children.OfType<TextBox>().Select(field => field.Name)
                    .SequenceEqual(new[] { "PeerTicket" }), "PC pairing has one invitation field");
                Require(window.FindName("MouseFilter") is ComboBox &&
                    window.FindName("IdentifyMouse") is Button &&
                    window.FindName("LearnRotate") is Button && window.FindName("LearnTranslate") is Button,
                    "Mouse tab offers a device dropdown, Identify, and both button learners");
                Require(app.Resources["PageBrush"] is System.Windows.Media.SolidColorBrush &&
                    app.Resources["AccentBrush"] is System.Windows.Media.SolidColorBrush, "Windows theme resources loaded");
                app.Resources["SurfaceBrush"] = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(40, 40, 40));
                app.Resources["ForegroundBrush"] = System.Windows.Media.Brushes.White;
                app.Resources["AccentBrush"] = System.Windows.Media.Brushes.LightSkyBlue;
                app.Resources["OnAccentBrush"] = System.Windows.Media.Brushes.Black;
                var midi = (TabItem)window.FindName("MidiTab");
                var status = (TextBlock)window.FindName("MidiStatus");
                status.Text = "MIDI capture status";
                tabs.SelectedItem = midi;
                var layout = (Grid)window.Content;
                layout.Measure(new Size(850, 650));
                layout.Arrange(new Rect(0, 0, 850, 650));
                status.Text = "Off";
                layout.UpdateLayout();
                Rect Bounds(FrameworkElement element) => element.TransformToAncestor(layout)
                    .TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
                var stop = (Button)window.FindName("StopMidiButton");
                Require(Bounds(status).Top >= Bounds(stop).Top && Bounds(status).Bottom <= Bounds(stop).Bottom &&
                    Bounds(status).Left >= Bounds(stop).Right,
                    "MIDI Off status shares the capture buttons row");
                var backgroundToggle = (CheckBox)window.FindName("ShowBackgroundMidiApplications");
                var refresh = VisualChildren(layout).OfType<Button>().Single(button => (string?)button.Content == "Refresh apps");
                var applicationLabel = VisualChildren(layout).OfType<Label>().Single(label => (string?)label.Content == "Application");
                var allLabel = VisualChildren(layout).OfType<Label>().SingleOrDefault(label => (string?)label.Content == "ALL");
                Require(allLabel is not null && Math.Abs(Bounds(allLabel).Top - Bounds(applicationLabel).Top) < 1 &&
                    Bounds(backgroundToggle).Left >= Bounds(refresh).Right &&
                    Bounds(backgroundToggle).Top >= Bounds(refresh).Top && Bounds(backgroundToggle).Bottom <= Bounds(refresh).Bottom &&
                    string.IsNullOrEmpty(backgroundToggle.Content as string),
                    "ALL checkbox sits beside Refresh apps under the application label row");
                Require(status.Foreground is System.Windows.Media.SolidColorBrush foreground &&
                    foreground.Color == System.Windows.Media.Colors.White,
                    "MIDI status uses the dark panel foreground even with a light selected tab accent");
                var header = (ContentPresenter)midi.Template.FindName("HeaderPresenter", midi);
                Require(System.Windows.Documents.TextElement.GetForeground(header) is System.Windows.Media.SolidColorBrush headerForeground &&
                    headerForeground.Color == System.Windows.Media.Colors.Black,
                    "selected tab header uses the accent foreground");
                var list = (ListBox)window.FindName("MidiList");
                list.ItemsSource = Enumerable.Range(0, 80).Select(i => "Mapping " + i).ToArray();
                layout.Measure(new Size(850, 950));
                layout.Arrange(new Rect(0, 0, 850, 950));
                layout.UpdateLayout();
                double tall = list.ActualHeight;
                layout.Measure(new Size(850, 650));
                layout.Arrange(new Rect(0, 0, 850, 650));
                layout.UpdateLayout();
                Require(tall - list.ActualHeight > 200, "MIDI mapping list expands with window height");
                list.ScrollIntoView(list.Items[79]);
                list.UpdateLayout();
                var scroller = VisualChildren(list).OfType<ScrollViewer>().First();
                scroller.ScrollToBottom();
                layout.UpdateLayout();
                Require(scroller.VerticalOffset > 0 && scroller.ScrollableHeight > 0,
                    "expanded MIDI mapping list scrolls to the final mapping");
                Require(window.FindName("MidiApplication") is ComboBox applicationPicker && applicationPicker.ItemTemplate is not null,
                    "MIDI application dropdown has an icon template");
                var picker = (ComboBox)window.FindName("MidiApplication");
                Require(window.FindName("ApplicationSearchBox") is TextBox,
                    "application dropdown includes a search field");
                Require(window.FindName("ShowBackgroundMidiApplications") is CheckBox { IsChecked: false },
                    "application dropdown hides background applications by default");
                string uiPath = Path.Combine(Path.GetTempPath(), "PCServer-midi-ui-" + Guid.NewGuid().ToString("N"));
                try
                {
                    var config = new Configuration(uiPath);
                    config.Change(root => root["midiMappings"] = JsonNode.Parse("""{"note 1 60":{"key":"F13","action":"press"}}"""));
                    void SetField(string name, object value) => typeof(MainWindow).GetField(name,
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(window, value);
                    SetField("_config", config);
                    var held = new List<bool>();
                    var replay = new InputOutput(_ => { }, (_, down) => held.Add(down));
                    var router = new InputRouter(config, replay);
                    SetField("_router", router);
                    router.ApplyMidiMap(MidiMappings.Read(JsonNode.Parse("""{"note 1 60":{"key":"F13","action":"toggle"}}""")));
                    router.Receive("local", new("midi", 0x90, 60, 100));
                    SetField("_ready", true);
                    var applications = (ComboBox)window.FindName("MidiApplication");
                    var icon = RunningApplications.Icon(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"));
                    Require(icon is not null, "running application executable icon is extracted");
                    applications.ItemsSource = new[] { new MidiApplicationOption("", "All applications", null),
                        new MidiApplicationOption("Test app", "Test app", icon) };
                    applications.SelectedIndex = 1;
                    Require(list.Items.Count == 1 && list.Items[0].ToString()!.Contains("(default)"),
                        "application editor displays inherited default mappings");
                    list.SelectedIndex = 0;
                    Require(!((Button)window.FindName("RemoveMappingButton")).IsEnabled,
                        "inherited mapping cannot remove global default");
                    ((ComboBox)window.FindName("MidiActions")).SelectedValue = MidiAction.Sequence;
                    ((TextBox)window.FindName("MidiSequence")).Text = "alt+vk:44\nctrl+vk:31\nshift+vk:7C";
                    ((TextBox)window.FindName("MidiSequenceDelay")).Text = "75";
                    var save = (Button)window.FindName("SaveMidiMappingButton");
                    save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Require(config.Read(root => (int?)root["midiApplications"]?["Test app"]?["note 1 60"]?["delayMs"]) == 75 &&
                        config.Read(root => (string?)root["midiMappings"]?["note 1 60"]?["action"]) == "press",
                        "desktop editor saves app-specific sequence without changing global mapping");
                    layout.UpdateLayout();
                    var mappingStatus = (TextBlock)window.FindName("LearnStatus");
                    var removeMapping = (Button)window.FindName("RemoveMappingButton");
                    Require(mappingStatus.Text == "Mapping saved." && Bounds(mappingStatus).Top >= Bounds(removeMapping).Top &&
                        Bounds(mappingStatus).Bottom <= Bounds(removeMapping).Bottom && Bounds(mappingStatus).Left >= Bounds(removeMapping).Right,
                        "Mapping saved shares the Add and Remove mapping buttons row");
                    var sequence = (TextBox)window.FindName("MidiSequence");
                    Require(sequence.Text.Replace("\r", "") == "Alt+D\nCtrl+1\nShift+F13",
                        "saved sequence displays readable letters digits and function keys");
                    var append = ((StackPanel)window.FindName("MidiSequencePanel")).Children.OfType<WrapPanel>()
                        .SelectMany(panel => panel.Children.OfType<Button>()).Single();
                    append.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Require(sequence.Text.Replace("\r", "").EndsWith("\nAlt+D") && !sequence.Text.Contains("vk:"),
                        "appending a recorded key uses the same readable chord as the mapping list");
                    sequence.Text = "Alt+D\nCtrl+1\nShift+F13";
                    save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    string savedChord = config.Read(root => MidiMappings.Read(root["midiApplications"]?["Test app"])["note 1 60"].Keys![0]);
                    Require(InputOutput.BindingIdentity(savedChord) == InputOutput.BindingIdentity("alt+vk:44"),
                        "saving readable Alt+D preserves the original key without adding Shift");
                    Require(list.Items[0].ToString()!.Contains("Alt+D") && !list.Items[0].ToString()!.Contains("vk:"),
                        "mapping summary uses the same readable sequence chord");
                    layout.Measure(new Size(850, 850));
                    layout.Arrange(new Rect(0, 0, 850, 850));
                    layout.UpdateLayout();
                    Require(VisualChildren(applications).OfType<Image>().Any(image => image.Source == icon),
                        "selected application renders its icon beside its name");
                    var panelScroll = (ScrollViewer)window.FindName("MidiPanelScroll");
                    layout.Measure(new Size(640, 450));
                    layout.Arrange(new Rect(0, 0, 640, 450));
                    layout.UpdateLayout();
                    panelScroll.ScrollToBottom();
                    layout.UpdateLayout();
                    var savePosition = save.TransformToAncestor(panelScroll).Transform(new Point(0, 0));
                    Require(panelScroll.VerticalOffset > 0 && savePosition.Y >= 0 &&
                        savePosition.Y + save.ActualHeight <= panelScroll.ActualHeight + 1,
                        "small MIDI window scrolls all the way to Save mapping");
                    layout.Measure(new Size(850, 1000));
                    layout.Arrange(new Rect(0, 0, 850, 1000));
                    layout.UpdateLayout();
                    panelScroll.ScrollToTop();
                    layout.UpdateLayout();
                    if (captureImages)
                    {
                        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(850, 1000, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                        bitmap.Render(layout);
                        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
                        using var file = File.Create("work/pcserver-midi-editor.png");
                        encoder.Save(file);
                    }
                    ((Button)window.FindName("RemoveMappingButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Require(config.Read(root => MidiMappings.Read(root["midiApplications"]?["Test app"]).Count) == 0 &&
                        list.Items.Count == 1 && list.Items[0].ToString()!.Contains("(default)"),
                        "removing application override restores its inherited default");
                    held.Clear();
                    router.ApplyMidiMap(MidiMappings.Read(JsonNode.Parse("""{"note 1 60":{"key":"F13","action":"toggle"}}""")));
                    router.Receive("local", new("midi", 0x90, 60, 100));
                    ((Button)window.FindName("StopMidiButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Require(held.Count >= 2 && !held.Last(), "Stop MIDI releases toggle even without an open MIDI device");
                    var choices = new[] { new MidiApplicationOption("", "All applications", null),
                        new MidiApplicationOption("Test app", "Test app", icon),
                        new MidiApplicationOption("Document editor", "Document editor", icon, "WINWORD.EXE"),
                        new MidiApplicationOption("Worker", "Worker", null, "worker.exe", HasWindow: false),
                        new MidiApplicationOption("Saved closed", "Saved closed (not running)", null, HasWindow: false, Saved: true) };
                    SetField("_applicationChoices", choices);
                    var search = (TextBox)window.FindName("ApplicationSearchBox");
                    var background = (CheckBox)window.FindName("ShowBackgroundMidiApplications");
                    string selectedMapping = list.Items[0].ToString()!;
                    search.Text = "word.exe";
                    Require(applications.Items.OfType<MidiApplicationOption>().Select(app => app.Name)
                        .SequenceEqual(new[] { "", "Document editor" }) && list.Items[0].ToString() == selectedMapping,
                        "typing in popup filters applications without changing the mapping being edited");
                    var popup = (System.Windows.Controls.Primitives.Popup)applications.Template.FindName("PART_Popup", applications);
                    var popupContent = (FrameworkElement)popup.Child;
                    popupContent.Measure(new Size(750, 360));
                    popupContent.Arrange(new Rect(new Point(), popupContent.DesiredSize));
                    popupContent.UpdateLayout();
                    Require(VisualChildren(popupContent).Contains(search) && search.ActualHeight > 20 &&
                        VisualChildren(popupContent).OfType<ComboBoxItem>().Any(item => item.Content is MidiApplicationOption { Name: "Document editor" }),
                        "application popup renders its search box and filtered result together");
                    if (captureImages)
                    {
                        var popupImage = new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(popupContent.ActualWidth),
                            (int)Math.Ceiling(popupContent.ActualHeight), 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                        popupImage.Render(popupContent);
                        var popupEncoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                        popupEncoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(popupImage));
                        using var popupFile = File.Create("work/pcserver-midi-application-search.png");
                        popupEncoder.Save(popupFile);
                    }
                    using var keySource = new System.Windows.Interop.HwndSource(new System.Windows.Interop.HwndSourceParameters("MIDI search test")
                        { WindowStyle = 0, Width = 0, Height = 0 });
                    search.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, keySource, 0, Key.Enter) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
                    Require((string?)applications.SelectedValue == "Document editor" && search.Text.Length == 0,
                        "Enter chooses a filtered application and clears the search");
                    applications.SelectedValue = "Test app";
                    search.Text = "not found";
                    Require(((TextBlock)window.FindName("ApplicationSearchEmpty")).Visibility == Visibility.Visible,
                        "application search shows an empty-results message");
                    ((Button)window.FindName("ClearApplicationSearch")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Require(search.Text.Length == 0 && (string?)applications.SelectedValue == "Test app" &&
                        applications.Items.OfType<MidiApplicationOption>().Any(app => app.Name == "Saved closed") &&
                        !applications.Items.OfType<MidiApplicationOption>().Any(app => app.Name == "Worker"),
                        "Clear restores selected application and saved apps while hiding background processes");
                    search.Text = "worker";
                    background.IsChecked = true;
                    background.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Require(applications.Items.OfType<MidiApplicationOption>().Last().Name == "Worker" &&
                        config.Read(root => Configuration.Bool(root["capture"]?["midiShowBackground"])),
                        "background toggle updates results and saves the preference");
                    applications.SelectedIndex = 1;
                    search.Clear();
                    Require((string?)applications.SelectedValue == "Worker" &&
                        ((TextBlock)window.FindName("LearnStatus")).Text.Contains("override"),
                        "choosing a filtered application opens its mappings");
                    SetField("_ready", false);
                }
                finally { Directory.Delete(uiPath, true); }
                window.Close();
            }
            catch (Exception ex) { error = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error is not null) throw new InvalidOperationException("Desktop smoke test failed.", error);
    }
}
finally
{
    if (Directory.Exists(folder))
    {
        foreach (var file in Directory.EnumerateFiles(folder)) File.Delete(file);
        string icons = Path.Combine(folder, "icons");
        if (Directory.Exists(icons))
        {
            foreach (var file in Directory.EnumerateFiles(icons)) File.Delete(file);
            Directory.Delete(icons);
        }
        Directory.Delete(folder);
    }
}
