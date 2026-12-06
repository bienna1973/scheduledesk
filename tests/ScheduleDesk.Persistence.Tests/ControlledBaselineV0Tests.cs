using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using ScheduleDesk.Application.ScheduleSnapshots;
using ScheduleDesk.Persistence;

namespace ScheduleDesk.Persistence.Tests;

internal static class ControlledBaselineV0Tests
{
    private sealed class NullRegistryProvider : ICalculationEngineRegistryProvider
    {
        public string? ReadRegistryJson(string requestSchemaVersion) => null;
    }

    public static void Run(Action<string, Action> check, string tempRoot, string requestJson,
        PublishedScheduleEngineDispatcher dispatcher)
    {
        ICalculationEngineRegistryProvider registries = new NullRegistryProvider();
        byte[] rawSourceBytes = Encoding.UTF8.GetBytes("<Project><Name>Synthetic-V0-Test</Name></Project>");
        string expectedOriginHash = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(rawSourceBytes));
        string provJson = $"{{\"converter\":\"test-suite\",\"scope\":\"Synthetic/Test\",\"sourceOriginSha256\":\"{expectedOriginHash}\"}}";
        var identity = ImmutableScheduleWorkflow.ReadRequestIdentity(requestJson);
        Guid projectA = identity.ProjectId;
        Guid versionA = identity.ScheduleVersionId;

        check("R6-01 ControlledV0Admission returns isolated defensive copies with no reachable backing array", () =>
        {
            var adm = ControlledV0Admission.CreateVerified(projectA, versionA, "V0", "mspdi:a.xml", rawSourceBytes, provJson, requestJson);
            if (System.Runtime.InteropServices.MemoryMarshal.TryGetArray(adm.FrozenSourceRawBytes, out var seg) && seg.Array is not null)
                seg.Array[0] ^= 0xFF;
            if (!adm.FrozenSourceRawBytes.Span.SequenceEqual(rawSourceBytes))
                throw new Exception("Mutating returned ReadOnlyMemory segment corrupted ControlledV0Admission backing array.");
        });

