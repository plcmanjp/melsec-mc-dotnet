using System.Buffers.Binary;

namespace Melsec.Mc;

// 직접 연결한 CPU에 대한 MC 3E Binary 일괄 읽기만 지원한다.
internal static class Mc3E
{
    public const int MaxWords = 960;
    private static ReadOnlySpan<byte> Route => [0x00, 0xff, 0xff, 0x03, 0x00];

    public static byte[] Request(WordSpan span, PlcSeries series = PlcSeries.Q)
    {
        if (span.Width is < 1 or > MaxWords || !span.FitsFor(series))
            throw new ArgumentOutOfRangeException(nameof(span));
        byte code = span.Start.Area switch
        {
            WordArea.D => 0xa8,
            WordArea.ZR => 0xb0,
            WordArea.W => 0xb4,
            _ => throw new ArgumentException("시작 워드를 지정하세요.", nameof(span))
        };
        return Request(code, checked((uint)span.Start.Number), (ushort)span.Width, 0, series);
    }

    public static byte[] BitRequest(BitAddress address, PlcSeries series = PlcSeries.Q)
    {
        if (!Enum.IsDefined(address.Area)) throw new ArgumentOutOfRangeException(nameof(address));
        return Request((byte)address.Area, address.Number, 1, 1, series);
    }

    public static int RequestSize(PlcSeries series) => series switch
    {
        PlcSeries.Q => 21,
        PlcSeries.IQ_R => 23,
        _ => throw new ArgumentOutOfRangeException(nameof(series))
    };

    private static byte[] Request(byte code, uint number, ushort count, byte unit, PlcSeries series)
    {
        var frame = new byte[RequestSize(series)];
        frame[0] = 0x50;
        Route.CopyTo(frame.AsSpan(2));
        frame[7] = (byte)(frame.Length - 9);
        frame[9] = 0x10;
        frame[11] = 0x01;
        frame[12] = 0x04;
        bool extended = series == PlcSeries.IQ_R;
        frame[13] = (byte)(unit + (extended ? 2 : 0));
        // Q의 3바이트 번호 다음 자리는 코드다. 범위 검사 후 하위 바이트부터 기록한다.
        BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(15), number);
        frame[extended ? 19 : 18] = code;
        BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(frame.Length - 2), count);
        return frame;
    }

    private static byte CheckRequest(ReadOnlySpan<byte> frame, byte unit, PlcSeries series)
    {
        bool extended = series == PlcSeries.IQ_R;
        if (frame.Length != RequestSize(series) || frame[0] != 0x50 || frame[1] != 0 || !frame[2..7].SequenceEqual(Route) ||
            BinaryPrimitives.ReadUInt16LittleEndian(frame[7..]) != frame.Length - 9 ||
            BinaryPrimitives.ReadUInt16LittleEndian(frame[11..]) != 0x0401 ||
            BinaryPrimitives.ReadUInt16LittleEndian(frame[13..]) != unit + (extended ? 2 : 0) ||
            (extended && frame[20] != 0))
            throw new InvalidDataException("선택한 기종과 단위의 3E 읽기만 허용합니다.");
        return frame[extended ? 19 : 18];
    }

    public static BitAddress ParseBitRequest(ReadOnlySpan<byte> frame, PlcSeries series = PlcSeries.Q)
    {
        var area = (BitArea)CheckRequest(frame, 1, series);
        if (!Enum.IsDefined(area) || frame[17] != 0 || (series == PlcSeries.IQ_R && frame[18] != 0) ||
            BinaryPrimitives.ReadUInt16LittleEndian(frame[^2..]) != 1)
            throw new InvalidDataException("비트 한 점의 장치 종류와 범위를 확인하세요.");
        return new(area, BinaryPrimitives.ReadUInt16LittleEndian(frame[15..]));
    }

    public static WordSpan ParseRequest(ReadOnlySpan<byte> frame, PlcSeries series = PlcSeries.Q)
    {
        var area = CheckRequest(frame, 0, series) switch
        {
            0xa8 => WordArea.D, 0xb0 => WordArea.ZR, 0xb4 => WordArea.W,
            _ => throw new InvalidDataException("지원하지 않는 워드 종류입니다.")
        };
        var start = BinaryPrimitives.ReadUInt32LittleEndian(frame[15..]);
        if (series == PlcSeries.Q) start &= 0xFF_FFFF;
        var count = BinaryPrimitives.ReadUInt16LittleEndian(frame[^2..]);
        var span = new WordSpan(new(area, start), count);
        if (count is 0 or > MaxWords || !span.FitsFor(series))
            throw new InvalidDataException("읽기 요청의 워드 범위가 잘못됐습니다.");
        return span;
    }

    // 소켓에 쓰기 직전에도 명령, 경로, 단위와 길이를 검증한다.
    public static void ValidateRead(ReadOnlySpan<byte> frame, PlcSeries series)
    {
        if (frame.Length > 13 && (frame[13] & 1) == 1) ParseBitRequest(frame, series);
        else ParseRequest(frame, series);
    }

    public static int ResponseSize(ReadOnlySpan<byte> header)
    {
        if (header.Length < 9 || header[0] != 0xd0 || header[1] != 0 || !header[2..7].SequenceEqual(Route))
            throw new InvalidDataException("MC 응답 헤더 또는 경로가 다릅니다.");
        int length = BinaryPrimitives.ReadUInt16LittleEndian(header[7..]);
        if (length is < 2 or > 2 + 2 * MaxWords) throw new InvalidDataException("MC 응답 길이가 범위를 벗어났습니다.");
        return 9 + length;
    }

    internal static ushort EndCode(ReadOnlySpan<byte> bytes)
    {
        if (ResponseSize(bytes) != bytes.Length)
            throw new InvalidDataException("MC 응답 길이가 일치하지 않습니다.");
        return BinaryPrimitives.ReadUInt16LittleEndian(bytes[9..]);
    }

    private static void CheckResponse(ReadOnlySpan<byte> bytes)
    {
        var end = EndCode(bytes);
        if (end != 0) throw new InvalidDataException($"MC 응답 오류 코드 {end:X4}.") { Data = { ["McEndCode"] = end } };
    }

    public static bool ParseBitReply(ReadOnlySpan<byte> bytes)
    {
        CheckResponse(bytes);
        if (bytes.Length != 12 || bytes[11] is not (0 or 0x10))
            throw new InvalidDataException("비트의 응답이 잘못됐습니다.");
        return bytes[11] == 0x10;
    }

    public static ushort[] ParseReply(ReadOnlySpan<byte> bytes, int count)
    {
        if (count is < 1 or > MaxWords) throw new ArgumentOutOfRangeException(nameof(count));
        CheckResponse(bytes);
        if (bytes.Length != 11 + count * 2)
            throw new InvalidDataException("MC 응답의 워드 수가 다릅니다.");
        var words = new ushort[count];
        for (int i = 0; i < count; i++)
            words[i] = BinaryPrimitives.ReadUInt16LittleEndian(bytes[(11 + 2 * i)..]);
        return words;
    }
}
