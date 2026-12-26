using System.Buffers.Binary;
using System.Collections.Concurrent;

namespace Aspire.Hosting.LocalStack.Azure.Integration.Tests.TestInfrastructure;

internal sealed record CapturedTlsConnection(string TargetPeer, string? TlsServerName);

/// <summary>
/// Passive loopback TCP pass-through observer that forwards raw TLS bytes unchanged to the target
/// local peer while recording the actual peer endpoint and parsing RFC 6066 SNI from TLS ClientHello.
/// Does not terminate TLS or alter certificates.
/// </summary>
internal sealed class WireTlsObserver : IDisposable
{
    private const int RecordHeaderLength = 5;
    private const byte Handshake = 0x16;

    private readonly TcpListener _listener;
    private readonly string _targetHost;
    private readonly int _targetPort;
    private readonly CancellationTokenSource _cts = new();
    private readonly ConcurrentQueue<CapturedTlsConnection> _connections = new();

    internal WireTlsObserver(string targetHost, int targetPort)
    {
        _targetHost = targetHost;
        _targetPort = targetPort;
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        ListenPort = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _ = Task.Run(AcceptLoopAsync, CancellationToken.None);
    }

    internal int ListenPort { get; }

    internal CapturedTlsConnection[] Connections => [.. _connections];

    public void Dispose()
    {
        _cts.Cancel();
        _listener.Dispose();
        _cts.Dispose();
    }

    private async Task AcceptLoopAsync()
    {
        while (!_cts.Token.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (SocketException)
            {
                break;
            }

            _ = Task.Run(() => ForwardAsync(client), CancellationToken.None);
        }
    }

    private async Task ForwardAsync(TcpClient incoming)
    {
        using (incoming)
        using (var upstream = new TcpClient())
        using (var relayCts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token))
        {
            try
            {
                await upstream.ConnectAsync(_targetHost, _targetPort, relayCts.Token).ConfigureAwait(false);
                var remoteEndpoint = FormatEndPoint(upstream.Client.RemoteEndPoint, _targetHost, _targetPort);

                await using var clientStream = incoming.GetStream();
                await using var upstreamStream = upstream.GetStream();

                var start = new byte[RecordHeaderLength];
                await clientStream.ReadExactlyAsync(start, relayCts.Token).ConfigureAwait(false);

                // The package asks for the certificate without TLS. That connection is passed on and says nothing about a name.
                if (start[0] == Handshake)
                {
                    // The length of the record stands in its last two header bytes. One read can end before the name.
                    Array.Resize(ref start, RecordHeaderLength + BinaryPrimitives.ReadUInt16BigEndian(start.AsSpan(RecordHeaderLength - 2)));
                    await clientStream.ReadExactlyAsync(start.AsMemory(RecordHeaderLength), relayCts.Token).ConfigureAwait(false);
                    _connections.Enqueue(new CapturedTlsConnection(remoteEndpoint, ReadServerName(start)));
                }

                await upstreamStream.WriteAsync(start, relayCts.Token).ConfigureAwait(false);
                await RelayStreamsAsync(clientStream, upstreamStream, relayCts).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException)
            {
                return;
            }
        }
    }

    private static async Task RelayStreamsAsync(Stream clientStream, Stream upstreamStream, CancellationTokenSource relayCts)
    {
        var c2u = clientStream.CopyToAsync(upstreamStream, relayCts.Token);
        var u2c = upstreamStream.CopyToAsync(clientStream, relayCts.Token);
        await Task.WhenAny(c2u, u2c).ConfigureAwait(false);
        await relayCts.CancelAsync().ConfigureAwait(false);
        await Task.WhenAll(c2u, u2c).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    private static string FormatEndPoint(EndPoint? endPoint, string fallbackHost, int fallbackPort)
    {
        if (endPoint is IPEndPoint ip)
        {
            var address = ip.Address.IsIPv4MappedToIPv6 ? ip.Address.MapToIPv4() : ip.Address;
            return string.Create(CultureInfo.InvariantCulture, $"{address}:{ip.Port}");
        }

        return endPoint?.ToString() ?? string.Create(CultureInfo.InvariantCulture, $"{fallbackHost}:{fallbackPort}");
    }

    /// <summary>Gives null only for a complete ClientHello without a name. A cut or unknown record throws, and then the connection is not in the list.</summary>
    private static string? ReadServerName(ReadOnlySpan<byte> record)
    {
        const byte clientHello = 0x01;

        if (record[RecordHeaderLength] != clientHello)
        {
            throw new InvalidDataException("The connection does not start with a TLS ClientHello.");
        }

        // Behind the type and the length: the version, 32 random bytes, the session, the cipher suites and the compression methods.
        var rest = record[(RecordHeaderLength + 4 + 2 + 32)..];
        rest = rest[(1 + rest[0])..];
        rest = rest[(2 + BinaryPrimitives.ReadUInt16BigEndian(rest))..];
        rest = rest[(1 + rest[0])..];
        var extensions = rest.Slice(2, BinaryPrimitives.ReadUInt16BigEndian(rest));
        while (!extensions.IsEmpty)
        {
            var type = BinaryPrimitives.ReadUInt16BigEndian(extensions);
            var content = extensions.Slice(4, BinaryPrimitives.ReadUInt16BigEndian(extensions[2..]));

            if (type == 0)
            {
                // The length of the list, the type of the name, and the length of the name.
                return Encoding.ASCII.GetString(content.Slice(5, BinaryPrimitives.ReadUInt16BigEndian(content[3..])));
            }

            extensions = extensions[(4 + content.Length)..];
        }

        return null;
    }
}
