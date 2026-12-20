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

                var initialBuffer = new byte[4096];
                var read = await clientStream.ReadAsync(initialBuffer, relayCts.Token).ConfigureAwait(false);
                if (read <= 0)
                {
                    return;
                }

                var sni = TryParseClientHelloSni(initialBuffer.AsSpan(0, read));
                _connections.Enqueue(new CapturedTlsConnection(remoteEndpoint, sni));

                await upstreamStream.WriteAsync(initialBuffer.AsMemory(0, read), relayCts.Token).ConfigureAwait(false);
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

    internal static string? TryParseClientHelloSni(ReadOnlySpan<byte> record)
    {
        // TLS record: type(1)=0x16 Handshake, version(2), length(2), handshake type(1)=0x01 ClientHello
        if (record.Length < 43 || record[0] != 0x16 || record[5] != 0x01)
        {
            return null;
        }

        var offset = 5 + 4 + 2 + 32;
        if (offset >= record.Length)
        {
            return null;
        }

        var sessionIdLen = record[offset];
        offset += 1 + sessionIdLen;
        if (offset + 2 > record.Length)
        {
            return null;
        }

        var cipherSuitesLen = BinaryPrimitives.ReadUInt16BigEndian(record.Slice(offset, 2));
        offset += 2 + cipherSuitesLen;
        if (offset + 1 > record.Length)
        {
            return null;
        }

        var compressionLen = record[offset];
        offset += 1 + compressionLen;
        if (offset + 2 > record.Length)
        {
            return null;
        }

        var extensionsLen = BinaryPrimitives.ReadUInt16BigEndian(record.Slice(offset, 2));
        offset += 2;
        var extensionsEnd = Math.Min(record.Length, offset + extensionsLen);

        while (offset + 4 <= extensionsEnd)
        {
            var extType = BinaryPrimitives.ReadUInt16BigEndian(record.Slice(offset, 2));
            var extLen = BinaryPrimitives.ReadUInt16BigEndian(record.Slice(offset + 2, 2));
            offset += 4;
            if (offset + extLen > extensionsEnd)
            {
                break;
            }

            if (extType == 0x0000 && extLen >= 5)
            {
                var nameType = record[offset + 2];
                var nameLen = BinaryPrimitives.ReadUInt16BigEndian(record.Slice(offset + 3, 2));
                if (nameType == 0x00 && offset + 5 + nameLen <= extensionsEnd)
                {
                    return Encoding.ASCII.GetString(record.Slice(offset + 5, nameLen));
                }
            }

            offset += extLen;
        }

        return null;
    }
}