        check("R5-01 Public API surface exposes no public V0 admission constructor/factory, no mutable byte[] on admission, and no raw-tuple repository writer", () =>
        {
            var admType = typeof(ControlledV0Admission);
            if (admType.GetConstructors(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance).Length != 0)
                throw new Exception("ControlledV0Admission must have no public constructors.");
            if (admType.GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static).Length != 0)
                throw new Exception("ControlledV0Admission must have no public static factory methods.");
            if (admType.GetProperty(nameof(ControlledV0Admission.FrozenSourceRawBytes))!.PropertyType == typeof(byte[]))
                throw new Exception("ControlledV0Admission must not expose mutable byte[].");
            foreach (var repoType in new[] { typeof(IImmutableScheduleRepository), typeof(SqliteImmutableScheduleRepository) })
            {
                var methods = repoType.GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
                    .Where(m => m.Name == nameof(IImmutableScheduleRepository.RegisterBaselineV0)).ToArray();
                if (methods.Length != 1 || methods[0].GetParameters().Length != 2 || methods[0].GetParameters()[0].ParameterType != typeof(ControlledV0Admission))
                    throw new Exception($"{repoType.Name}.RegisterBaselineV0 must only accept (ControlledV0Admission, DateTimeOffset).");
            }
        });

        check("R3-G01 Default constructor stays Schema v1; OpenControlledV0 opts into Schema v2", () =>
        {
            string v1Db = Path.Combine(tempRoot, "r3-default-v1.sqlite3");
            _ = new SqliteImmutableScheduleRepository(v1Db);
            using (var conn = new SqliteConnection($"Data Source={v1Db}"))
            {
                conn.Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "PRAGMA user_version;";
                if (Convert.ToInt32(cmd.ExecuteScalar()) != 1) throw new Exception("Default repository did not stay at v1.");
            }
            string v2Db = Path.Combine(tempRoot, "r3-optin-v2.sqlite3");
            _ = SqliteImmutableScheduleRepository.OpenControlledV0(v2Db);
            using (var conn = new SqliteConnection($"Data Source={v2Db}"))
            {
                conn.Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "PRAGMA user_version;";
                if (Convert.ToInt32(cmd.ExecuteScalar()) != 2) throw new Exception("OpenControlledV0 did not migrate to v2.");
            }
        });

        check("R3-G01 INSERT OR REPLACE, UPDATE, DELETE rejected under recursive_triggers OFF and ON; CHECK rejects malformed SHA with valid parent", () =>
        {
            string dbPath = Path.Combine(tempRoot, "r3-g01-immutability.sqlite3");
            var repo = SqliteImmutableScheduleRepository.OpenControlledV0(dbPath);
            var wf = new ImmutableScheduleWorkflow(repo, dispatcher, registries);
            wf.CreateSyntheticProject(projectA, "V0 Immutability");
            wf.RegisterControlledBaselineV0(ControlledV0Admission.CreateVerified(projectA, versionA, "V0", "mspdi:synthetic.xml", rawSourceBytes, provJson, requestJson));

            foreach (string trigMode in new[] { "OFF", "ON" })
            {
                using var conn = new SqliteConnection($"Data Source={dbPath};Foreign Keys=True");
                conn.Open();
                using (var pragma = conn.CreateCommand()) { pragma.CommandText = $"PRAGMA recursive_triggers = {trigMode};"; pragma.ExecuteNonQuery(); }

                foreach (string sql in new[]
                {
                    $"INSERT OR REPLACE INTO ProjectBaselineV0(project_id,schedule_version_id,source_origin_sha256,source_reference,source_raw_bytes,provenance_json,registered_at_utc) VALUES('{projectA:D}','{versionA:D}','{expectedOriginHash}','tampered',X'01','{{}}','2026-12-05T00:00:00Z');",
                    $"UPDATE ProjectBaselineV0 SET source_reference='tampered' WHERE project_id='{projectA:D}';",
                    $"DELETE FROM ProjectBaselineV0 WHERE project_id='{projectA:D}';"
                })
                {
                    bool aborted = false;
                    try { using var cmd = conn.CreateCommand(); cmd.CommandText = sql; cmd.ExecuteNonQuery(); }
                    catch (SqliteException) { aborted = true; }
                    if (!aborted) throw new Exception($"SQLite allowed mutation under recursive_triggers={trigMode}: {sql}");
                }
            }

            Guid projectB = Guid.NewGuid();
            Guid versionB = Guid.NewGuid();
            var nodeB = JsonNode.Parse(requestJson)!.AsObject();
            nodeB["projectId"] = projectB.ToString("D");
            nodeB["scheduleVersionId"] = versionB.ToString("D");
            wf.CreateSyntheticProject(projectB, "V0 Check Parent");
            wf.CommitRequestSnapshot(projectB, versionB, "V0-B", "ref:b", nodeB.ToJsonString());

            using (var conn = new SqliteConnection($"Data Source={dbPath};Foreign Keys=True"))
            {
                conn.Open();
                foreach (string badHash in new[] { "sha256:a", "sha256:abcXYZ", "sha256:0garbage", "sha256:" + new string('A', 64) })
                {
                    string? err = null;
                    try
                    {
                        using var cmd = conn.CreateCommand();
                        cmd.CommandText = "INSERT INTO ProjectBaselineV0(project_id,schedule_version_id,source_origin_sha256,source_reference,source_raw_bytes,provenance_json,registered_at_utc) VALUES($p,$v,$h,'ref',X'01','{}','2026-12-05T00:00:00Z');";
                        cmd.Parameters.AddWithValue("$p", projectB.ToString("D"));
                        cmd.Parameters.AddWithValue("$v", versionB.ToString("D"));
                        cmd.Parameters.AddWithValue("$h", badHash);
                        cmd.ExecuteNonQuery();
                    }
                    catch (SqliteException ex) { err = ex.Message; }
                    if (err is null || !err.Contains("CHECK constraint failed", StringComparison.OrdinalIgnoreCase))
                        throw new Exception($"Expected CHECK constraint failure for '{badHash}', got: {err ?? "NO ERROR"}");
                }
            }
        });

        check("R3-01/R3-05 Provenance mismatch, altered Request/version/provenance, and cross-project version reuse rejected with zero extra rows", () =>
        {
            string dbPath = Path.Combine(tempRoot, "r3-01-05-conflicts.sqlite3");
            var repo = SqliteImmutableScheduleRepository.OpenControlledV0(dbPath);
            var wf = new ImmutableScheduleWorkflow(repo, dispatcher, registries);
            wf.CreateSyntheticProject(projectA, "V0 Project A");

            // R3-01: Provenance sourceOriginSha256 mismatch rejected before write
            bool badProvRejected = false;
            try { wf.RegisterControlledBaselineV0(ControlledV0Admission.CreateVerified(projectA, versionA, "V0", "mspdi:a.xml", rawSourceBytes, "{\"converter\":\"test-suite\",\"sourceOriginSha256\":\"sha256:0000000000000000000000000000000000000000000000000000000000000000\"}", requestJson)); }
            catch (SnapshotIdentityConflictException) { badProvRejected = true; }
            if (!badProvRejected || repo.ListScheduleVersions(projectA).Count != 0)
                throw new Exception("Mismatched provenance was not rejected before write.");

            // Legitimate registration + idempotent replay
            wf.RegisterControlledBaselineV0(ControlledV0Admission.CreateVerified(projectA, versionA, "V0", "mspdi:a.xml", rawSourceBytes, provJson, requestJson));
            wf.RegisterControlledBaselineV0(ControlledV0Admission.CreateVerified(projectA, versionA, "V0", "mspdi:a.xml", rawSourceBytes, provJson, requestJson));

            // R3-05a: Changed Request only
            bool reqConflict = false;
            try { wf.RegisterControlledBaselineV0(ControlledV0Admission.CreateVerified(projectA, versionA, "V0", "mspdi:a.xml", rawSourceBytes, provJson, requestJson + " ")); }
            catch (SnapshotIdentityConflictException) { reqConflict = true; }
            if (!reqConflict) throw new Exception("Changed Request was not rejected.");

            // R3-05b: Changed versionId only
            Guid versionA2 = Guid.NewGuid();
            var nodeA2 = JsonNode.Parse(requestJson)!.AsObject();
            nodeA2["scheduleVersionId"] = versionA2.ToString("D");
            bool verConflict = false;
            try { wf.RegisterControlledBaselineV0(ControlledV0Admission.CreateVerified(projectA, versionA2, "V0", "mspdi:a.xml", rawSourceBytes, provJson, nodeA2.ToJsonString())); }
            catch (SnapshotIdentityConflictException) { verConflict = true; }
            if (!verConflict) throw new Exception("Changed versionId was not rejected.");

            // R3-05c: Changed provenance metadata only
            string prov2 = $"{{\"converter\":\"other-converter\",\"sourceOriginSha256\":\"{expectedOriginHash}\"}}";
            bool provConflict = false;
            try { wf.RegisterControlledBaselineV0(ControlledV0Admission.CreateVerified(projectA, versionA, "V0", "mspdi:a.xml", rawSourceBytes, prov2, requestJson)); }
            catch (SnapshotIdentityConflictException) { provConflict = true; }
            if (!provConflict) throw new Exception("Changed provenance was not rejected.");

            if (repo.ListScheduleVersions(projectA).Count != 1)
                throw new Exception("Rejected V0 attempts left extra ScheduleVersions rows.");

            // R3-05d: Cross-project reuse of versionA rejected
            Guid projectB = Guid.NewGuid();
            wf.CreateSyntheticProject(projectB, "V0 Project B");
            var nodeB = JsonNode.Parse(requestJson)!.AsObject();
            nodeB["projectId"] = projectB.ToString("D");
            bool crossConflict = false;
            try { wf.RegisterControlledBaselineV0(ControlledV0Admission.CreateVerified(projectB, versionA, "V0-B", "mspdi:a.xml", rawSourceBytes, provJson, nodeB.ToJsonString())); }
            catch (SnapshotIdentityConflictException) { crossConflict = true; }
            if (!crossConflict || repo.GetBaselineV0(projectB) is not null)
                throw new Exception("Cross-project ScheduleVersionId reuse was not rejected.");
        });

        check("R3-04/R3-05 Rollback (after_snapshot_insert & after_v0_insert) and concurrent race leave zero loser rows after reopen", () =>
        {
            foreach (string hookPoint in new[] { "after_snapshot_insert", "after_v0_insert" })
            {
                string dbPath = Path.Combine(tempRoot, $"r3-g04-rollback-{hookPoint}.sqlite3");
                var repo = SqliteImmutableScheduleRepository.OpenControlledV0(dbPath);
                repo.CreateProject(new(projectA, "Rollback Project", "Synthetic/Test", DateTimeOffset.UtcNow));
                repo.FaultInjectionHook = stage => { if (stage == hookPoint) throw new IOException($"Simulated fault at {stage}"); };

                bool faulted = false;
                try { repo.RegisterBaselineV0(ControlledV0Admission.CreateVerified(projectA, versionA, "V0", "mspdi:a.xml", rawSourceBytes, provJson, requestJson), DateTimeOffset.UtcNow); }
                catch (IOException) { faulted = true; }
                if (!faulted) throw new Exception($"Fault hook {hookPoint} did not trigger.");

                var reopened = SqliteImmutableScheduleRepository.OpenControlledV0(dbPath);
                if (reopened.GetBaselineV0(projectA) is not null || reopened.ListScheduleVersions(projectA).Count != 0)
                    throw new Exception($"Partial rows remained after simulated rollback at {hookPoint}.");

                var retried = reopened.RegisterBaselineV0(ControlledV0Admission.CreateVerified(projectA, versionA, "V0", "mspdi:a.xml", rawSourceBytes, provJson, requestJson), DateTimeOffset.UtcNow);
                if (retried.SourceOriginSha256 != expectedOriginHash) throw new Exception("Retry after rollback failed.");
            }

            string raceDb = Path.Combine(tempRoot, "r3-g04-race.sqlite3");
            var setup = SqliteImmutableScheduleRepository.OpenControlledV0(raceDb);
            setup.CreateProject(new(projectA, "Race Project", "Synthetic/Test", DateTimeOffset.UtcNow));
            Guid vB = Guid.NewGuid();
            var nodeB = JsonNode.Parse(requestJson)!.AsObject();
            nodeB["scheduleVersionId"] = vB.ToString("D");
            string reqB = nodeB.ToJsonString();
            byte[] rawB = Encoding.UTF8.GetBytes("<B/>");
            string provB = $"{{\"converter\":\"test-suite\",\"sourceOriginSha256\":\"sha256:{Convert.ToHexStringLower(SHA256.HashData(rawB))}\"}}";

            var repo1 = SqliteImmutableScheduleRepository.OpenControlledV0(raceDb);
            var repo2 = SqliteImmutableScheduleRepository.OpenControlledV0(raceDb);
            int successes = 0, conflicts = 0;
            var barrier = new Barrier(2);
            var t1 = Task.Run(() => { barrier.SignalAndWait(); try { repo1.RegisterBaselineV0(ControlledV0Admission.CreateVerified(projectA, versionA, "V0-A", "src:A", rawSourceBytes, provJson, requestJson), DateTimeOffset.UtcNow); Interlocked.Increment(ref successes); } catch (SnapshotIdentityConflictException) { Interlocked.Increment(ref conflicts); } });
            var t2 = Task.Run(() => { barrier.SignalAndWait(); try { repo2.RegisterBaselineV0(ControlledV0Admission.CreateVerified(projectA, vB, "V0-B", "src:B", rawB, provB, reqB), DateTimeOffset.UtcNow); Interlocked.Increment(ref successes); } catch (SnapshotIdentityConflictException) { Interlocked.Increment(ref conflicts); } });
            Task.WaitAll(t1, t2);
            if (successes != 1 || conflicts != 1) throw new Exception($"Expected 1 winner and 1 conflict, got successes={successes}, conflicts={conflicts}");

            var raceReopen = SqliteImmutableScheduleRepository.OpenControlledV0(raceDb);
            if (raceReopen.ListScheduleVersions(projectA).Count != 1 || raceReopen.GetBaselineV0(projectA) is null)
                throw new Exception("Concurrent race loser left an orphan ScheduleVersion row.");
        });

        check("R3-03 Migration-failure rollback preserves v1 intact; subsequent v1->v2 upgrade preserves all Projects, Versions, Runs, Results with no implicit V0", () =>
        {
            string dbPath = Path.Combine(tempRoot, "r3-03-v1-upgrade.sqlite3");
            var v1Repo = new SqliteImmutableScheduleRepository(dbPath);
            var v1Wf = new ImmutableScheduleWorkflow(v1Repo, dispatcher, registries);
            v1Wf.CreateSyntheticProject(projectA, "Legacy P1");
            v1Wf.CommitRequestSnapshot(projectA, versionA, "Legacy V1", "legacy:v1", requestJson);
            var run1 = v1Wf.RunCalculation(projectA, versionA);
            var res1Before = v1Repo.GetCalculationResult(projectA, versionA, run1.RunId)!;
            var ver1Before = v1Repo.GetScheduleVersion(projectA, versionA)!;

            Guid projectB = Guid.NewGuid();
            Guid versionB = Guid.NewGuid();
            var nodeB = JsonNode.Parse(requestJson)!.AsObject();
            nodeB["projectId"] = projectB.ToString("D");
            nodeB["scheduleVersionId"] = versionB.ToString("D");
            v1Wf.CreateSyntheticProject(projectB, "Legacy P2");
            v1Wf.CommitRequestSnapshot(projectB, versionB, "Legacy V2", "legacy:v2", nodeB.ToJsonString());

            // Inject migration failure before commit
            bool migFailed = false;
            try
            {
                SqliteImmutableScheduleRepository.MigrationFaultHook = stage => { if (stage == "before_migration_2_commit") throw new IOException("Simulated 002 migration failure"); };
                _ = SqliteImmutableScheduleRepository.OpenControlledV0(dbPath);
            }
            catch (IOException) { migFailed = true; }
            finally { SqliteImmutableScheduleRepository.MigrationFaultHook = null; }
            if (!migFailed) throw new Exception("Migration fault hook did not fire.");

            using (var conn = new SqliteConnection($"Data Source={dbPath}"))
            {
                conn.Open();
                using var vCmd = conn.CreateCommand(); vCmd.CommandText = "PRAGMA user_version;";
                if (Convert.ToInt32(vCmd.ExecuteScalar()) != 1) throw new Exception("Failed 002 migration did not roll back user_version to 1.");
                using var tCmd = conn.CreateCommand(); tCmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='ProjectBaselineV0';";
                if (Convert.ToInt32(tCmd.ExecuteScalar()) != 0) throw new Exception("Failed 002 migration left ProjectBaselineV0 table.");
            }

            // Now perform clean opt-in upgrade to v2 and verify full canonical history
            var v2Repo = SqliteImmutableScheduleRepository.OpenControlledV0(dbPath);
            if (v2Repo.GetBaselineV0(projectA) is not null || v2Repo.GetBaselineV0(projectB) is not null)
                throw new Exception("Legacy v1 rows were implicitly promoted to V0.");
            var ver1After = v2Repo.GetScheduleVersion(projectA, versionA)!;
            var res1After = v2Repo.GetCalculationResult(projectA, versionA, run1.RunId)!;
            if (ver1After.RequestJson != ver1Before.RequestJson || ver1After.RequestContentSha256 != ver1Before.RequestContentSha256
                || res1After.ResultJson != res1Before.ResultJson || res1After.InputHash != res1Before.InputHash || res1After.CoreOutputHash != res1Before.CoreOutputHash)
                throw new Exception("Full historical Request/Result content changed after v2 upgrade.");
            if (new SqliteSnapshotHistoryReader(dbPath).ListProjects().Count != 2)
                throw new Exception("Read-only browser failed to read upgraded v2 database.");
        });

        check("R3-06 Later draft with genuinely modified activity duration computes a new CoreOutputHash while preserving V0 and prior history byte-for-byte", () =>
        {
            string dbPath = Path.Combine(tempRoot, "r3-06-draft-duration.sqlite3");
            var repo = SqliteImmutableScheduleRepository.OpenControlledV0(dbPath);
            var wf = new ImmutableScheduleWorkflow(repo, dispatcher, registries);
            wf.CreateSyntheticProject(projectA, "V0 Draft Isolation");
            wf.RegisterControlledBaselineV0(ControlledV0Admission.CreateVerified(projectA, versionA, "V0", "mspdi:a.xml", rawSourceBytes, provJson, requestJson));
            var v0Run = wf.RunCalculation(projectA, versionA);
            var v0ResBefore = repo.GetCalculationResult(projectA, versionA, v0Run.RunId)!;

            // Create draft with modified activity duration (+3600s)
            Guid draftId = Guid.NewGuid();
            var draftNode = JsonNode.Parse(requestJson)!.AsObject();
            draftNode["scheduleVersionId"] = draftId.ToString("D");
            var firstAct = draftNode["activities"]!.AsArray()[0]!.AsObject();
            firstAct["calculationDurationSeconds"] = 57600L;
            if (firstAct["originalDuration"] is JsonObject origDur)
            {
                origDur["value"] = "2.0";
            }
            wf.CommitRequestSnapshot(projectA, draftId, "Draft-Modified-Duration", "draft:dur", draftNode.ToJsonString());
            var draftRun = wf.RunCalculation(projectA, draftId);
            var draftRes = repo.GetCalculationResult(projectA, draftId, draftRun.RunId)!;
            if (draftRun.Outcome != "Computed" || draftRes.CoreOutputHash == v0ResBefore.CoreOutputHash)
                throw new Exception("Modified draft did not produce a distinct Computed CoreOutputHash.");

            // Reopen and verify V0 bytes, Request, and prior Result are byte-for-byte unchanged
            var reopened = SqliteImmutableScheduleRepository.OpenControlledV0(dbPath);
            var v0After = reopened.GetBaselineV0(projectA)!;
            var verAfter = reopened.GetScheduleVersion(projectA, versionA)!;
            var v0ResAfter = reopened.GetCalculationResult(projectA, versionA, v0Run.RunId)!;
            if (!v0After.SourceRawBytes.AsSpan().SequenceEqual(rawSourceBytes)
                || verAfter.RequestJson != requestJson
                || v0ResAfter.ResultJson != v0ResBefore.ResultJson
                || v0ResAfter.CoreOutputHash != v0ResBefore.CoreOutputHash)
                throw new Exception("Modified draft altered V0 or prior historical calculation result.");
        });
    }
}
