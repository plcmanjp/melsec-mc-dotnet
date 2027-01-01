using Melsec.Mc;

var transport = args.Contains("--udp") ? McTransport.Udp : McTransport.Tcp;
int port = args.Length > 0 && int.TryParse(args[0], out var n) ? n : 5007;
await using var client = new McClient(new() { Port = port, Transport = transport });
var signal = new McDiagnostics();
using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
try
{
    await client.ConnectAsync(stop.Token);
    do
    {
        var words = await client.ReadWordsAsync("D100", 2, stop.Token);
        bool bit = await client.ReadBitAsync("M100",stop.Token);
        signal.Sample(bit);
        Console.WriteLine($"D100={words[0]} D101={words[1]} M100={bit} rises={signal.Current.Rises} elapsed={signal.Current.Elapsed.TotalMilliseconds:F0} ms");
        if (!args.Contains("--monitor")) break;
        await Task.Delay(250, stop.Token);
    } while (!stop.IsCancellationRequested);
}
catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
catch (Exception error) when (error is IOException or System.Net.Sockets.SocketException or TimeoutException or InvalidDataException)
{
    signal.Interrupt();
    Console.Error.WriteLine(error.Message);
    return 1;
}
return 0;
