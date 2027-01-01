# Melsec.Mc

[한국어 사용 안내](README.ko.md)

Read-only .NET 10 client for direct MC 3E and 4E connections over IPv4 TCP or UDP. Q-compatible device fields support Binary and ASCII. Extended iQ-R fields support Binary. Independent software, built for offline development with a local simulator.

Download the `.nupkg` and SHA-256 file from [GitHub Releases](https://github.com/plcmanjp/melsec-mc-dotnet/releases/latest). Place the package in `packages` and run this in a .NET 10 project.

```sh
dotnet add package Melsec.Mc --source ./packages
```

## Read as JSON

Extract the CLI ZIP from the latest Release and run it with the .NET 10 runtime.

```powershell
dotnet melsec-cli.dll read --device D100 --count 1 --json
dotnet melsec-cli.dll read --device D100 --count 1 --json --4e --ascii
```

```json
{"ok":true,"device":"D100","index":100,"radix":10,"values":[1234],"endCode":"0000"}
```

The example assumes D100 is 1234. JSON reads default to 127.0.0.1 TCP 5007. Override via `--ip`, `--port` or `--udp`. Use `--device M100 --bit` for one bit. ZR input is decimal. The index field is the numeric device offset. JSON mode rejects writes. Exit codes are 0 for success, 1 for exchange failure and 2 for invalid arguments.

```json
{"ok":false,"error":"end_code","endCode":"0051"}
```

Error categories are `arguments`, `connection`, `timeout`, `protocol`, `end_code`. Without a PLC end code, endCode is null.

## Start with a simulator

The [simulator](https://github.com/plcmanjp/melsec-mc-simulator/releases/latest) records two reads from the sample below, `READ D100 x2` and `READ M100 x1`.

![Reader sample requests in the simulator](https://raw.githubusercontent.com/plcmanjp/melsec-mc-dotnet/main/docs/client.png)



Start a Q-format 3E Binary TCP simulator on 127.0.0.1 port 5007. Enable its demo values or edit D100 and M100. From this checkout run:

```sh
dotnet run --project tests
dotnet run --project samples/Reader -- 5007 --monitor
```

Press Ctrl+C to stop monitoring. Use `--udp` with a local UDP listener. To build a local NuGet package use `dotnet pack src/Melsec.Mc -c Release -o dist`. The package ID is `Melsec.Mc`.

```csharp
using Melsec.Mc;

await using var plc = new McClient(new() { Host = "127.0.0.1", Port = 5007 });
await plc.ConnectAsync();
ushort[] words = await plc.ReadWordsAsync("D100", 2);
bool on = await plc.ReadBitAsync("M100");
int position = await plc.ReadInt32Async("D102");
float value = await plc.ReadFloatAsync("D104", highFirst: true);
double scaled = McValue.Decode(words, McType.Int32, divisor: 1000);
```

## Contract

- D and ZR use decimal indices. W uses hexadecimal. Read one bit at a time from M or L (decimal) and X, Y or B (hex). Bit indices are limited to 16 bits. Actual address availability depends on the device.
- The client caps a single request at 960 words for TCP, 720 for UDP Binary and 360 for UDP ASCII. ASCII D addresses end at 999999. Split larger ranges yourself. Multiple requests do not provide an atomic snapshot.
- Default settings are 3E Binary. Select `FrameType = McFrameType.FourE` and/or `DataMode = McDataMode.Ascii` in McClientOptions. The CLI equivalents are `--4e` and `--ascii`. Extended `--iqr` cannot be combined with ASCII. Use Q-compatible settings only with a compatible peer.
- Set `Series = PlcSeries.IQ_R` only for extended-format devices. Set `Transport = McTransport.Udp` for datagrams. On non-loopback UDP the first open waits five seconds. Each request uses a separate local port with a 60-second reuse guard. UDP open cannot establish peer availability.
- Calls on one client are serialized. A failed exchange invalidates the channel. Call `ConnectAsync` again before continuing. Pass a cancellation token to stop pending work. No automatic retries or writes.
- `McDiagnostics` tracks host observations. Call `Interrupt()` after a gap. Polling can miss transitions.
- Fixed direct route only. No remote controls or module buffers. Validation uses synthetic fixtures and loopback servers. No hardware certification.

See the [shared JSON read checks](CONTRIBUTING.md#cross-client-checks) for Kotlin interoperability.

[Development](CONTRIBUTING.md) | [Apache-2.0](LICENSE)
