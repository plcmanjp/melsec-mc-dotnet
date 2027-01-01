using System.Net;
using System.Net.Sockets;

namespace Melsec.Mc;

public enum PlcSeries { Q, IQ_R }
public enum McTransport { Tcp, Udp }

public sealed record McClientOptions
{
    public string Host { get; init; } = "127.0.0.1";
    public int Port { get; init; } = 5007;
    public PlcSeries Series { get; init; }
    public McTransport Transport { get; init; }
    public McFrameType FrameType { get; init; }
    public McDataMode DataMode { get; init; }
    internal int WordLimit => Transport == McTransport.Tcp ? Mc3E.MaxWords : DataMode == McDataMode.Ascii ? 360 : 720;
    public int TimeoutMs { get; init; } = 3000;

    internal IPEndPoint Endpoint()
    {
        if (!Enum.IsDefined(Series) || !Enum.IsDefined(Transport) ||
            !Enum.IsDefined(FrameType) || !Enum.IsDefined(DataMode))
            throw new ArgumentException("기종과 전송 방식을 확인하세요.");
        if (Series == PlcSeries.IQ_R && DataMode == McDataMode.Ascii)
            throw new ArgumentException("iQ-R 확장 형식은 Binary만 지원합니다.");
        if (!IPAddress.TryParse(Host, out var ip) || ip.AddressFamily != AddressFamily.InterNetwork
            || ip.ToString() != Host || ip.GetAddressBytes()[0] is 0 or >= 224)
            throw new ArgumentException("IPv4 주소를 확인하세요.", nameof(Host));
        if (Port is < 1 or > 65535) throw new ArgumentOutOfRangeException(nameof(Port));
        if (TimeoutMs is < 100 or > 60000) throw new ArgumentOutOfRangeException(nameof(TimeoutMs));
        return new(ip, Port);
    }
}

public sealed class McClient : IAsyncDisposable
{
    private readonly McClientOptions options;
    private readonly SemaphoreSlim gate = new(1);
    private readonly CancellationTokenSource shutdown = new();
    private IMcConnection? channel;
    private int disposed;

    public McClient(McClientOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Endpoint();
        this.options = options;
    }

    public int MaxReadWords => options.WordLimit;

    public Task ConnectAsync(CancellationToken token = default) => Serial(async ct =>
    {
        channel?.Dispose();
        channel = null;
        channel = await McChannel.OpenAsync(options, ct).ConfigureAwait(false);
        return true;
    }, token);

    private async Task<T> Serial<T>(Func<CancellationToken, Task<T>> action, CancellationToken token)
    {
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, shutdown.Token);
            return await action(linked.Token).ConfigureAwait(false);
        }
        catch
        {
            channel?.Dispose();
            channel = null;
            throw;
        }
        finally { gate.Release(); }
    }

    private Task<T> Read<T>(byte[] request, Func<byte[],T> parse, CancellationToken token)
        => Serial(async ct =>
        {
            var connection = channel ?? throw new InvalidOperationException("ConnectAsync를 먼저 호출하세요.");
            return parse(await connection.ExchangeAsync(request, ct).ConfigureAwait(false));
        }, token);

    public Task<ushort[]> ReadWordsAsync(string address, int count, CancellationToken token = default)
    {
        if (!WordAddress.TryParse(address, out var start)) throw new FormatException("워드 주소를 확인하세요.");
        if (count < 1 || count > MaxReadWords) throw new ArgumentOutOfRangeException(nameof(count));
        if (options.DataMode == McDataMode.Ascii && start.Area == WordArea.D && start.Number + count > 1_000_000)
            throw new ArgumentOutOfRangeException(nameof(address));
        return Read(Mc3E.Request(new(start, count), options.Series), data => Mc3E.ParseReply(data, count), token);
    }

    public Task<bool> ReadBitAsync(string address, CancellationToken token = default)
    {
        if (!BitAddress.TryParse(address, out var bit)) throw new FormatException("비트 주소를 확인하세요.");
        return Read(Mc3E.BitRequest(bit, options.Series), data => Mc3E.ParseBitReply(data), token);
    }

    public async Task<int> ReadInt32Async(string address, bool highFirst = false, CancellationToken token = default)
        => unchecked((int)McValue.UInt32(await ReadWordsAsync(address, 2, token).ConfigureAwait(false), highFirst));

    public async Task<float> ReadFloatAsync(string address, bool highFirst = false, CancellationToken token = default)
        => BitConverter.Int32BitsToSingle(await ReadInt32Async(address, highFirst, token).ConfigureAwait(false));

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) == 0) shutdown.Cancel();
        await gate.WaitAsync().ConfigureAwait(false);
        try { channel?.Dispose(); channel = null; }
        finally { gate.Release(); }
    }
}

public enum McType { Int16, UInt16, Int32, UInt32, Float32 }

public static class McValue
{
    public static uint UInt32(ReadOnlySpan<ushort> words, bool highFirst = false)
    {
        if (words.Length != 2) throw new ArgumentException("두 워드가 필요합니다.");
        return highFirst ? ((uint)words[0] << 16) | words[1] : ((uint)words[1] << 16) | words[0];
    }

    public static double Decode(ReadOnlySpan<ushort> words, McType type, bool highFirst = false, double divisor = 1)
    {
        if (!double.IsFinite(divisor) || divisor <= 0) throw new ArgumentOutOfRangeException(nameof(divisor));
        bool narrow = type is McType.Int16 or McType.UInt16;
        if (words.Length != (narrow ? 1 : 2) || (narrow && highFirst))
            throw new ArgumentException("형식과 워드 수 또는 순서를 확인하세요.");
        double raw = type switch
        {
            McType.Int16 => unchecked((short)words[0]),
            McType.UInt16 => words[0],
            McType.Int32 => unchecked((int)UInt32(words, highFirst)),
            McType.UInt32 => UInt32(words, highFirst),
            McType.Float32 => (double)BitConverter.UInt32BitsToSingle(UInt32(words, highFirst)),
            _ => throw new ArgumentOutOfRangeException(nameof(type))
        };
        double result = raw / divisor;
        return double.IsFinite(result) ? result : throw new ArithmeticException("유한한 값이 필요합니다.");
    }
}
