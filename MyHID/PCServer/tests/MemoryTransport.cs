using System.Collections.Concurrent;
using System.IO;
using System.IO.Pipelines;
using System.Net;
using System.Net.Http;
using System.Threading.Channels;
using Microsoft.AspNetCore.Connections;

internal sealed class MemoryTransport : IConnectionListenerFactory
{
    private readonly ConcurrentDictionary<int, Listener> _listeners = new();

    public ValueTask<IConnectionListener> BindAsync(EndPoint endpoint, CancellationToken token = default)
    {
        var listener = new Listener(endpoint);
        _listeners[((IPEndPoint)endpoint).Port] = listener;
        return ValueTask.FromResult<IConnectionListener>(listener);
    }

    public async ValueTask<Stream> Connect(SocketsHttpConnectionContext context, CancellationToken token)
    {
        var listener = _listeners[context.DnsEndPoint.Port];
        var toServer = new Pipe();
        var toClient = new Pipe();
        var connection = new DefaultConnectionContext(Guid.NewGuid().ToString())
        {
            LocalEndPoint = listener.EndPoint,
            RemoteEndPoint = new IPEndPoint(IPAddress.Loopback, 49152),
            Transport = new Duplex(toServer.Reader, toClient.Writer)
        };
        await listener.Pending.Writer.WriteAsync(connection, token);
        return new DuplexStream(toClient.Reader.AsStream(), toServer.Writer.AsStream());
    }

    private sealed record Duplex(PipeReader Input, PipeWriter Output) : IDuplexPipe;

    private sealed class Listener(EndPoint endpoint) : IConnectionListener
    {
        public EndPoint EndPoint { get; } = endpoint;
        public Channel<ConnectionContext> Pending { get; } = Channel.CreateUnbounded<ConnectionContext>();
        public async ValueTask<ConnectionContext?> AcceptAsync(CancellationToken token = default) =>
            await Pending.Reader.WaitToReadAsync(token) && Pending.Reader.TryRead(out var connection) ? connection : null;
        public ValueTask UnbindAsync(CancellationToken token = default) => DisposeAsync();
        public ValueTask DisposeAsync()
        {
            Pending.Writer.TryComplete();
            return ValueTask.CompletedTask;
        }
    }

    private sealed class DuplexStream(Stream input, Stream output) : Stream
    {
        public override bool CanRead => true;
        public override bool CanWrite => true;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => output.Flush();
        public override Task FlushAsync(CancellationToken cancellationToken) => output.FlushAsync(cancellationToken);
        public override int Read(byte[] buffer, int offset, int count) => input.Read(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            input.ReadAsync(buffer, cancellationToken);
        public override void Write(byte[] buffer, int offset, int count) => output.Write(buffer, offset, count);
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) =>
            output.WriteAsync(buffer, cancellationToken);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                input.Dispose();
                output.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
