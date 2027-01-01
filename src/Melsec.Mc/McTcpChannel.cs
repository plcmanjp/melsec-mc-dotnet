using System.Net.Sockets;

namespace Melsec.Mc;

// MC 3E에는 요청 일련번호가 없다. 한 연결에서 한 번에 한 요청만 처리하며 오류 후에는 재사용하지 않는다.
internal sealed class McTcpChannel : IMcConnection
{
    private readonly TcpClient client;
    private readonly McClientOptions connection;
    private ushort serial;

    private McTcpChannel(TcpClient client, McClientOptions connection) =>
        (this.client, this.connection) = (client, connection);

    // Windows에서 네트워크 I/O 취소는 소켓 예외 또는 이를 감싼 IOException으로도 도착한다.
    // 직접 중지하거나 제한 시간이 지난 경우에만 취소로 분류한다. 장치 측 연결 해제는 그대로 보고한다.
    internal static bool IsCancelledIo(Exception error, CancellationToken deadline) =>
        deadline.IsCancellationRequested && error is OperationCanceledException
            or SocketException { SocketErrorCode: SocketError.OperationAborted }
            or IOException { InnerException: SocketException { SocketErrorCode: SocketError.OperationAborted } };

    public static async Task<McTcpChannel> ConnectAsync(McClientOptions connection, CancellationToken lifetime)
    {
        if (connection.Transport != McTransport.Tcp) throw new InvalidDataException("TCP 설정을 확인하세요.");
        var endpoint = connection.Endpoint();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        deadline.CancelAfter(connection.TimeoutMs);
        var socket = new TcpClient(AddressFamily.InterNetwork) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(endpoint, deadline.Token).ConfigureAwait(false);
            return new McTcpChannel(socket, connection);
        }
        catch (Exception e) when (IsCancelledIo(e, deadline.Token))
        {
            socket.Dispose();
            lifetime.ThrowIfCancellationRequested();
            throw new TimeoutException("PLC 연결 제한 시간이 지났습니다.", e);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    public async Task<byte[]> ExchangeAsync(byte[] request, CancellationToken stop)
    {
        var frame = new McFrame(request, connection, serial++);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop);
        deadline.CancelAfter(connection.TimeoutMs);
        var token = deadline.Token;
        try
        {
            token.ThrowIfCancellationRequested();
            var stream = client.GetStream();
            await stream.WriteAsync(frame.Request, token).ConfigureAwait(false);
            var header = new byte[frame.HeaderSize];
            await stream.ReadExactlyAsync(header, token).ConfigureAwait(false);
            var response = new byte[frame.ResponseSize(header)];
            header.CopyTo(response, 0);
            await stream.ReadExactlyAsync(response.AsMemory(header.Length), token).ConfigureAwait(false);
            return frame.Decode(response);
        }
        catch (Exception e) when (IsCancelledIo(e, token))
        {
            stop.ThrowIfCancellationRequested();
            throw new TimeoutException("MC 응답 제한 시간이 지났습니다.", e);
        }
    }

    public void Dispose() => client.Dispose();
}
