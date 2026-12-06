using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using ScheduleDesk.Application.ScheduleSnapshots;
using ScheduleDesk.Persistence;
using ScheduleDesk.Persistence.Tests;

var passed = 0;
var failed = 0;
var outputDirectory = args.Length == 2 && args[0] == "--output" ? Path.GetFullPath(args[1]) : null;
if (outputDirectory is not null) Directory.CreateDirectory(outputDirectory);
var tempRoot = Path.Combine(Path.GetTempPath(), "ScheduleDesk-M0-02-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(tempRoot);
var databasePath = Path.Combine(tempRoot, "snapshot-validation.sqlite3");

void Check(string name, Action action)
{
    try { action(); passed++; Console.WriteLine($"PASS {name}"); }
    catch (Exception ex) { failed++; Console.WriteLine($"FAIL {name}: {ex.GetType().Name}: {ex.Message}"); }
}

try
{
    var cases = new[]
    {
        new Case("GD-001", "goldens-a1/GD-001/fixture.json", "goldens-a1/GD-001/expected.json", null),
        new Case("GD-044-v1", "goldens-a1/GD-044-v1/fixture.json", "goldens-a1/GD-044-v1/expected.json", null),
        new Case("GD-016b", "goldens-a2/GD-016b/fixture.json", "goldens-a2/GD-016b/expected.json", "contracts/CORE-CANONICAL-1.1.0-REGISTRY.json"),
        new Case("GD-026-2", "goldens-a2/GD-026-2/fixture.json", "goldens-a2/GD-026-2/expected.json", "contracts/CORE-CANONICAL-1.1.0-REGISTRY.json")
    };
    var requestJson = cases.ToDictionary(c => c.Id, RequestText, StringComparer.Ordinal);
    Guid projectA = Guid.Parse(JsonNode.Parse(requestJson["GD-001"])!["projectId"]!.GetValue<string>());
    Guid projectB = Guid.Parse("d2000000-0000-4000-8000-000000000002");
    var versionIds = cases.ToDictionary(c => c.Id, c => Guid.Parse(JsonNode.Parse(requestJson[c.Id])!["scheduleVersionId"]!.GetValue<string>()), StringComparer.Ordinal);
    var clock = new FixedClock(DateTimeOffset.Parse("2026-10-25T12:00:00+00:00"));
    var repository = new SqliteImmutableScheduleRepository(databasePath);
    var workflow = new ImmutableScheduleWorkflow(repository, new PublishedScheduleEngineDispatcher(),
        new FileCalculationEngineRegistryProvider(AppContext.BaseDirectory), clock);

    Check("Creates two isolated synthetic project records", () =>
    {
        workflow.CreateSyntheticProject(projectA, "Synthetic Project A");
        workflow.CreateSyntheticProject(projectB, "Synthetic Project B");
        if (repository.GetProject(projectA)?.DataOrigin != "Synthetic/Test" || repository.GetProject(projectB)?.DataOrigin != "Synthetic/Test") throw new Exception("Synthetic origin missing.");
    });
    Check("Persists all four original published Request snapshots without rewriting bytes", () =>
    {
        foreach (var c in cases)
        {
            var parsed = JsonNode.Parse(requestJson[c.Id])!.AsObject();
            var reqProject = Guid.Parse(parsed["projectId"]!.GetValue<string>());
            workflow.CommitRequestSnapshot(reqProject, versionIds[c.Id], c.Id, c.Id + ":frozen-fixture", requestJson[c.Id]);
        }
        if (repository.ListScheduleVersions(projectA).Count != 4) throw new Exception("Project A version count is not 4.");
        foreach (var c in cases)
        {
            var actual = repository.GetScheduleVersion(projectA, versionIds[c.Id]) ?? throw new Exception("Version missing: " + c.Id);
            if (actual.RequestJson != requestJson[c.Id]) throw new Exception("Raw request bytes changed for " + c.Id);
            if (actual.RequestContentSha256 != ImmutableScheduleWorkflow.ComputeRequestContentSha256(requestJson[c.Id])) throw new Exception("Request content digest mismatch.");
            if (actual.SourceSchemaVersion != JsonNode.Parse(requestJson[c.Id])!["requestSchemaVersion"]!.GetValue<string>()) throw new Exception("Source schema version mismatch.");
        }
    });
    Check("Same snapshot insertion is idempotent and conflicting overwrite is rejected", () =>
    {
        var prior = repository.GetScheduleVersion(projectA, versionIds["GD-001"])!;
        var same = workflow.CommitRequestSnapshot(projectA, prior.ScheduleVersionId, prior.Name, prior.SourceReference, prior.RequestJson);
        if (same.RequestContentSha256 != prior.RequestContentSha256 || same.CreatedAtUtc != prior.CreatedAtUtc) throw new Exception("Idempotent insert changed metadata.");
        var modified = prior.RequestJson + " ";
        Throws<SnapshotIdentityConflictException>(() => workflow.CommitRequestSnapshot(projectA, prior.ScheduleVersionId, prior.Name, prior.SourceReference, modified));
        if (repository.GetScheduleVersion(projectA, prior.ScheduleVersionId)!.RequestJson != prior.RequestJson) throw new Exception("Conflict modified the snapshot.");
    });
    Check("Request ProjectId or ScheduleVersionId mismatch is rejected before storage", () =>
    {
        var broken = JsonNode.Parse(requestJson["GD-001"])!.AsObject();
        broken["projectId"] = projectB.ToString("D");
        Throws<SnapshotIdentityConflictException>(() => workflow.CommitRequestSnapshot(projectA, versionIds["GD-001"], "bad", "bad-source", broken.ToJsonString()));
    });
    Check("SQLite foreign key prevents a version from referencing an absent project", () =>
    {
        var orphanProject = Guid.Parse("d3000000-0000-4000-8000-000000000003");
        var orphanVersion = Guid.Parse("b6000000-0000-4000-8000-000000000006");
        var req = JsonNode.Parse(requestJson["GD-001"])!.AsObject();
        req["projectId"] = orphanProject.ToString("D"); req["scheduleVersionId"] = orphanVersion.ToString("D");
        Throws<SqliteException>(() => workflow.CommitRequestSnapshot(orphanProject, orphanVersion, "Orphan", "Synthetic/Test · FK check", req.ToJsonString()));
    });

    // Close and reopen a real on-disk SQLite database before reading snapshots or invoking the engines.
    repository = new SqliteImmutableScheduleRepository(databasePath);
    workflow = new ImmutableScheduleWorkflow(repository, new PublishedScheduleEngineDispatcher(),
        new FileCalculationEngineRegistryProvider(AppContext.BaseDirectory), clock);
    Check("Database reopens from disk with stable version identities and exact Request snapshots", () =>
    {
        if (repository.ListScheduleVersions(projectA).Count != 4) throw new Exception("Reopened Project A version count changed.");
        if (repository.ListScheduleVersions(projectB).Count != 0) throw new Exception("Project B contains Project A versions.");
        foreach (var c in cases)
            if (repository.GetScheduleVersion(projectA, versionIds[c.Id])?.RequestJson != requestJson[c.Id]) throw new Exception("Reopened raw request mismatch for " + c.Id);
    });
    Check("Cross-project and cross-version lookups do not leak rows", () =>
    {
        if (repository.GetScheduleVersion(projectB, versionIds["GD-001"]) is not null) throw new Exception("Cross-project version lookup leaked.");
        if (repository.ListCalculationRuns(projectA, versionIds["GD-001"]).Count != 0) throw new Exception("Unexpected Run on fresh reopen.");
    });

    var actualRuns = new Dictionary<string, CalculationRunRecord>(StringComparer.Ordinal);
    foreach (var c in cases)
    {
        Check("Reopened snapshot invokes published engine and stores complete frozen Result " + c.Id, () =>
        {
            actualRuns[c.Id] = workflow.RunCalculation(projectA, versionIds[c.Id]);
            var run = actualRuns[c.Id];
            if (run.Outcome != "Computed") throw new Exception("Expected Computed, got " + run.Outcome);
            var stored = repository.GetCalculationResult(projectA, versionIds[c.Id], run.RunId) ?? throw new Exception("Result snapshot missing.");
            var expected = ReadJson(c.ExpectedPath);
            var expectedResult = expected["result"];
            var actualResult = JsonNode.Parse(stored.ResultJson);
            if (!JsonNode.DeepEquals(actualResult, expectedResult)) throw new Exception("Complete Result differs from Frozen Expected.");
            var expectedInput = ExpectedHash(expected, "inputHash");
            var expectedOutput = ExpectedHash(expected, "coreOutputHash");
            if (stored.InputHash != expectedInput || stored.CoreOutputHash != expectedOutput) throw new Exception("Formal Hash differs from Frozen Expected.");
            if (stored.ResultSchemaVersion != expectedResult!["resultSchemaVersion"]!.GetValue<string>() || stored.CalculationStatus != "Computed") throw new Exception("Result metadata mismatch.");
            if (repository.GetCalculationRun(projectA, versionIds[c.Id], run.RunId) is null) throw new Exception("Project/version/run trace missing.");
            WriteEvidence(c.Id, run, stored);
        });
    }

    Check("Frozen snapshot rows reject direct SQLite updates and deletes", () =>
    {
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = databasePath, ForeignKeys = true }.ToString());
        db.Open();
        using var update = db.CreateCommand(); update.CommandText = "UPDATE ScheduleVersions SET name='changed' WHERE schedule_version_id=$id;"; update.Parameters.AddWithValue("$id", versionIds["GD-001"].ToString("D").ToLowerInvariant());
        Throws<SqliteException>(() => update.ExecuteNonQuery());
        using var delete = db.CreateCommand(); delete.CommandText = "DELETE FROM CalculationResults WHERE run_id=$id;"; delete.Parameters.AddWithValue("$id", actualRuns["GD-001"].RunId.ToString("D").ToLowerInvariant());
        Throws<SqliteException>(() => delete.ExecuteNonQuery());
    });

    Check("Derived second project snapshot calculates independently without altering Frozen source", () =>
    {
        var req = JsonNode.Parse(requestJson["GD-001"])!.AsObject();
        req["projectId"] = projectB.ToString("D");
        var versionB = Guid.Parse("b2000000-0000-4000-8000-000000000002");
        req["scheduleVersionId"] = versionB.ToString("D");
        workflow.CreateSyntheticProject(projectB, "Synthetic Project B");
        string derivedJson = req.ToJsonString();
        workflow.CommitRequestSnapshot(projectB, versionB, "Derived identity check", "Synthetic/Test · derived from GD-001; identity fields only", derivedJson);
        var run = workflow.RunCalculation(projectB, versionB);
        if (run.Outcome != "Computed" || repository.ListScheduleVersions(projectB).Count != 1) throw new Exception("Project B isolated run failed.");
        var result = repository.GetCalculationResult(projectB, versionB, run.RunId) ?? throw new Exception("Project B Result missing.");
        if (JsonNode.Parse(result.ResultJson)?["projectId"]?.GetValue<string>() != projectB.ToString("D")) throw new Exception("Project B identity not in Result.");
        if (repository.ListScheduleVersions(projectA).Count != 4 || repository.ListCalculationRuns(projectA, versionIds["GD-001"]).Count != 1) throw new Exception("Project A changed during Project B run.");
    });

    Check("Normalized unsupported calculation is recorded as Blocked with a Result/Hash", () =>
    {
        var req = JsonNode.Parse(requestJson["GD-016b"])!.AsObject();
        var version = Guid.Parse("b3000000-0000-4000-8000-000000000003");
        req["scheduleVersionId"] = version.ToString("D");
        req["relationships"]![0]!["lagSeconds"] = -3600;
        string json = req.ToJsonString();
        workflow.CommitRequestSnapshot(projectA, version, "Derived Blocked input", "Synthetic/Test · derived from GD-016b; unsupported negative Lag", json);
        var run = workflow.RunCalculation(projectA, version);
        if (run.Outcome != "Blocked" || string.IsNullOrWhiteSpace(run.EngineVersion)) throw new Exception("Expected Blocked with engine provenance, got " + run.Outcome);
        var result = repository.GetCalculationResult(projectA, version, run.RunId) ?? throw new Exception("Blocked result was not persisted.");
        if (string.IsNullOrWhiteSpace(result.InputHash) || string.IsNullOrWhiteSpace(result.CoreOutputHash)) throw new Exception("Blocked formal hashes missing.");
    });

    Check("InputRejected execution is distinct and stores no formal Result or Hash", () =>
    {
        var req = JsonNode.Parse(requestJson["GD-001"])!.AsObject();
        var version = Guid.Parse("b4000000-0000-4000-8000-000000000004");
        req["scheduleVersionId"] = version.ToString("D");
        req["requestSchemaVersion"] = "UnsupportedRequest@9.9.9";
        string json = req.ToJsonString();
        workflow.CommitRequestSnapshot(projectA, version, "InputRejected test", "Synthetic/Test · unsupported schema routing test", json);
        var run = workflow.RunCalculation(projectA, version);
        if (run.Outcome != "InputRejected" || run.EngineVersion is not null || repository.GetCalculationResult(projectA, version, run.RunId) is not null) throw new Exception("InputRejected incorrectly stored a Result.");
    });

    Check("Unexpected registry failure is recorded as Failed and rethrown, never mapped to Blocked", () =>
    {
        var req = JsonNode.Parse(requestJson["GD-016b"])!.AsObject();
        var version = Guid.Parse("b5000000-0000-4000-8000-000000000005");
        req["scheduleVersionId"] = version.ToString("D");
        workflow.CommitRequestSnapshot(projectA, version, "Internal fault test", "Synthetic/Test · registry failure test", req.ToJsonString());
        var faulty = new ImmutableScheduleWorkflow(repository, new PublishedScheduleEngineDispatcher(), new ThrowingRegistryProvider(), clock);
        Throws<IOException>(() => faulty.RunCalculation(projectA, version));
        var run = repository.ListCalculationRuns(projectA, version).Single();
        if (run.Outcome != "Failed" || run.EngineVersion is not null || run.ErrorType != typeof(IOException).FullName || repository.GetCalculationResult(projectA, version, run.RunId) is not null) throw new Exception("Internal error was not preserved as Failed.");
    });

    Check("Run and Result records are project/version traceable after re-open", () =>
    {
        repository = new SqliteImmutableScheduleRepository(databasePath);
        var persisted = repository.GetCalculationRun(projectA, versionIds["GD-044-v1"], actualRuns["GD-044-v1"].RunId);
        var result = repository.GetCalculationResult(projectA, versionIds["GD-044-v1"], actualRuns["GD-044-v1"].RunId);
        if (persisted?.ProjectId != projectA || persisted.ScheduleVersionId != versionIds["GD-044-v1"] || result?.RunId != persisted.RunId) throw new Exception("Run/Result trace did not survive reopen.");
    });

    Check("Result lookup requires the exact ProjectId, ScheduleVersionId, and RunId tuple", () =>
    {
        var validRun = actualRuns["GD-001"].RunId;
        if (repository.GetCalculationResult(projectA, versionIds["GD-001"], validRun) is null) throw new Exception("Exact identity tuple was not found.");
        if (repository.GetCalculationResult(projectB, versionIds["GD-001"], validRun) is not null) throw new Exception("Cross-project Result leaked.");
        if (repository.GetCalculationResult(projectA, versionIds["GD-044-v1"], validRun) is not null) throw new Exception("Cross-version Result leaked.");
        if (repository.GetCalculationResult(projectA, versionIds["GD-001"], Guid.NewGuid()) is not null) throw new Exception("Unknown RunId returned a Result.");
        if (repository.GetCalculationResult(projectB, versionIds["GD-001"], actualRuns["GD-026-2"].RunId) is not null) throw new Exception("Mismatched Project/Version/Run tuple returned a Result.");
    });

    Check("Read-only browser scopes projects, versions, runs, and Results in SQLite", () =>
    {
        var readerFactory = new SqliteSnapshotHistoryReaderFactory();
        var reader = readerFactory.OpenExistingReadOnly(databasePath);
        var beforeInfo = new FileInfo(databasePath);
        long beforeLength = beforeInfo.Length; DateTime beforeWriteUtc = beforeInfo.LastWriteTimeUtc;
        File.SetAttributes(databasePath, File.GetAttributes(databasePath) | FileAttributes.ReadOnly);
        try
        {
        var projects = reader.ListProjects();
        if (projects.Count != 2 || projects.Any(p => p.DataOrigin != "Synthetic/Test")) throw new Exception("Project list is not Synthetic/Test scoped.");
        if (reader.ListVersions(projectA).Count != 7 || reader.ListVersions(projectB).Count != 1) throw new Exception("Version list crossed project scope.");
        var aRuns = reader.ListRuns(projectA, versionIds["GD-001"]);
        if (aRuns.Count != 1 || aRuns[0].Outcome != "Computed" || string.IsNullOrWhiteSpace(aRuns[0].CoreOutputHash)) throw new Exception("Computed run metadata missing.");
        var detail = reader.ReadRun(projectA, versionIds["GD-001"], actualRuns["GD-001"].RunId);
        if (detail?.ResultJson is null || detail.Run.ProjectId != projectA || detail.Run.ScheduleVersionId != versionIds["GD-001"] || detail.IntegrityWarning is not null) throw new Exception("Scoped persisted Result detail invalid.");
        if (reader.ListRuns(projectB, versionIds["GD-001"]).Count != 0 || reader.ReadRun(projectB, versionIds["GD-001"], actualRuns["GD-001"].RunId) is not null) throw new Exception("Browser leaked cross-project history.");
        if (reader.ReadRun(projectA, versionIds["GD-044-v1"], actualRuns["GD-001"].RunId) is not null) throw new Exception("Browser leaked cross-version Result.");
        var rejectedVersion = Guid.Parse("b4000000-0000-4000-8000-000000000004");
        var rejectedRun = reader.ListRuns(projectA, rejectedVersion).Single();
        var rejectedDetail = reader.ReadRun(projectA, rejectedVersion, rejectedRun.RunId);
        if (rejectedRun.Outcome != "InputRejected" || rejectedDetail is null || rejectedDetail.ResultJson is not null || rejectedDetail.IntegrityWarning is not null) throw new Exception("InputRejected record fabricated or leaked a Result.");
        }
        finally { File.SetAttributes(databasePath, File.GetAttributes(databasePath) & ~FileAttributes.ReadOnly); }
        var afterInfo = new FileInfo(databasePath);
        if (beforeLength != afterInfo.Length || beforeWriteUtc != afterInfo.LastWriteTimeUtc) throw new Exception("Read-only browser changed the selected database file metadata.");
    });

    Check("Missing database selection is rejected without creating a file", () =>
    {
        var missing = Path.Combine(tempRoot, "must-not-be-created.sqlite3");
        Throws<FileNotFoundException>(() => new SqliteSnapshotHistoryReader(missing).ListProjects());
        if (File.Exists(missing)) throw new Exception("Read-only file selection created a database.");
    });

    Check("Empty SQLite file is safely reported as an empty database", () =>
    {
        var empty = Path.Combine(tempRoot, "empty.sqlite3");
        using (var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = empty, Pooling = false }.ToString())) db.Open();
        if (new SqliteSnapshotHistoryReader(empty).ListProjects().Count != 0) throw new Exception("Empty database should have no projects.");
    });

    Check("Unsupported schema is rejected without database migration", () =>
    {
        var future = Path.Combine(tempRoot, "future-schema.sqlite3");
        using (var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = future, Pooling = false }.ToString()))
        {
            db.Open(); using var cmd = db.CreateCommand(); cmd.CommandText = "PRAGMA user_version=99;"; cmd.ExecuteNonQuery();
        }
        var beforeInfo = new FileInfo(future); long beforeLength = beforeInfo.Length; DateTime beforeWriteUtc = beforeInfo.LastWriteTimeUtc;
        Throws<InvalidDataException>(() => new SqliteSnapshotHistoryReader(future).ListProjects());
        var afterInfo = new FileInfo(future);
        if (beforeLength != afterInfo.Length || beforeWriteUtc != afterInfo.LastWriteTimeUtc) throw new Exception("Unsupported database was modified.");
    });

    Check("Corrupt SQLite file is surfaced as a read failure", () =>
    {
        var corrupt = Path.Combine(tempRoot, "corrupt.sqlite3"); File.WriteAllText(corrupt, "not a sqlite database");
        Throws<SqliteException>(() => new SqliteSnapshotHistoryReader(corrupt).ListProjects());
    });

    ControlledBaselineV0Tests.Run(Check, tempRoot, requestJson["GD-001"], new PublishedScheduleEngineDispatcher());
    P2BActualsF1Tests.Run(Check, tempRoot, requestJson["GD-001"]);

    Console.WriteLine($"PERSISTENCE_INTEGRATION: {passed} passed, {failed} failed; database={databasePath}");
    if (outputDirectory is not null)
        File.WriteAllText(Path.Combine(outputDirectory, "persistence-summary.json"), JsonSerializer.Serialize(new { passed, failed, databasePath, runs = actualRuns.ToDictionary(x => x.Key, x => new { runId = x.Value.RunId, x.Value.Outcome, result = repository.GetCalculationResult(projectA, versionIds[x.Key], x.Value.RunId) }) }, new JsonSerializerOptions { WriteIndented = true }));
    return failed == 0 ? 0 : 1;
}
finally
{
    SqliteConnection.ClearAllPools();
    if (Directory.Exists(tempRoot))
    {
        for (int attempt = 0; attempt < 5; attempt++)
        {
            try { Directory.Delete(tempRoot, recursive: true); break; }
            catch (IOException) when (attempt < 4) { Thread.Sleep(100); }
        }
    }
}

