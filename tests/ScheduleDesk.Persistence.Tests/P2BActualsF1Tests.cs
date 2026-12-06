using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using ScheduleDesk.Application.ScheduleSnapshots;
using ScheduleDesk.Persistence;
using ScheduleDesk.Scheduling;

namespace ScheduleDesk.Persistence.Tests;

internal static class P2BActualsF1Tests
{
    private sealed class FixedClock(DateTimeOffset now) : IUtcClock
    {
        public DateTimeOffset UtcNow { get; set; } = now;
    }

    public static void Run(Action<string, Action> check, string tempRoot, string requestJson)
    {
        var identity = ImmutableScheduleWorkflow.ReadRequestIdentity(requestJson);
        Guid projectA = identity.ProjectId;
        Guid versionA = identity.ScheduleVersionId;
        byte[] rawSourceBytes = Encoding.UTF8.GetBytes("<Project><Name>P2B-R4-Synthetic</Name></Project>");
        string originSha = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(rawSourceBytes));
        string provJson = $"{{\"converter\":\"p2b-r4-test\",\"sourceOriginSha256\":\"{originSha}\"}}";

        check("P2B-R4-01/02/03 Negative guards: confirm<reported, approve<cutoff, bad prior lineage, unknown calendar, coverage exhausted", () =>
        {
            string dbPath = Path.Combine(tempRoot, "p2b-r4-guards.sqlite3");
            var clock = new FixedClock(DateTimeOffset.Parse("2026-01-05T08:00:00+08:00"));
            var repo = SqliteImmutableScheduleRepository.OpenP2BActualsF1(dbPath);
            repo.CreateProject(new(projectA, "R4-Guards", "Synthetic/Test", clock.UtcNow));
            repo.RegisterBaselineV0(ControlledV0Admission.CreateVerified(projectA, versionA, "V0", "mspdi:g.xml", rawSourceBytes, provJson, requestJson), clock.UtcNow);
            var wf = new P2BActualsWorkflow(repo, clock);

            string validTask = JsonNode.Parse(requestJson)!["activities"]!.AsArray()[0]!["taskId"]!.GetValue<string>();
            Guid fId = Guid.NewGuid();
            var repTime = DateTimeOffset.Parse("2026-01-04T19:00:00+08:00");
            wf.StageE1(fId, projectA, validTask, "InProgress", DateTimeOffset.Parse("2026-01-02T00:00:00+08:00"), null, 14400, false,
                DateTimeOffset.Parse("2026-01-04T18:00:00+08:00"), repTime);

            // R4-01: confirm before reported rejected
            clock.UtcNow = DateTimeOffset.Parse("2026-01-04T18:30:00+08:00");
            bool confirmBeforeReportFailed = false;
            try { wf.ConfirmE1(fId, "Rev-1"); } catch (InvalidDataException) { confirmBeforeReportFailed = true; }
            if (!confirmBeforeReportFailed) throw new Exception("Confirm before report was not rejected.");

            // Confirm after report succeeds
            clock.UtcNow = DateTimeOffset.Parse("2026-01-04T20:00:00+08:00");
            wf.ConfirmE1(fId, "Rev-1");

            // R4-02: approve before cutoff rejected
            var w1Cutoff = DateTimeOffset.Parse("2026-01-05T00:00:00+08:00");
            bool approveEarlyFailed = false;
            try { wf.ApproveWeeklyF1Cycle(Guid.NewGuid(), projectA, 1, 1, new("Asia/Shanghai", 480, w1Cutoff, w1Cutoff), "App-1"); }
            catch (InvalidDataException) { approveEarlyFailed = true; }
            if (!approveEarlyFailed) throw new Exception("Approval before cutoff was not rejected.");

            // Approve after cutoff succeeds
            clock.UtcNow = DateTimeOffset.Parse("2026-01-05T09:00:00+08:00");
            Guid snapW1 = Guid.NewGuid();
            wf.ApproveWeeklyF1Cycle(snapW1, projectA, 1, 1, new("Asia/Shanghai", 480, w1Cutoff, w1Cutoff), "App-1");

            // R4-02: wrong prior order (cycle 1 rev 1 citing cycle 1 rev 1) rejected
            bool badPriorOrder = false;
            try { wf.ApproveWeeklyF1Cycle(Guid.NewGuid(), projectA, 1, 1, new("Asia/Shanghai", 480, w1Cutoff, w1Cutoff), "App-1", priorF1SnapshotId: snapW1); }
            catch (SnapshotIdentityConflictException) { badPriorOrder = true; }
            if (!badPriorOrder) throw new Exception("Invalid prior order was not rejected.");

            // R4-03: unknown calendar & coverage exhausted
            var calDeclared = new P2BCalendarProfile("CAL-KNOWN", true, false,
                [new P2BWorkInterval(DateTimeOffset.Parse("2026-01-05T08:00:00+08:00").ToUnixTimeSeconds(), DateTimeOffset.Parse("2026-01-05T12:00:00+08:00").ToUnixTimeSeconds())]);
            var unkRes = P2BActualsCpmEngine.Calculate(
                [new("T1", "T1", 3600, false, true, CalendarId: "CAL-MISSING")], [], [],
                new("Asia/Shanghai", 480, w1Cutoff, w1Cutoff, Calendars: [calDeclared]));
            if (unkRes.Status != "Blocked" || unkRes.DiagnosticCode != "P2B_UNKNOWN_CALENDAR")
                throw new Exception($"Expected P2B_UNKNOWN_CALENDAR, got {unkRes.Status}/{unkRes.DiagnosticCode}");

            var exhRes = P2BActualsCpmEngine.Calculate(
                [new("T1", "T1", 28800, false, true, CalendarId: "CAL-KNOWN")], [], [],
                new("Asia/Shanghai", 480, w1Cutoff, w1Cutoff, Calendars: [calDeclared]));
            if (exhRes.Status != "Blocked" || exhRes.DiagnosticCode != "P2B_CALENDAR_COVERAGE_EXHAUSTED")
                throw new Exception($"Expected P2B_CALENDAR_COVERAGE_EXHAUSTED, got {exhRes.Status}/{exhRes.DiagnosticCode}");
        });

