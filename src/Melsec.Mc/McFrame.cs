using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace Melsec.Mc;

public enum McFrameType { ThreeE, FourE }
public enum McDataMode { Binary, Ascii }

// Mc3E remains the single command and device allowlist. Only the envelope and
// wire representation change here. A request owns its expected serial and route.
internal sealed class McFrame
{
    private readonly bool ascii;
    private readonly bool four;
    private readonly bool bit;
    private readonly int count;
    internal byte[] Request { get; }
    internal int HeaderSize => (four ? 13 : 9) * (ascii ? 2 : 1);

    internal McFrame(byte[] canonical, McClientOptions options, ushort serial)
    {
        Mc3E.ValidateRead(canonical, options.Series);
        four = options.FrameType == McFrameType.FourE;
        ascii = options.DataMode == McDataMode.Ascii;
        bit = (canonical[13] & 1) != 0;
        count = BinaryPrimitives.ReadUInt16LittleEndian(canonical.AsSpan(^2));
        if (count > options.WordLimit) throw new ArgumentOutOfRangeException(nameof(canonical));
        if (ascii)
        {
            if (options.Series != PlcSeries.Q) throw new ArgumentException("ASCII requires Q-compatible device fields.");
            string device;
            if (bit)
            {
                var address = Mc3E.ParseBitRequest(canonical);
                bool hex = address.Area is BitArea.X or BitArea.Y or BitArea.B;
                device = address.Area + " " + address.Number.ToString(hex ? "X6" : "D6", CultureInfo.InvariantCulture);
            }
            else
            {
                var span = Mc3E.ParseRequest(canonical);
                if (span.Start.Area == WordArea.D && span.End.Number > 999999)
                    throw new ArgumentOutOfRangeException(nameof(canonical));
                string code = span.Start.Area.ToString().PadRight(2);
                device = code + span.Start.Number.ToString(span.Start.Area == WordArea.D ? "D6" : "X6", CultureInfo.InvariantCulture);
            }
            string prefix = four ? $"5400{serial:X4}0000" : "5000";
            int sub = bit ? 1 : 0;
            Request = Encoding.ASCII.GetBytes($"{prefix}00FF03FF00001800100401{sub:X4}{device}{count:X4}");
        }
        else if (four)
        {
            Request = new byte[canonical.Length + 4];
            Request[0] = 0x54;
            BinaryPrimitives.WriteUInt16LittleEndian(Request.AsSpan(2), serial);
            canonical.AsSpan(2).CopyTo(Request.AsSpan(6));
        }
        else Request = canonical;
    }

    private static ushort Hex(ReadOnlySpan<byte> field)
    {
        int value = 0;
        foreach (var c in field)
            value = value * 16 + (c switch
            {
                >= 48 and <= 57 => c - 48, >= 65 and <= 70 => c - 55, >= 97 and <= 102 => c - 87,
                _ => throw new InvalidDataException("Invalid MC hex field.")
            });
        return checked((ushort)value);
    }

    internal int ResponseSize(ReadOnlySpan<byte> data)
    {
        int h = HeaderSize;
        if (data.Length < h) throw new InvalidDataException("Short MC header.");
        if (!ascii && !four) return Mc3E.ResponseSize(data);
        if (ascii)
        {
            if (!data.StartsWith(four ? "D400"u8 : "D000"u8) ||
                !data[4..(h-4)].SequenceEqual(Request.AsSpan(4, h-8)))
                throw new InvalidDataException("Unexpected MC route or serial.");
            int n = Hex(data[(h-4)..h]);
            if (n is < 4 or > 4 + 4 * Mc3E.MaxWords) throw new InvalidDataException("Invalid MC length.");
            return h + n;
        }
        if (data[0] != 0xd4 || !data[1..11].SequenceEqual(Request.AsSpan(1,10)))
            throw new InvalidDataException("Unexpected MC route or serial.");
        int length = BinaryPrimitives.ReadUInt16LittleEndian(data[11..]);
        if (length is < 2 or > 2 + 2 * Mc3E.MaxWords) throw new InvalidDataException("Invalid MC length.");
        return h + length;
    }

    internal byte[] Decode(ReadOnlySpan<byte> response)
    {
        if (ResponseSize(response) != response.Length) throw new InvalidDataException("Invalid MC response length.");
        if (!ascii)
        {
            var result = response[(four ? 4 : 0)..].ToArray();
            result[0] = 0xd0;
            return result;
        }
        var body = response[HeaderSize..];
        var end = Hex(body[..4]);
        if (end != 0) throw new InvalidDataException($"MC 응답 오류 코드 {end:X4}.") { Data = { ["McEndCode"] = end } };
        if (body.Length != 4 + (bit ? 1 : count * 4)) throw new InvalidDataException("Unexpected MC data size.");
        var reply = new byte[11 + (bit ? 1 : count * 2)];
        ReadOnlySpan<byte> route = [0xd0,0,0,0xff,0xff,3,0];
        route.CopyTo(reply);
        BinaryPrimitives.WriteUInt16LittleEndian(reply.AsSpan(7), (ushort)(reply.Length - 9));
        if (bit)
            reply[11] = body[4] switch { 48 => 0, 49 => 0x10, _ => throw new InvalidDataException("Invalid MC bit.") };
        else
            for (int i = 0; i < count; i++)
                BinaryPrimitives.WriteUInt16LittleEndian(reply.AsSpan(11 + 2*i), Hex(body.Slice(4 + 4*i,4)));
        return reply;
    }
}
