using System.Globalization;
using System.Net.Sockets;
using System.Text.Json;
using Melsec.Mc;

bool json = args.Contains("--json");
int Fail(string error, string? endCode = null, int exit = 1)
{
    if (json) Console.WriteLine(JsonSerializer.Serialize(new { ok=false, error, endCode }));
    else Console.Error.WriteLine($"ERROR {error} {endCode}");
    return exit;
}
if (args is ["--help"] or ["-h"] or [])
{
    Console.WriteLine("melsec-cli read --device D100 [--count 1] [--bit] [--ip 127.0.0.1] [--port 5007] [--udp] [--iqr] [--json]");
    Console.WriteLine("Read-only MC. Add --4e or --ascii or both. Default 3E Binary. --iqr requires Binary.");
    Console.WriteLine("Bits require --bit and count 1. ZR decimal, W/X/Y/B hexadecimal.");
    return 0;
}
try
{
    var options = new Dictionary<string,string>();
    bool read = false;
    for (int i=0; i<args.Length; i++)
    {
        string key=args[i];
        if (key=="read" && !read) { read=true; continue; }
        if (key is "--bit" or "--json" or "--udp" or "--iqr" or "--4e" or "--ascii") options.Add(key,"true");
        else if (key is "--device" or "--count" or "--ip" or "--port" &&
            ++i<args.Length && !args[i].StartsWith("--")) options.Add(key,args[i]);
        else return Fail("arguments",exit:2);
    }
    if (!read || !options.TryGetValue("--device",out var device)) return Fail("arguments",exit:2);
    int Number(string key, int fallback) => options.TryGetValue(key,out var s)
        ? int.Parse(s,NumberStyles.None,CultureInfo.InvariantCulture) : fallback;
    var settings = new McClientOptions {
        Host=options.GetValueOrDefault("--ip","127.0.0.1"), Port=Number("--port",5007),
        Transport=options.ContainsKey("--udp") ? McTransport.Udp : McTransport.Tcp,
        Series=options.ContainsKey("--iqr") ? PlcSeries.IQ_R : PlcSeries.Q,
        FrameType=options.ContainsKey("--4e") ? McFrameType.FourE : McFrameType.ThreeE,
        DataMode=options.ContainsKey("--ascii") ? McDataMode.Ascii : McDataMode.Binary,
        TimeoutMs=4000
    };
    await using var client=new McClient(settings);
    int count=Number("--count",1);
    long index;
    int radix;
    bool bit=options.ContainsKey("--bit");
    if (bit)
    {
        if (count!=1 || !BitAddress.TryParse(device,out var b)) return Fail("arguments",exit:2);
        (device,index,radix)=(b.ToString(),b.Number,b.Area is BitArea.B or BitArea.X or BitArea.Y ? 16 : 10);
    }
    else
    {
        if (!WordAddress.TryParse(device,out var w) || count<1 || count>client.MaxReadWords ||
            !new WordSpan(w,count).FitsFor(settings.Series) ||
            settings.DataMode==McDataMode.Ascii && w.Area==WordArea.D && w.Number+count>1_000_000)
            return Fail("arguments",exit:2);
        (device,index,radix)=(w.ToString(),w.Number,w.Area==WordArea.W ? 16 : 10);
    }
    await client.ConnectAsync();
    ushort[] values=bit ? [await client.ReadBitAsync(device) ? (ushort)1 : (ushort)0]
        : await client.ReadWordsAsync(device,count);
    Console.WriteLine(json ? JsonSerializer.Serialize(new {ok=true,device,index,radix,values,endCode="0000"})
        : $"{device} = {string.Join(", ",values)}");
    return 0;
}
catch (Exception e) when (e is ArgumentException or FormatException or OverflowException) { return Fail("arguments",exit:2); }
catch (TimeoutException) { return Fail("timeout"); }
catch (InvalidDataException e)
{
    return e.Data["McEndCode"] is ushort end ? Fail("end_code",end.ToString("X4")) : Fail("protocol");
}
catch (Exception e) when (e is SocketException or IOException or OperationCanceledException) { return Fail("connection"); }