        check("P2B-R4-04/05 Formal CLI-ingested Plant V0 -> W1/W2 formal F1 cycles + reopen recompute + readonly SQLite summary", () =>
        {
            string? formalPlantDb = Environment.GetEnvironmentVariable("P2B_R4_PLANT_DB");
            if (string.IsNullOrWhiteSpace(formalPlantDb) || !File.Exists(formalPlantDb))
                throw new Exception("P2B_R4_PLANT_DB must point to the SQLite DB created by CLI register-synthetic-plant-v0.");

            string dbCopy = Path.Combine(tempRoot, "plant_formal_v0_r4_run.sqlite3");
            File.Copy(formalPlantDb, dbCopy, overwrite: true);

            Guid plantProj = Guid.Parse("77777777-0306-4000-8000-000000000001");
            var clock = new FixedClock(DateTimeOffset.Parse("2026-01-04T21:00:00+08:00"));
            var repo = SqliteImmutableScheduleRepository.OpenP2BActualsF1(dbCopy);
            var v0 = repo.GetBaselineV0(plantProj) ?? throw new Exception("Formal CLI-ingested Plant V0 missing.");
            var v0Ver = repo.GetScheduleVersion(plantProj, v0.ScheduleVersionId) ?? throw new Exception("Plant V0 version missing.");
            var wf = new P2BActualsWorkflow(repo, clock);

            Guid f1 = Guid.NewGuid(), f2 = Guid.NewGuid(), f3Late = Guid.NewGuid();
            wf.StageE1(f1, plantProj, "plant-uid-1", "Completed", DateTimeOffset.Parse("2026-01-01T08:00:00+08:00"), DateTimeOffset.Parse("2026-01-03T17:00:00+08:00"), 0, false, DateTimeOffset.Parse("2026-01-03T17:00:00+08:00"), DateTimeOffset.Parse("2026-01-04T19:00:00+08:00"));
            wf.ConfirmE1(f1, "Plant-Reviewer");
            wf.StageE1(f2, plantProj, "plant-uid-2", "InProgress", DateTimeOffset.Parse("2026-01-03T17:00:00+08:00"), null, 28800, true, DateTimeOffset.Parse("2026-01-04T16:00:00+08:00"), DateTimeOffset.Parse("2026-01-04T20:00:00+08:00"));
            wf.ConfirmE1(f2, "Plant-Reviewer");
            wf.StageE1(f3Late, plantProj, "plant-uid-3", "InProgress", DateTimeOffset.Parse("2026-01-04T08:00:00+08:00"), null, 28800 * 2, false, DateTimeOffset.Parse("2026-01-04T17:00:00+08:00"), DateTimeOffset.Parse("2026-01-05T08:00:00+08:00"));
            clock.UtcNow = DateTimeOffset.Parse("2026-01-05T09:00:00+08:00");
            wf.ConfirmE1(f3Late, "Plant-Reviewer");

            var w1Bound = DateTimeOffset.Parse("2026-01-05T00:00:00+08:00");
            var f1W1 = wf.ApproveWeeklyF1Cycle(Guid.NewGuid(), plantProj, 1, 1, new("Asia/Shanghai", 480, w1Bound, w1Bound), "Plant-Approver");

            clock.UtcNow = DateTimeOffset.Parse("2026-01-12T08:00:00+08:00");
            Guid f2Upd = Guid.NewGuid();
            wf.StageE1(f2Upd, plantProj, "plant-uid-2", "InProgress", DateTimeOffset.Parse("2026-01-03T17:00:00+08:00"), null, 14400, false, DateTimeOffset.Parse("2026-01-11T16:00:00+08:00"), DateTimeOffset.Parse("2026-01-11T18:00:00+08:00"));
            wf.ConfirmE1(f2Upd, "Plant-Reviewer");

            var w2Bound = DateTimeOffset.Parse("2026-01-12T00:00:00+08:00");
            var f1W2 = wf.ApproveWeeklyF1Cycle(Guid.NewGuid(), plantProj, 2, 1, new("Asia/Shanghai", 480, w2Bound, w2Bound), "Plant-Approver", priorF1SnapshotId: f1W1.F1SnapshotId);

            // Reopen and recompute both weeks
            var reopened = SqliteImmutableScheduleRepository.OpenP2BActualsF1(dbCopy);
            var snaps = reopened.ListF1WeeklySnapshots(plantProj);
            if (snaps.Count != 2) throw new Exception($"Expected 2 plant F1 snapshots, got {snaps.Count}");
            foreach (var snap in snaps)
            {
                var recomputed = P2BActualsCpmEngine.RecalculateFromCanonicalInputJson(snap.CanonicalInputJson);
                if (recomputed.Status != "Computed"
                    || recomputed.InputOverlaySha256 != snap.InputOverlaySha256
                    || recomputed.CoreOutputHash != snap.CoreOutputHash
                    || recomputed.ResultJson != snap.ResultJson)
                    throw new Exception($"Recomputed Cycle {snap.CycleNumber} mismatch.");
            }

            string? evOutDir = Environment.GetEnvironmentVariable("P2B_R4_EVIDENCE_DIR");
            if (!string.IsNullOrWhiteSpace(evOutDir))
            {
                Directory.CreateDirectory(evOutDir);
                File.WriteAllText(Path.Combine(evOutDir, "plant_formal_v0_request.json"), v0Ver.RequestJson, new UTF8Encoding(false));
                File.WriteAllText(Path.Combine(evOutDir, "plant_w1_canonical_input.json"), snaps[0].CanonicalInputJson, new UTF8Encoding(false));
                File.WriteAllText(Path.Combine(evOutDir, "plant_w1_result.json"), snaps[0].ResultJson, new UTF8Encoding(false));
                File.WriteAllText(Path.Combine(evOutDir, "plant_w2_canonical_input.json"), snaps[1].CanonicalInputJson, new UTF8Encoding(false));
                File.WriteAllText(Path.Combine(evOutDir, "plant_w2_result.json"), snaps[1].ResultJson, new UTF8Encoding(false));
                var roSummary = new
                {
                    projectId = plantProj,
                    v0ScheduleVersionId = v0.ScheduleVersionId,
                    v0SourceOriginSha256 = v0.SourceOriginSha256,
                    v0RequestContentSha256 = v0Ver.RequestContentSha256,
                    f1Cycles = snaps.Select(s => new { s.F1SnapshotId, s.CycleNumber, s.RevisionNumber, s.CutoffUtc, s.DataDateUtc, s.ApprovedBy, s.ApprovedAtUtc, s.InputOverlaySha256, s.CoreOutputHash, s.PriorF1SnapshotId }).ToArray()
                };
                File.WriteAllText(Path.Combine(evOutDir, "plant_sqlite_readonly_summary.json"), JsonSerializer.Serialize(roSummary, new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
            }
        });
    }
}
