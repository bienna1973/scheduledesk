# MSPDI synthetic whole-plan preview

Run this CLI with authorized synthetic source files. The picture of the
plan retains the source UID, raw dates, raw duration and field locations.
The output sets `executable`, `production` and `scheduleImportReady` to
false. Dates are source observations, with UTC equivalents for comparison.
They carry no new scheduling constraints or calculated dates.

## Commands

Run these forms with `dotnet <path-to-ScheduleDesk.MspdiReview.Cli.dll>`.

```text
plan-inspect <xml> <config.json>
plan-record <xml> <config.json> <review-challenge> <Confirm|Reject> <reviewer-label> <key> [<key> ...]
plan-check <xml> <config.json> <review.json> [original-dossier.json]
```

1. Run `plan-inspect`. Exit 2 is expected before review. An eligible source
   exposes the exact decision keys, mapping descriptions and source locations.
   Read the located source fields and the regenerated `dossier <xml>` before
   reviewing. The existing dossier remains Unreviewed.
2. To record the complete reviewed set, pass the current `reviewChallenge`
   and each complete exact key to `plan-record`. Capture its stdout as UTF-8
   JSON. The reviewer label is operator supplied and carries no authentication
   or signature. A rejection can be recorded explicitly.
3. Run `plan-check` with the record. Exit 0 means the entire read-only plan
   projection is available. Exit 2 means `plan` is null and the report has
   source issues or review errors. The optional original dossier is compared
   byte for byte with the regenerated dossier. Exit 3 indicates malformed
   input or refused record creation. Exit 64 indicates incorrect arguments.

The binding hashes the actual XML bytes, canonical regenerated dossier and
exact UTF-8 configuration file bytes. It also captures the first review
policy version, FS0 relationship policy version, mapping rules version and
whole-plan policy version. Reformatting configuration invalidates the review.
A changed binding, missing/extra/duplicate decision key, rejection, unsupported
status or absent label stops the full projection. Existing first and second
delivery commands remain available. C forwards only validated per-link
decision statuses to the second-delivery policy.

## Synthetic support and refusal rules

| Area | Supported | Refused |
| --- | --- | --- |
| Profile | MSPDI namespace, SaveVersion 14, a project name and one explicit calendar reference | Other versions and unsupported fields |
| Time | Explicit fixed +08:00 and integral seconds. Source start is inside finite coverage and source finish may equal its exclusive coverage end. | Local time without offset, other offsets, fractional timestamps, TZDB/DST, reversed dates or out-of-coverage records |
| Calendar | One base calendar with absent or -1 BaseCalendarUID. Positive exact UID shared by configuration, definition, project and every task. Seven explicitly working days, one to five adjacent periods per day covering 00:00:00 to explicit 24:00:00. | Calendar fallback, name-based guessing, inheritance, exceptions, work-week overrides, gaps, overlaps and ambiguous midnight intervals |
| Activity | Positive canonical Int32 UID, name, Summary=0, Manual=0, and optional ExternalTask, IsSubproject, IsNull or Milestone flags with value 0 | Summaries, milestones, external and null tasks, subprojects, manual scheduling, ambiguous UID, hierarchy, resources, progress and constraints |
| Duration | Positive, checked integer PT hours/minutes/seconds. Exact recorded elapsed time on C24. | Days, workday inference, fractional or overflowing durations, elapsed-time mismatch |
| Relationships | Complete reviewed set from the existing local FS+0 policy. The predecessor's recorded finish must not follow the successor's recorded start. | Zero-link source under the existing B policy, unsupported types or lag, cross-project edges, duplicates, cycles and missing endpoints |
| Source structure | Exact understood fields, preserving source values and paths used for each decision | Unknown XML fields, extension namespaces, duplicate fields or unexpected attributes/mixed content |

Configuration shape:

```json
{
  "offset": "+08:00",
  "calendar": "C24",
  "calendarUid": 17,
  "coverageStart": "2026-11-02T00:00:00+08:00",
  "coverageEnd": "2026-11-03T00:00:00+08:00"
}
```

The accepted input is a deliberately narrow synthetic subset. A successful
preview does not establish Microsoft Project export compatibility beyond that
subset. The frozen basis for a finite fixed-offset synthetic C24 and FS+0 is
`docs/contracts/a2-1.1.0/BASELINE-CORE-A2-1.0.0.md`. MSPDI XML structure
references include Microsoft's [Project element](https://learn.microsoft.com/en-us/office-project/xml-data-interchange/project-element?view=project-client-2016)
and [calendar working periods](https://learn.microsoft.com/en-us/office-project/xml-data-interchange/workingtime-element-calendar?view=project-client-2016).

## Reproduce the matrix on Windows

```powershell
dotnet build ScheduleDesk.sln -c Release
dotnet build tools/ScheduleDesk.MspdiReview.Cli -c Release
$cli = 'tools/ScheduleDesk.MspdiReview.Cli/bin/Release/net10.0/ScheduleDesk.MspdiReview.Cli.dll'
python -B scripts/verify_mspdi_plan_preview_cli.py $cli <new-evidence-directory>
```

The matrix writes synthetic inputs and records in its evidence directory. It
preserves actual stdout, stderr, exit code and input hashes before and after
each invocation. The CLI itself reads files and writes only stdout and stderr.