JsonObject ReadJson(string relative) => JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, relative)))!.AsObject();
string RequestText(Case item)
{
    using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, item.FixturePath)));
    return document.RootElement.GetProperty("request").GetRawText();
}
string ExpectedHash(JsonObject expected, string key) => expected["hashes"]?[key]?.GetValue<string>() ?? expected["integrity"]?[key]?.GetValue<string>() ?? throw new Exception("Expected hash missing: " + key);
void WriteEvidence(string caseId, CalculationRunRecord run, CalculationResultRecord result)
{
    if (outputDirectory is null) return;
    File.WriteAllText(Path.Combine(outputDirectory, caseId + ".persisted-result.json"), JsonSerializer.Serialize(new { caseId, run, result = JsonNode.Parse(result.ResultJson) }, new JsonSerializerOptions { WriteIndented = true }));
}
void Throws<T>(Action action) where T : Exception
{
    try { action(); }
    catch (T) { return; }
    throw new Exception($"Expected {typeof(T).Name}.");
}

sealed record Case(string Id, string FixturePath, string ExpectedPath, string? RegistryPath);
sealed class FixedClock(DateTimeOffset instant) : IUtcClock { public DateTimeOffset UtcNow => instant; }
sealed class ThrowingRegistryProvider : ICalculationEngineRegistryProvider { public string? ReadRegistryJson(string schema) => throw new IOException("Simulated registry read failure."); }
