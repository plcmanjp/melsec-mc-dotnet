"""Compare the two JSON CLIs and the simulator's wire trace on loopback."""
import argparse
import itertools
import json
from pathlib import Path
import subprocess


def check(ok, details):
    if not ok:
        raise RuntimeError(details)


def compare(simulator, kotlin, dotnet_cli, java="java", dotnet="dotnet"):
    clients = [(java, "-cp", str(kotlin / "lib" / "*"), "melsecmckotlin.cli.MainKt"),
               (dotnet, str(dotnet_cli))]
    results = []
    with subprocess.Popen([str(simulator), "serve", "--port", "0", "--transport", "both",
                           "--duration-ms", "180000"], stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                          text=True, encoding="utf8") as server:
        def control(op=None, **fields):
            if op:
                server.stdin.write(json.dumps(dict(op=op, **fields)) + "\n")
                server.stdin.flush()
            row = json.loads(server.stdout.readline())
            check(row["ok"], row)
            return row["result"]

        try:
            ready = control()
            check(ready["bind"] == "127.0.0.1" and not ready["writeEnabled"], ready)
            control("set", values={"D100":4660, "D101":65535, "X1F":1, "W1F":88, "ZR16":99})
            for udp, four, ascii_mode in itertools.product((False, True), repeat=3):
                flags = [f for enabled, f in [(udp,"--udp"), (four,"--4e"), (ascii_mode,"--ascii")] if enabled]
                prefix = (b"5400" if four else b"5000") if ascii_mode else (b"\x54\x00" if four else b"\x50\x00")
                for address, index, values, bit in [("D100",100,[4660,65535],False), ("X1F",31,[1],True),
                                                  ("W1F",31,[88],False), ("ZR16",16,[99],False)]:
                    for k, command in enumerate(clients):
                        device = "ZR10" if k == 0 and address == "ZR16" else address
                        radix = 10 if device in ("D100", "ZR16") else 16
                        proc = subprocess.run([*command, "read", "--device", device, "--count", str(len(values)),
                                               *(["--bit"] if bit else []), *flags, "--json",
                                               "--ip", "127.0.0.1", "--port", str(ready["port"])],
                                              capture_output=True, text=True, encoding="utf8", timeout=15)
                        check(proc.returncode == 0 and len(proc.stdout.splitlines()) == 1,
                              (k, flags, device, proc.stdout, proc.stderr))
                        reply = json.loads(proc.stdout)
                        check(reply == dict(ok=True, device=device, index=index, radix=radix,
                                            values=values, endCode="0000"), (k, flags, device, reply))
                    page = control("trace", after=len(results)*2, limit=2)
                    rows = page["entries"]
                    check(not page["lost"] and len(rows)==2 and page["last"]==len(results)*2+2, page)
                    a, b = rows
                    check(bytes.fromhex(a["request"]).startswith(prefix) and a["request"] == b["request"]
                          and a["response"] and a["response"] == b["response"]
                          and all((r["connection"] == 0) == udp for r in rows), (flags, rows))
                    results.append(dict(transport="udp" if udp else "tcp", frame="4E" if four else "3E",
                                        encoding="ascii" if ascii_mode else "binary", address=address, values=values))
            status = control("stop")
            check(not status["running"] and status["writeRequests"] == 0 and server.wait(8) == 0, status)
            return dict(ok=True, checks=len(results), reads=len(results)*2, writeRequests=0, results=results)
        finally:
            if server.poll() is None:
                server.stdin.close()
                try:
                    server.wait(5)
                except subprocess.TimeoutExpired:
                    server.kill()


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("simulator", type=Path)
    parser.add_argument("kotlin", type=Path)
    parser.add_argument("dotnet_cli", type=Path)
    parser.add_argument("--java", default="java")
    parser.add_argument("--dotnet", default="dotnet")
    print(json.dumps(compare(**vars(parser.parse_args()))))
