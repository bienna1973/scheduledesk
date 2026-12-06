# MSPDI local FS+0 relationship preview

This Windows-compatible CLI reads MSPDI XML and emits a non-production, non-executable
relationship preview to stdout. `scheduleImportReady` is always false. A reviewer
label records who was named during review. It carries no authentication or signature.

```text
preview-inspect <xml>
preview-record <xml> <dossier-sha256> <Confirm|Reject> <reviewer-label> <key> [<key> ...]
preview-check <xml> <review.json> [original-dossier.json]
```

Run the commands with `dotnet <path-to-ScheduleDesk.MspdiReview.Cli.dll>`. Inspect
returns 2 because explicit review is still required. For an eligible source, review
the complete candidate list, then pass every candidate's exact `decisionKey`, the
displayed dossier digest and a reviewer label to record. Save record stdout as
UTF-8 JSON and supply it to check. A complete confirmation yields exit 0 from check.
Use `dossier <xml>` to obtain the original dossier if an exact byte comparison is
also needed. Preserve raw stdout when saving the dossier, including its encoding.

The review binds to the actual source SHA-256, regenerated dossier SHA-256 and
preview policy version. An input change, dossier change or policy upgrade requires
fresh review. The key set must match exactly, with one decision per relationship.
This is content-bound review without a clock-based expiry. The existing dossier
stays Unreviewed and the prior commands keep their original behavior.

Policy `MSPDI-LOCAL-FS0-PREVIEW-1` uses the same bounded XML parse and regular
preflight as dossier generation. Any blocking source or mapping result fails
the preview. Within an eligible source, the relationship fields must be scalar
MSPDI fields with exact values `Type=1`, `LinkLag=0`, and `CrossProject=0`.
`LagFormat` may be absent or empty. No numeric `LagFormat` enumeration is
interpreted. Zero is the endpoint identity for FS in
`docs/contracts/a2-1.1.0/BASELINE-CORE-A2-1.0.0.md`. The CLI requires explicit
zero lag even when the format is absent.

Each endpoint must be an unambiguous positive Int32 UID of a local leaf activity
with explicit `Summary=0`. Project summaries, WBS summaries, milestones, external
activities, subprojects and null tasks are ineligible. Canonical numeric identities
and outline metadata avoid aliasing and outline contradictions. The preflight
rejects cycles, and the preview rejects self-links, missing endpoints, duplicate
edges and unknown or ambiguous relation fields. A relationship receives its
predecessor from `PredecessorUID` and its successor from the enclosing task.
Report ordering follows XML document order. The source path and one-based line
and column identify the source link element.

A blocked or incompletely reviewed source yields an empty `relations` array,
with diagnostics or review errors. A source with no supported links also yields
exit 2. The report is a projection of relationships only. Calendars, activities,
durations, dates, time zones, constraints and other schedule data stay unmapped.

| Exit | Meaning |
| --- | --- |
| 0 | Review record emitted or relationship-only preview ready |
| 2 | Preview withheld |
| 3 | Unreadable or malformed input, or invalid review submission |
| 64 | Incorrect command arguments |

The feature writes only stdout/stderr. It creates no A2 request or schedule version
and has no calculation or persistence entry point. To reproduce the synthetic
CLI matrix from the repository root, run:

```powershell
dotnet build tools/ScheduleDesk.MspdiReview.Cli -c Release
python -B scripts/verify_mspdi_fs0_preview_cli.py tools/ScheduleDesk.MspdiReview.Cli/bin/Release/net10.0/ScheduleDesk.MspdiReview.Cli.dll <new-evidence-directory>
```
