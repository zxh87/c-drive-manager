"""Run ten independent NTFS ranking measurements from an elevated prompt."""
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
record = {"started": datetime.now().astimezone().isoformat(),
          "exe_sha256": sha256(binary.read_bytes()).hexdigest(), "runs": []}
start = time.monotonic()
for number in range(1, 11):
    run = subprocess.run([str(binary), "--measure-ntfs", "--bench-hidden"], capture_output=True, timeout=60)
    lines = run.stdout.decode("utf-8", errors="replace").strip()
    result = re.fullmatch(r"NTFS_HOME ms=([\d.,]+) files=(\d+) directories=(\d+) unreadable=(\d+) reparse=(\d+) rows=(\d+)"
                          r"\r?\nMEASURE [\d.,]+ ([\d.,]+)", lines)
    if run.returncode or not result:
        raise RuntimeError((number, run.returncode, lines, run.stderr))
    startup, switch = (float(result[i].replace(",", ".")) for i in (1, 7))
    files, dirs, incomplete, links, rows = (int(result[i]) for i in range(2, 7))
    record["runs"].append(dict(run=number, startup_ms=startup, switch_ms=switch,
                               files=files, directories=dirs, incomplete=incomplete, links=links, rows=rows))
    print(f"{number:2}: {startup:8.2f} ms   {switch:8.2f} ms   {files:,} files", flush=True)
for field in ("startup_ms", "switch_ms"):
    values = [v[field] for v in record["runs"]]
    record[field] = {"median": round(statistics.median(values), 2), "max": max(values)}
record["wall_seconds"] = round(time.monotonic() - start, 3)
(here / "ntfs-timings.json").write_text(json.dumps(record, indent=2), encoding="utf-8")
print(record["startup_ms"], record["switch_ms"])
if record["startup_ms"]["median"] > 8000 or record["startup_ms"]["max"] > 12000 or record["switch_ms"]["max"] > 300:
    raise SystemExit("NTFS performance target missed")
