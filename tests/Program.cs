using Melsec.Mc;
using System.Text;
using System.Net.Sockets;

static void Check(bool ok, string name)
{
    if (!ok) throw new Exception(name);
    Console.WriteLine($"PASS {name}");
}

if (args is [var port, var targetSeries, var transport, var scenario])
{
    var options = new McClientOptions { Port = int.Parse(port), Series = targetSeries == "Q" ? PlcSeries.Q : PlcSeries.IQ_R,
        Transport = Enum.Parse<McTransport>(transport), TimeoutMs = scenario == "Delay" || scenario == "Drop" ? 200 : 2000 };
    await using var live = new McClient(options);
    await live.ConnectAsync();
    if (scenario is "None" or "Split" or "Python")
    {
        var words = await live.ReadWordsAsync("D0",6);
        Check(Encoding.ASCII.GetString(words.SelectMany(BitConverter.GetBytes).ToArray())=="HELLO WORLD\0","text");
        var reads = await Task.WhenAll(Enumerable.Range(0,5).Select(_=>live.ReadWordsAsync("D100",1)));
        Check(reads.All(a=>scenario=="Python" ? a[0]>=100 : a[0]==4321),"serialized reads");
        bool bit = await live.ReadBitAsync("M100");
        Check(scenario=="Python" || bit,"bit");
    }
    else
    {
        using var stop = new CancellationTokenSource();
        if (scenario=="Cancel") stop.CancelAfter(100);
        try { await live.ReadWordsAsync("D100",1,stop.Token); throw new Exception("expected failure"); }
        catch (Exception e) when (scenario switch
        {
            "Cancel" => e is OperationCanceledException,
            "Delay" or "Drop" => e is TimeoutException,
            "BadLength" or "EndCode" => e is InvalidDataException or EndOfStreamException,
            "Disconnect" => e is IOException or SocketException,
            _ => false
        }) { Check(true,scenario); }
    }
    return;
}

foreach (var (series, hex) in new[] {
    (PlcSeries.Q, "500000FFFF03000C00100001040000640000A80500"),
    (PlcSeries.IQ_R, "500000FFFF03000E0010000104020064000000A8000500") })
{
    byte[] vector = Convert.FromHexString(hex);
    Check(Mc3E.Request(new(new(WordArea.D,100),5),series).SequenceEqual(vector),series.ToString());
    Mc3E.ValidateRead(vector,series);
    vector[12]=0x14;
    try { Mc3E.ValidateRead(vector,series); throw new Exception("unexpected write"); }
    catch (InvalidDataException) { Check(true,"write rejected before send"); }
}
Check(WordAddress.TryParse("wFF",out var w) && w.Number==255,"hex");
Check(!BitAddress.TryParse("M12A",out _) && BitAddress.TryParse("X1A",out var x) && x.Number==26,"bit syntax");
Check(!new WordSpan(new(WordArea.ZR,0xFFFFFF),2).FitsFor(PlcSeries.Q),"Q boundary");
Check(McValue.Decode([65535],McType.Int16)==-1 && McValue.Decode([65535,65535],McType.UInt32)==uint.MaxValue,"signed");
Check(McValue.Decode([0x3f80,0],McType.Float32,true)==1 && McValue.Decode([125],McType.UInt16,false,10)==12.5,"scale and order");
var d = new McDiagnostics();
d.Sample(false); d.Sample(true); d.Interrupt(); d.Sample(true);
Check(d.Current.Gaps==1 && d.Current.Rises==1 && d.Current.Partial,"gap");
for (int i=0; i<200; i++)
{
    d.Sample(false);
    Parallel.Invoke(()=> d.Sample(true), d.Interrupt);
}
Check(d.Current.Gaps==201,"concurrent gaps");
await using var test = new McClient(new());
try { await test.ReadWordsAsync("D0",961); throw new Exception("too wide"); }
catch (ArgumentOutOfRangeException) { Check(true,"size"); }
