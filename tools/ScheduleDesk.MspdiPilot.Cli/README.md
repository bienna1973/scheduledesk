# Synthetic MSPDI import pilot

This separate Windows CLI rebuilds the 03-04 reviewed plan from XML,
configuration and a complete review record. It supplies one finite fixed
+08:00 C24 A2 Request, one explicit project anchor and one explicit analytical
Finish target to the published dispatcher. The approved 03-04 scope is the full
input allowlist for this pilot. Source Start/Finish remain recorded observations.
The Request applies the supplied project anchor and analysis target, with no
activity constraints.

The pilot accepts only explicitly authorized synthetic MSPDI fixtures. A named
reviewer is an unauthenticated label. The commit command captures intent for
this isolated Synthetic/Test invocation. Reports explicitly set production=false.

## Run

```powershell
dotnet build tools/ScheduleDesk.MspdiPilot.Cli -c Release
$pilot = 'tools/ScheduleDesk.MspdiPilot.Cli/bin/Release/net10.0/ScheduleDesk.MspdiPilot.Cli.dll'
dotnet $pilot plan.xml config.json confirmed.json options.json
dotnet $pilot commit-synthetic plan.xml config.json confirmed.json options.json <existing-local-test-container> Synthetic/Test
```

The default invocation validates and actually computes in memory. It creates no
database or output directory. The commit invocation accepts a test container
directory. It never opens an existing database destination for writing.
The directory must be below a local fixed volume root and have no reparse
point in its ancestry.

Example options:

```json
{
  "dataOrigin": "Synthetic/Test",
  "projectId": "21800000-b1f1-4bac-8095-ff8f19063422",
  "scheduleVersionId": "c21dcc15-3915-4dc7-a122-7164d7737255",
  "anchor": "2026-11-02T10:00:00+08:00",
  "targetUid": 7,
  "targetFinish": "2026-11-02T12:00:00+08:00"
}
```

Both instants must be whole-second, explicitly fixed +08:00, ordered and inside
the reviewed calendar coverage. A2 independently decides whether calendar
coverage is adequate for calculating all requested endpoints. Project and
version IDs are explicit non-empty UUIDs. The task ID is UUIDv5 with project UUID
as namespace and the UTF-8 name `ScheduleDesk/MSPDI/Task/<canonical UID>`.
Source UID identity therefore assumes the operator uses the same project UUID
only for successive versions of the same synthetic source lineage.

The report preserves the review binding, raw XML/configuration/dossier/review/
options/registry SHA-256 values, source UID and field locations, original XML
duration text and source-observed dates. Request content hashing and result
content hashing cover the exact emitted UTF-8 bytes. A calendar content hash is
auxiliary provenance. Formal InputHash and CoreOutputHash are the unchanged
published-engine values.

## Commit and readback

The pilot uses the existing immutable workflow and SQLite schema v1 in hidden
pending staging on the destination volume. It requires Computed, then opens
SQLite in read-only mode as a separate reader and checks all project/version/
run metadata, exact stored Request and Result, formal hashes and unchanged DB
bytes. The only publish action is a same-volume directory rename to
`pilot-<project UUID N>-<version UUID N>`. The directory contains
`snapshot.sqlite3`, `request.json`, `result.json` and `receipt.json`.
Its project origin and version label are Synthetic/Test.

Concurrent commits to the same destination compete to create one directory.
A repeat in the same container is refused. Deliberate reproductions in different
containers produce the same logical Request, Result and formal hashes. Run UUIDs,
timestamps and database bytes remain per-run evidence.

Ctrl+C or Ctrl+Break is checked before staging, around workflow calculation and
immediately before publication. An interrupted calculation never publishes a
partial snapshot. A hard process termination may strand a hidden
`.pilot-pending-*` directory, which remains unpublished and is outside the
pilot output contract. Once the rename completes, the snapshot is committed.

| Exit | Meaning |
| --- | --- |
| 0 | Computed verification or computed read-back snapshot published |
| 2 | 03-04 review rejected or A2 returned a non-Computed status |
| 3 | Input, path, identity or storage verification rejected |
| 64 | Invalid invocation |
| 130 | Console cancellation before publication |

The pilot keeps published A2 engine Result bytes intact. The existing result
JSON Schema and the current published engine disagree on several nullable
evidence fields. The same discrepancy is observable by directly executing a
frozen synthetic control Request. Review evidence records the independent
schema check separately from the engine's formal hashes.

## Reproduce verification

```powershell
dotnet build tools/ScheduleDesk.MspdiPilot.Cli -c Release
dotnet build tools/ScheduleDesk.MspdiReview.Cli -c Release
$pilot = 'tools/ScheduleDesk.MspdiPilot.Cli/bin/Release/net10.0/ScheduleDesk.MspdiPilot.Cli.dll'
$review = 'tools/ScheduleDesk.MspdiReview.Cli/bin/Release/net10.0/ScheduleDesk.MspdiReview.Cli.dll'
python -B scripts/verify_mspdi_pilot_cli.py $pilot <execution-kit-samples> <new-evidence-directory>
python -B scripts/verify_mspdi_pilot_cancel.py $pilot $review <execution-kit-samples> <new-cancellation-evidence-directory>
```

The scripts record commands, original streams and exit codes. The positive
calculation is compared with a manually specified chain result and a separate
Python SQLite read-only query. Real user plans, general Microsoft Project
exports, production import and production schedule version authorization remain
outside the pilot.
