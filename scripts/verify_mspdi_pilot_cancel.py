"""Cancel a real pilot after SQLite staging via a Windows console control event."""

import ctypes
import hashlib
import json
from pathlib import Path
import signal
import subprocess
import sys


def main():
    pilot, review_cli, kit, evidence = [Path(x).resolve() for x in sys.argv[1:]]
    evidence.mkdir()
    output = evidence / "Snapshots"
    output.mkdir()
    source = (kit / "plan.xml").read_text(encoding="utf-8")
    extra = "\n".join(
        f"<Task><UID>{uid}</UID><Name>Synthetic cancellation row {uid}</Name>"
        "<Summary>0</Summary><Manual>0</Manual><CalendarUID>17</CalendarUID>"
        "<Start>2026-11-02T00:00:00+08:00</Start><Finish>2026-11-02T00:00:01+08:00</Finish>"
        "<Duration>PT1S</Duration></Task>"
        for uid in range(1000, 1350)
    )
    assert "</Tasks>" in source
    xml = evidence / "plan.xml"
    xml.write_bytes(source.replace("</Tasks>", extra + "\n</Tasks>").encode())
    config = kit / "config.json"
    review = evidence / "review.json"
    options = evidence / "options.json"
    options.write_text(json.dumps({
        "dataOrigin": "Synthetic/Test", "projectId": "41800000-b1f1-4bac-8095-ff8f19063422",
        "scheduleVersionId": "e21dcc15-3915-4dc7-a122-7164d7737255", "anchor": "2026-11-02T10:00:00+08:00",
        "targetUid": 7, "targetFinish": "2026-11-02T12:00:00+08:00",
    }), encoding="utf-8")

    inspect_command = ["dotnet", str(review_cli), "plan-inspect", str(xml), str(config)]
    inspected = subprocess.run(inspect_command, capture_output=True, timeout=45)
    (evidence / "inspect.stdout").write_bytes(inspected.stdout)
    (evidence / "inspect.stderr").write_bytes(inspected.stderr)
    (evidence / "inspect.json").write_text(json.dumps({
        "command": inspect_command, "exit": inspected.returncode,
    }, indent=2), encoding="utf-8")
    report = json.loads(inspected.stdout)
    assert inspected.returncode == 2 and not report["issues"] and len(report["reviewCandidates"]) > 2100
    review.write_text(json.dumps({
        "binding": report["binding"], "reviewerLabel": "Synthetic cancellation reviewer",
        "decisions": [{"decisionKey": x["decisionKey"], "status": "Confirm"} for x in report["reviewCandidates"]],
        "executable": False, "production": False,
    }), encoding="utf-8")

    def hashes():
        return {p.name: hashlib.sha256(p.read_bytes()).hexdigest() for p in (xml, config, review, options)}

    command = ["dotnet", str(pilot), "commit-synthetic", str(xml), str(config), str(review), str(options),
               str(output), "Synthetic/Test"]
    kernel = ctypes.WinDLL("kernel32", use_last_error=True)
    console = (ctypes.c_uint * 1)()
    allocated = False
    if not kernel.GetConsoleProcessList(console, len(console)):
        assert kernel.AllocConsole(), ctypes.get_last_error()
        allocated = True

    before = hashes()
    process = subprocess.Popen(command, stdout=subprocess.PIPE, stderr=subprocess.PIPE,
                               creationflags=subprocess.CREATE_NEW_PROCESS_GROUP)
    try:
        staged = process.stderr.readline()
        assert b"staged an unpublished request" in staged, staged
        process.send_signal(signal.CTRL_BREAK_EVENT)
        stdout, stderr = process.communicate(timeout=45)
    finally:
        if process.poll() is None:
            process.kill()
            process.wait(timeout=10)
        if allocated:
            kernel.FreeConsole()
    after = hashes()

    (evidence / "cancel.stdout").write_bytes(stdout)
    (evidence / "cancel.stderr").write_bytes(staged + stderr)
    (evidence / "cancel.json").write_text(json.dumps({
        "command": command, "exit": process.returncode, "event": "CTRL_BREAK_EVENT",
        "trigger": staged.decode().strip(), "publishedOrPendingEntries": [p.name for p in output.iterdir()],
        "inputHashesBefore": before, "inputHashesAfter": after,
    }, indent=2), encoding="utf-8")
    assert process.returncode == 130 and b"cancelled before publication" in stderr, (process.returncode, stderr)
    assert not list(output.iterdir()) and before == after
    print("PASS actual Windows console cancellation after staging; no snapshot or pending directory remained.")


if __name__ == "__main__":
    main()
