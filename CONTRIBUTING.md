# Development

Use .NET 10. Run `dotnet run --project tests` and build `samples/Reader`. Use synthetic data and loopback fixtures. Include request and reply vectors for protocol changes. Maintain the read-only transport contract. Avoid private projects, addresses, credentials and captures in reports.

## Cross-client checks

Pull requests, main pushes and release tags run the comparison on Windows before artifact upload. The .NET workflow extracts its candidate ZIP and builds the pinned Kotlin peer. Kotlin uses the same `tests/verify_clients.ps1` and `tests/compare_clients.py` from a pinned .NET checkout. Update the peer commit and ZIP name together. When changing the simulator baseline, review its release URL and SHA-256 together. A failed comparison blocks publication.

Use Simulator 1.1.0, Kotlin CLI 0.4.0 and .NET CLI 0.3.0 or compatible builds. Run the [comparison](tests/compare_clients.py) with extracted paths, Python 3.10+, Java 17+ and .NET 10. The script uses the standard library to launch the real clients.

```sh
python -B tests/compare_clients.py path/to/vplc.exe path/to/melsec-cli-0.4.0 path/to/melsec-cli.dll
```

Both CLIs accept `read --device D100 --count 2 --json`. Combine `--udp`, `--4e` and `--ascii` independently. Use `--bit` for a single bit. The shared profile uses Q-compatible direct addressing. Compare integer indices, values and end codes. Kotlin ZR10 and .NET ZR16 refer to index 16. Each CLI starts a fresh session and uses serial 0 for its first 4E read. The test requires matching request and reply bytes for D100, X1F, W1F and ZR over eight combinations, 32 pairs and zero wire writes. The simulator binds only to loopback on an ephemeral port.
