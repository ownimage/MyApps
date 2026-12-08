using System.IO;
using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading.Channels;
using Microsoft.AspNetCore.WebUtilities;

namespace MyHid.PCServer;

internal sealed class PeerLink(Configuration config, InputRouter router, Action<string> log)
{
    internal const int Port = 7801;
    private const string InvitationPrefix = "MYHID1-";
    private const int CredentialBytes = 32;
    private readonly object _sync = new();
    private string? _invitation;
    private DateTime _expires;
    private Link? _active;
    private bool _attempting;
    private CancellationTokenSource? _connecting;
    private int _generation;
    public string Status { get; private set; } = "Disconnected";
    public bool Connected { get { lock (_sync) return _active?.Ready == true; } }
    public record Credential(string Token, string? Address, string? Fingerprint);

    public string Invitation(string ip, X509Certificate2 certificate)
    {
        if (!IPAddress.TryParse(ip, out var address) || !UsableAddress(address))
            throw new ArgumentException("Connect this PC to the LAN before creating an invitation.");

        lock (_sync)
        {
            if (Stored() is not null || _attempting || _active is not null)
                throw new InvalidOperationException("Remove the current PC pairing before creating an invitation.");
            byte[] token = RandomNumberGenerator.GetBytes(CredentialBytes);
            _invitation = Convert.ToHexString(token);
            _expires = DateTime.UtcNow.AddMinutes(5);
            byte[] bytes = [.. address.GetAddressBytes(), .. certificate.GetCertHash(HashAlgorithmName.SHA256), .. token];
            return InvitationPrefix + WebEncoders.Base64UrlEncode(bytes);
        }
    }

    public Task Connect(string invitation) => Dial(ParseInvitation(invitation), true);

    internal static Credential ParseInvitation(string invitation)
    {
        const string error = "Paste the complete invitation copied from the other PC.";
        string code = invitation.Trim();
        if (!code.StartsWith(InvitationPrefix, StringComparison.Ordinal))
            throw new ArgumentException(error);

        string payload = code[InvitationPrefix.Length..];
        if (payload.Length is not (91 or 107) ||
            payload.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not ('-' or '_')))
            throw new ArgumentException(error);

        byte[] bytes = WebEncoders.Base64UrlDecode(payload);
        int addressLength = bytes.Length - 2 * CredentialBytes;
        if (addressLength is not (4 or 16)) throw new ArgumentException(error);
        var address = new IPAddress(bytes.AsSpan(0, addressLength));
        if (!UsableAddress(address)) throw new ArgumentException(error);

