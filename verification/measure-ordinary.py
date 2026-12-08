"""Time the portable app's normal scan and first rendered ranking for C:\\."""
from datetime import datetime
from hashlib import sha256
from pathlib import Path
import json
import re
import subprocess
import time

here = Path(__file__).resolve().parent
exe = here.parent / "portable" / "CDriveManager.exe"
start = time.monotonic()
record = {"started": datetime.now().astimezone().isoformat(), "exe_sha256": sha256(exe.read_bytes()).hexdigest()}
run = subprocess.run([str(exe), "--measure-scan", "--bench-hidden"], capture_output=True, timeout=3600)
lines = run.stdout.decode("utf-8", errors="replace").strip()
print(lines, flush=True)
fields = re.search(r"SCAN_HOME ms=([\d.,]+) files=(\d+) directories=(\d+) unreadable=(\d+) reparse=(\d+) rows=(\d+)", lines)
switch = re.search(r"MEASURE [\d.,]+ ([\d.,]+)", lines)
if run.returncode or not fields or not switch:
    raise RuntimeError("The native window did not finish rendering the measured rankings")
record.update(dict(zip(("home_ms", "files", "directories", "unreadable", "reparse", "rows"),
                       [float(fields[1].replace(",", "."))] + [int(v) for v in fields.groups()[1:]])))
record["users_ms"] = float(switch[1].replace(",", "."))
record["wall_seconds"] = round(time.monotonic() - start, 3)
(here / "ordinary-timing.json").write_text(json.dumps(record, indent=2), encoding="utf-8")
