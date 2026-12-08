from datetime import datetime
from hashlib import sha256
from pathlib import Path
import json
import re
import statistics
import subprocess
import time

here = Path(__file__).resolve().parent
binary = here.parent / "portable" / "CDriveManager.exe"
report = {"started": datetime.now().astimezone().isoformat(),
          "exe_sha256": sha256(binary.read_bytes()).hexdigest(), "directory": "C:\\Users", "runs": []}
start = time.monotonic()
for number in range(1, 11):
    run = subprocess.run([str(binary), "--measure", "--bench-hidden"], capture_output=True, timeout=30)
    line = run.stdout.decode("ascii", errors="replace").strip()
    match = re.fullmatch(r"MEASURE (\d+[.,]\d+) (\d+[.,]\d+)", line)
    if run.returncode or not match:
        raise RuntimeError((number, run.returncode, line, run.stderr))
    startup, switch = (float(value.replace(",", ".")) for value in match.groups())
    report["runs"].append({"run": number, "startup_ms": startup, "switch_ms": switch})
    print(f"{number:2}: {startup:8.2f} ms   {switch:8.2f} ms", flush=True)
report["wall_seconds"] = round(time.monotonic() - start, 3)
for field, target in (("startup_ms",1000), ("switch_ms",300)):
    times = [row[field] for row in report["runs"]]
    report[field] = {"median": round(statistics.median(times), 2), "max": max(times),
                     "within_target": sum(t <= target for t in times)}
print(report["startup_ms"], report["switch_ms"])
(here / "timings.json").write_text(json.dumps(report, indent=2), encoding="utf-8")

