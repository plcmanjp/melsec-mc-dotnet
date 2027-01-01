using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace Melsec.Mc;

internal interface IMcConnection : IDisposable { Task<byte[]> ExchangeAsync(byte[] request, CancellationToken token); }

internal static class McChannel
{
    // 이전 프로세스가 남긴 응답이 빠져나가도록 외부 UDP의 첫 요청 전에 한 번만 기다린다.
    // PLC 감시 타이머 4초와 여유 1초. 통신 시험에서 일반 감시로 전환할 때도 같은 대기를 공유한다.
    private static readonly Lazy<Task> UdpStartup = new(() => Task.Delay(TimeSpan.FromSeconds(5)));

    internal static Task WaitForFirstUdpRequestAsync(IPAddress address, CancellationToken stop) =>
        IPAddress.IsLoopback(address) ? Task.CompletedTask : UdpStartup.Value.WaitAsync(stop);

    internal static async Task<IMcConnection> OpenAsync(McClientOptions settings, CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        if (settings.Transport == McTransport.Udp)
            await WaitForFirstUdpRequestAsync(settings.Endpoint().Address, stop).ConfigureAwait(false);
        return settings.Transport switch
        {
            McTransport.Tcp => await McTcpChannel.ConnectAsync(settings, stop).ConfigureAwait(false),
            McTransport.Udp => new McUdpChannel(settings),
            _ => throw new InvalidDataException("지원하지 않는 PLC 통신 방식입니다.")
        };
    }
}

// 3E 응답에는 요청 일련번호와 디바이스 주소가 없다. 한 요청에만 쓰는 로컬 포트로 늦은 응답을 격리한다.
internal sealed class McUdpChannel : IMcConnection
{
    // 최대 응답 1,451바이트를 일반적인 Ethernet MTU 1,500 안에 둔다.
    public int MaxReadWords => 720;
    private static readonly long[] ReuseAfter = new long[ushort.MaxValue + 1];
    private readonly McClientOptions connection;
    private readonly IPEndPoint target;

    internal McUdpChannel(McClientOptions settings)
    {
        if (settings.Transport != McTransport.Udp) throw new InvalidDataException("UDP 설정을 확인하세요.");
        connection = settings;
        target = settings.Endpoint();

    }

    internal Socket Bind(int localPort)
    {
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        try
        {
            socket.ExclusiveAddressUse = true;
            // 로컬 시험은 응답을 받는 포트도 이 PC의 루프백 인터페이스에만 연다.
            var localAddress = IPAddress.IsLoopback(target.Address) ? IPAddress.Loopback : IPAddress.Any;
            socket.Bind(new IPEndPoint(localAddress, localPort));
            return socket;
        }
        catch { socket.Dispose(); throw; }
    }

    private static bool Available(int port) => Environment.TickCount64 >= Volatile.Read(ref ReuseAfter[port]);

    internal static Socket OpenPort(Func<int, Socket> bind, CancellationToken stop)
    {
        // Windows가 직전에 쓴 포트를 연속해서 다시 배정할 수 있다. 첫 충돌 이후에는
        // 동적 포트 범위에서 재사용 제한이 끝난 후보만 골라 같은 배타적 바인딩을 시도한다.
        const int first = 49152, end = 65536;
        int candidate = 0;
        for (int attempts = 0; attempts < 64; attempts++)
        {
            stop.ThrowIfCancellationRequested();
            if (attempts > 0)
            {
                candidate = RandomNumberGenerator.GetInt32(first, end);
                int start = candidate;
                while (!Available(candidate))
                {
                    stop.ThrowIfCancellationRequested();
                    if (++candidate == end) candidate = first;
                    if (candidate == start) throw new IOException("UDP 로컬 포트 재사용 제한 시간이 지나지 않았습니다.");
                }
            }
            Socket socket;
            try { socket = bind(candidate); }
            catch (SocketException ex) when (candidate != 0 &&
                ex.SocketErrorCode is SocketError.AddressAlreadyInUse or SocketError.AccessDenied)
            {
                continue;
            }
            try
            {
                stop.ThrowIfCancellationRequested();
                int port = ((IPEndPoint)socket.LocalEndPoint!).Port;
                if (Available(port)) return socket;
            }
            catch { socket.Dispose(); throw; }
            socket.Dispose();
        }
        throw new IOException("UDP 응답을 받을 새 로컬 포트를 확보하지 못했습니다.");
    }

    public async Task<byte[]> ExchangeAsync(byte[] request, CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        Mc3E.ValidateRead(request, connection.Series);
        if (BinaryPrimitives.ReadUInt16LittleEndian(request[^2..]) > MaxReadWords) throw new ArgumentOutOfRangeException(nameof(request));
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop);
        deadline.CancelAfter(connection.TimeoutMs);
        var token = deadline.Token;
        Socket? socket = null;
        int port = 0;
        try
        {
            socket = OpenPort(Bind, token);
            port = ((IPEndPoint)socket.LocalEndPoint!).Port;
            token.ThrowIfCancellationRequested();
            // 연결된 UDP 소켓은 지정한 PLC IP와 포트에서 보낸 응답만 받는다.
            await socket.ConnectAsync(target, token).ConfigureAwait(false);
            if (await socket.SendAsync(request, SocketFlags.None, token).ConfigureAwait(false) != request.Length)
                throw new IOException("UDP 읽기 요청을 모두 보내지 못했습니다.");
            // 한 데이터그램만 받는다. 잘린 응답을 다음 응답과 합치거나 뒤쪽 데이터를 버리지 않는다.
            var bytes = new byte[11 + MaxReadWords * 2 + 1];
            int size = await socket.ReceiveAsync(bytes, SocketFlags.None, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (size == bytes.Length || Mc3E.ResponseSize(bytes.AsSpan(0, size)) != size)
                throw new InvalidDataException("MC UDP 응답 길이가 일치하지 않습니다.");
            return bytes[..size];
        }
        catch (Exception error) when (McTcpChannel.IsCancelledIo(error, token))
        {
            stop.ThrowIfCancellationRequested();
            throw new TimeoutException("PLC의 UDP 응답 제한 시간이 지났습니다.", error);
        }
        catch (SocketException error) when (error.SocketErrorCode == SocketError.MessageSize)
        {
            throw new InvalidDataException("MC UDP 응답이 최대 길이를 넘었습니다.", error);
        }
        finally
        {
            // 설정 가능한 최대 응답 제한(60초) 동안은 다른 감시, 재접속과 통신 시험에서도 재사용하지 않는다.
            if (port != 0) Volatile.Write(ref ReuseAfter[port], Environment.TickCount64 + 60_000);
            socket?.Dispose();
        }
    }

    public void Dispose() { }
}