        var fingerprint = Convert.ToHexString(bytes.AsSpan(addressLength, CredentialBytes));
        var token = Convert.ToHexString(bytes.AsSpan(addressLength + CredentialBytes, CredentialBytes));
        return new(token, address.ToString(), fingerprint);
    }

    private static bool UsableAddress(IPAddress address) =>
        !IPAddress.IsLoopback(address) && !address.Equals(IPAddress.Any) && !address.Equals(IPAddress.IPv6Any) &&
        !address.IsIPv6LinkLocal && !address.IsIPv6Multicast;

    public void Reconnect()
    {
        var credential = Stored();
        if (credential?.Address is not null) _ = Dial(credential, false);
    }

    public void Remove()
    {
        lock (_sync)
        {
            config.ChangePairing(root => root.Remove("pcPeer"));
            _invitation = null;
            ++_generation;
            _connecting?.Cancel();
            _active?.Stop.Cancel();
            Status = "Disconnected";
        }
    }

    public void Disconnect()
    {
        lock (_sync)
        {
            ++_generation;
            _connecting?.Cancel();
            _active?.Stop.Cancel();
        }
    }

    public bool Authorize(string token)
    {
        lock (_sync)
        {
            if (_active is not null || _attempting) return false;
            var stored = Stored();
            if (stored is not null) return stored.Address is null && Matches(stored.Token, token);
            if (DateTime.UtcNow > _expires || !Matches(_invitation, token)) return false;
            config.ChangePairing(root => root["pcPeer"] = System.Text.Json.JsonSerializer.SerializeToNode(
                new Credential(token, null, null), Configuration.Json));
            _invitation = null;
            return true;
        }
    }

    public async Task Accept(WebSocket socket, string token, CancellationToken cancel)
    {
        Link link;
        lock (_sync)
        {
            if (_active is not null || _attempting || !Authorize(token)) return;
            _active = link = new(socket);
        }
        await Run(link, cancel, announce: true);
    }

    public void Publish(InputFrame frame)
    {
        lock (_sync)
        {
            if (_active?.Ready == true && !_active.Frames.Writer.TryWrite(frame)) _active.Stop.Cancel();
        }
    }

    private async Task Dial(Credential credential, bool pairing)
    {
        int generation;
        using var attempt = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        lock (_sync)
        {
            if (_active is not null || _attempting || (pairing && Stored() is not null))
            {
                if (pairing) throw new InvalidOperationException("Remove the current PC pairing first.");
                return;
            }
            if (!pairing && Stored() != credential) return;
            _attempting = true;
            generation = _generation;
            _connecting = attempt;
        }

        var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("Authorization", "Bearer " + credential.Token);
        socket.Options.RemoteCertificateValidationCallback = (_, certificate, _, _) =>
            certificate is not null && Matches(credential.Fingerprint, Fingerprint(certificate));
        Link? link = null;
        try
        {
            var uri = new UriBuilder("wss", credential.Address!, Port, "/peer/v1").Uri;
            await socket.ConnectAsync(uri, attempt.Token);
            if (await Wire.Read(socket, attempt.Token) != "pcserver/1")
                throw new InvalidDataException("The receiving PC rejected the connection.");
            lock (_sync)
            {
                if (generation != _generation) return;
                if (pairing) config.ChangePairing(root => root["pcPeer"] =
                    System.Text.Json.JsonSerializer.SerializeToNode(credential, Configuration.Json));
                _active = link = new(socket);
                _attempting = false;
                _connecting = null;
            }
            _ = FinishDial(link);
        }
        catch (Exception ex) when (ex is WebSocketException or IOException or OperationCanceledException)
        {
            if (pairing) throw new InvalidOperationException("Could not pair. Check the address, firewall and invitation.", ex);
            lock (_sync) if (generation == _generation) Status = "Waiting for paired PC";
        }
        finally
        {
            if (link is null)
            {
                socket.Dispose();
                lock (_sync)
                {
                    _attempting = false;
                    _connecting = null;
                }
            }
        }
    }

    private async Task FinishDial(Link link)
    {
        using (link.Socket) await Run(link, CancellationToken.None, announce: false);
    }

    private async Task Run(Link link, CancellationToken cancel, bool announce)
    {
        using var life = CancellationTokenSource.CreateLinkedTokenSource(cancel, link.Stop.Token);
        try
        {
            if (announce) await Wire.Send(link.Socket, "pcserver/1", life.Token);
            lock (_sync)
            {
                link.Ready = true;
                Status = "Connected";
            }
            log("PC connected");
            var read = ReadPeer(link.Socket, life.Token);
            var send = SendPeer(link, life.Token);
            await Task.WhenAny(read, send);
            life.Cancel();
            await Task.WhenAll(read, send);
        }
        catch (Exception ex) when (ex is OperationCanceledException or WebSocketException or IOException or System.Text.Json.JsonException)
        {
            if (!life.IsCancellationRequested) log("PC connection: " + ex.Message);
        }
        finally
        {
            router.Release("peer");
            lock (_sync)
            {
                _active = null;
                link.Stop.Dispose();
                Status = Stored() is null ? "Disconnected" : "Waiting for paired PC";
            }
        }
    }

    private async Task ReadPeer(WebSocket socket, CancellationToken token)
    {
        while (true)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(8));
            string? text = await Wire.Read(socket, timeout.Token);
            if (text is null) return;
            if (text == "heartbeat") continue;
            var frame = Wire.Decode<InputFrame>(text);
            router.Receive("peer", frame);
        }
    }

    private static async Task SendPeer(Link link, CancellationToken token)
    {
        while (true)
        {
            using var tick = CancellationTokenSource.CreateLinkedTokenSource(token);
            tick.CancelAfter(TimeSpan.FromSeconds(2));
            string payload;
            try { payload = Wire.Encode(await link.Frames.Reader.ReadAsync(tick.Token)); }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { payload = "heartbeat"; }
            await Wire.Send(link.Socket, payload, token);
        }
    }

    private Credential? Stored() => config.ReadPairing(root =>
        root["pcPeer"] is { } value ? Wire.Decode<Credential>(value.ToJsonString()) : null);

    public static string Token() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    public static bool Matches(string? expected, string actual) => expected is not null &&
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(actual));
    private static string Fingerprint(X509Certificate certificate) => certificate.GetCertHashString(HashAlgorithmName.SHA256);

    public static X509Certificate2 Certificate(string folder)
    {
        string path = Path.Combine(folder, "peer.pfx");
        if (File.Exists(path)) return new(path, (string?)null, X509KeyStorageFlags.UserKeySet);
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=MyHID PCServer", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(10));
        byte[] data = certificate.Export(X509ContentType.Pfx);
        File.WriteAllBytes(path, data);
        return new(data, (string?)null, X509KeyStorageFlags.UserKeySet);
    }

    private sealed class Link(WebSocket socket)
    {
        public WebSocket Socket { get; } = socket;
        public CancellationTokenSource Stop { get; } = new();
        public Channel<InputFrame> Frames { get; } = Channel.CreateBounded<InputFrame>(512);
        public bool Ready { get; set; }
    }
}
