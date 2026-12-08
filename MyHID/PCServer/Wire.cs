using System.IO;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace MyHid.PCServer;

internal static class Wire
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public static string Encode<T>(T value) => JsonSerializer.Serialize(value, Json);
    public static T? Decode<T>(string value) => JsonSerializer.Deserialize<T>(value, Json);

    public static async Task<string?> Read(WebSocket socket, CancellationToken cancel)
    {
        using var payload = new MemoryStream();
        var buffer = new byte[4096];
        while (true)
        {
            var frame = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), cancel);
            if (frame.MessageType == WebSocketMessageType.Close) return null;
            if (frame.MessageType != WebSocketMessageType.Text || payload.Length + frame.Count > 8192)
                throw new InvalidDataException("Unexpected WebSocket message.");
            payload.Write(buffer, 0, frame.Count);
            if (frame.EndOfMessage) return Encoding.UTF8.GetString(payload.GetBuffer(), 0, (int)payload.Length);
        }
    }

    public static Task Send(WebSocket socket, string data, CancellationToken cancel) =>
        socket.SendAsync(new ArraySegment<byte>(Encoding.UTF8.GetBytes(data)), WebSocketMessageType.Text, true, cancel);
}
