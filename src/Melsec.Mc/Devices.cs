using System.Globalization;

namespace Melsec.Mc;

public enum BitArea : byte { M = 0x90, L = 0x92, X = 0x9c, Y = 0x9d, B = 0xa0 }

public readonly record struct BitAddress(BitArea Area, ushort Number)
{
    private static bool Hex(BitArea area) => area is BitArea.X or BitArea.Y or BitArea.B;
    public override string ToString() => Area.ToString() + Number.ToString(Hex(Area) ? "X" : "D", CultureInfo.InvariantCulture);

    public static bool TryParse(string? value, out BitAddress address)
    {
        address = default;
        var text = value.AsSpan().Trim();
        if (text.Length < 2 || !char.IsAsciiLetter(text[0]) ||
            !Enum.TryParse<BitArea>(text[..1], true, out var area) || !Enum.IsDefined(area)) return false;
        var digits = text[1..];
        bool hex = Hex(area);
        if (digits.Length > (hex ? 4 : 5) ||
            (hex ? digits.ContainsAnyExcept("0123456789abcdefABCDEF") : digits.ContainsAnyExceptInRange('0', '9')) ||
            !ushort.TryParse(digits, hex ? NumberStyles.AllowHexSpecifier : NumberStyles.None,
                CultureInfo.InvariantCulture, out var index)) return false;
        address = new(area, index);
        return true;
    }
}

public enum WordArea { Relative, D, ZR, W }

public readonly record struct WordAddress(WordArea Area, long Number)
{
    // 실제 가용 범위는 CPU 파라미터가 결정한다. 산술은 마지막 워드 초과도 검출하도록 64비트로 한다.
    public WordAddress Add(int words) => new(Area, checked(Number + words));
    public override string ToString() =>
        (Area == WordArea.Relative ? "+" : Area.ToString()) + Number.ToString(Area == WordArea.W ? "X" : "D", CultureInfo.InvariantCulture);

    public static bool TryParse(string? value, out WordAddress address)
    {
        address = default;
        var text = value.AsSpan().Trim();
        var area = text.StartsWith("ZR", StringComparison.OrdinalIgnoreCase) ? WordArea.ZR :
                   text.StartsWith("D", StringComparison.OrdinalIgnoreCase) ? WordArea.D :
                   text.StartsWith("W", StringComparison.OrdinalIgnoreCase) ? WordArea.W : WordArea.Relative;
        if (area == WordArea.Relative) return false;
        var suffix = text[(area == WordArea.ZR ? 2 : 1)..];
        bool hex = area == WordArea.W;
        if (suffix.IsEmpty || (hex ? suffix.ContainsAnyExcept("0123456789ABCDEFabcdef") :
            suffix.ContainsAnyExceptInRange('0', '9')) ||
            !uint.TryParse(suffix, hex ? NumberStyles.AllowHexSpecifier : NumberStyles.None,
                CultureInfo.InvariantCulture, out var number)) return false;
        address = new(area, number);
        return true;
    }
}

public readonly record struct WordSpan(WordAddress Start, int Width)
{
    public WordAddress End => Start.Add(Width - 1);
    public bool Fits => FitsFor(PlcSeries.IQ_R);
    public bool FitsFor(PlcSeries series) => Width > 0 && Start.Number >= 0 && Start.Number <= MaxNumber(series) - Width + 1;
    public static long MaxNumber(PlcSeries series) => series switch
    {
        PlcSeries.Q => 0xFF_FFFF,
        PlcSeries.IQ_R => uint.MaxValue,
        _ => throw new ArgumentOutOfRangeException(nameof(series))
    };
    public override string ToString() => Width == 1 ? Start.ToString() : $"{Start}~{End}";
}
