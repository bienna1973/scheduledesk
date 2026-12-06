using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using ScheduleDesk.Application.Mspdi;
using ScheduleDesk.Application.ScheduleSnapshots;
using ScheduleDesk.Persistence;

bool commit = args is ["commit-synthetic", _, _, _, _, _, "Synthetic/Test"];
bool registerV0 = args is ["register-synthetic-v0", _, _, _, _, _, _, "Synthetic/Test"];
bool registerPlantV0 = args is ["register-synthetic-v0-plant", _, _, _, _, _, _, "Synthetic/Test"];
bool emitPlantReview = args is ["emit-synthetic-plant-review", _, _, _, "Synthetic/Test"];
if (!commit && !registerV0 && !registerPlantV0 && !emitPlantReview && args.Length != 4)
{
    Console.Error.WriteLine("Usage: <xml> <config.json> <review.json> <options.json> | commit-synthetic ... | register-synthetic-v0 ... | register-synthetic-v0-plant ... | emit-synthetic-plant-review <xml> <config.json> <out-review.json> Synthetic/Test");
    return 64;
}

using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cancellation.Cancel();
};

var jsonOptions = MspdiReviewGate.JsonOptions;
try
{
    if (emitPlantReview)
    {
        var cfg = ReadBounded(args[2], 4096);
        var plantLimits = new MspdiPreflightOptions(MaxFileBytes: 4 * 1024 * 1024, MaxXmlCharacters: 4 * 1024 * 1024, MaxNodes: 500_000, MaxAttributes: 500_000, MaxValueCharacters: 4 * 1024 * 1024);
        var pv = await MspdiPlanPreview.OpenAsync(args[1], cfg, cancellation.Token, plantLimits, allowShiftCalendar: true);
        var eval = pv.Evaluate(null);
        if (eval.Issues.Count > 0 || eval.ReviewCandidates.Count == 0)
        {
            Console.Error.WriteLine(JsonSerializer.Serialize(new { outcome = "PendingReviewBlocked", eval.Binding, eval.Issues }, jsonOptions));
            return 2;
        }
        var previewPlan = pv.ReadOnlyPreview ?? throw new InvalidDataException("ReadOnlyPreview is unavailable.");
        var cal = previewPlan.Calendar;
        var detailedCandidates = eval.ReviewCandidates.Select(c =>
        {
            string ruleId = c.Mapping;
            string sourceValue = "";
            string canonicalValue = "";
            string reason = "";
            if (c.Mapping == "SourceProjectName")
            {
                sourceValue = previewPlan.Name;
                canonicalValue = previewPlan.Name;
                reason = "Explicitly reviewed synthetic project name.";
            }
            else if (c.Mapping == "SourceSaveVersion")
            {
                sourceValue = previewPlan.SaveVersion;
                canonicalValue = previewPlan.SaveVersion;
                reason = "Reviewed MSPDI SaveVersion 14.";
            }
            else if (c.Mapping == "ExplicitShiftCalendarAndFiniteFixedOffsetCoverage")
            {
                sourceValue = $"{cal.Name} (UID={cal.Uid}, 7d: {string.Join(", ", (cal.DailyShifts ?? []).Select(s => $"{TimeSpan.FromSeconds(s.StartSecond):hh\\:mm}-{TimeSpan.FromSeconds(s.EndSecond):hh\\:mm}"))})";
                canonicalValue = $"{cal.Kind} ({cal.FixedOffset}, {cal.CoverageStart}..{cal.CoverageEnd})";
                reason = "7-day working-times shift calendar with +08:00 offset and zero exceptions.";
            }
            else if (c.Mapping == "ProjectCalendarReference")
            {
                sourceValue = cal.Uid.ToString();
                canonicalValue = cal.Kind;
                reason = "Project CalendarUID matches defined shift calendar.";
            }
            else if (c.Mapping == "LocalFSZeroLag")
            {
                var parts = c.DecisionKey.Split('@')[0].Split(':')[1].Split("->");
                sourceValue = $"Predecessor={parts[0]}, Successor={parts[1]}, Type=1, LinkLag=0, LagFormat=7, CrossProject=0";
                canonicalValue = $"FS0({parts[0]}->{parts[1]})";
                reason = "Local leaf FS+0 relationship under synthetic plant LagFormat=7 profile.";
            }
            else if (c.Source.Path.Contains("/Tasks/Task["))
            {
                var act = previewPlan.Activities.FirstOrDefault(a =>
                    a.UidSource.Path == c.Source.Path || a.NameSource.Path == c.Source.Path ||
                    a.CalendarSource.Path == c.Source.Path || a.DurationSource.Path == c.Source.Path ||
                    a.RecordedStart.Source.Path == c.Source.Path || a.RecordedFinish.Source.Path == c.Source.Path);
                if (act is not null)
                {
                    if (c.Mapping == "LocalLeafSourceUid") { sourceValue = act.SourceUid.ToString(); canonicalValue = act.SourceUid.ToString(); reason = "Unique positive leaf activity UID."; }
                    else if (c.Mapping == "SourceActivityName") { sourceValue = act.Name; canonicalValue = act.Name; reason = "Non-empty leaf activity name."; }
                    else if (c.Mapping == "ActivityCalendarReference") { sourceValue = act.CalendarUid.ToString(); canonicalValue = cal.Kind; reason = "Activity references sole configured calendar UID 17."; }
                    else if (c.Mapping == "ExactDurationSeconds") { sourceValue = act.DurationSourceValue; canonicalValue = $"{act.DurationSeconds}s"; reason = "Exact whole-second duration."; }
                    else if (c.Mapping == "RecordedStart") { sourceValue = act.RecordedStart.SourceValue; canonicalValue = act.RecordedStart.Utc; reason = "Start within coverage (+08:00 -> UTC)."; }
                    else if (c.Mapping == "RecordedFinish") { sourceValue = act.RecordedFinish.SourceValue; canonicalValue = act.RecordedFinish.Utc; reason = "Finish follows start within coverage (+08:00 -> UTC)."; }
                }
            }
            return new
            {
                c.DecisionKey,
                ruleId,
                c.Mapping,
                c.Source,
                sourceValue,
                canonicalValue,
                reason
            };
        }).ToArray();

        var pending = new
        {
            outcome = "PendingReviewGenerated",
            status = "PENDING_INDEPENDENT_CONFIRMATION",
            profile = "Synthetic/Test-Plant-Shift-7D",
            reviewChallenge = eval.ReviewChallenge,
            binding = eval.Binding,
            calendar = new
            {
                cal.Uid,
                cal.Name,
                cal.Kind,
                cal.FixedOffset,
                cal.CoverageStart,
                cal.CoverageEnd,
                dailyShifts = (cal.DailyShifts ?? []).Select(s => new { startSecond = s.StartSecond, endSecond = s.EndSecond, label = $"{TimeSpan.FromSeconds(s.StartSecond):hh\\:mm}-{TimeSpan.FromSeconds(s.EndSecond):hh\\:mm}" }),
                exceptionsCount = 0,
                referencedByActivities = previewPlan.Activities.Count,
                sourceSha256 = eval.Binding.Relationships.SourceSha256
            },
            candidateCount = detailedCandidates.Length,
            candidates = detailedCandidates
        };
        File.WriteAllText(args[3], JsonSerializer.Serialize(pending, jsonOptions), new UTF8Encoding(false));
        Console.WriteLine(JsonSerializer.Serialize(new { outcome = "PendingReviewGenerated", decisions = detailedCandidates.Length, sourceSha256 = eval.Binding.Relationships.SourceSha256, reviewChallenge = eval.ReviewChallenge, calendarKind = cal.Kind, referencedByActivities = previewPlan.Activities.Count }, jsonOptions));
        return 0;
    }

    int offset = (commit || registerV0 || registerPlantV0) ? 1 : 0;
    if ((args[0] == "commit-synthetic" && !commit) || (args[0] == "register-synthetic-v0" && !registerV0) || (args[0] == "register-synthetic-v0-plant" && !registerPlantV0))
        throw new InvalidDataException("Explicit Synthetic/Test confirmation and target path are required.");

    bool isV0 = registerV0 || registerPlantV0;
    byte[]? rawXmlBytes = null;
    string? sourceOriginSha256 = null;
    if (isV0)
    {
        rawXmlBytes = ReadBoundedFile(args[offset], ".xml", 64 * 1024 * 1024);
        if (rawXmlBytes.Length == 0)
            throw new InvalidDataException("Source XML file must be non-empty.");
        sourceOriginSha256 = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(rawXmlBytes));
    }
    var config = ReadBounded(args[offset + 1], 4096);
    var reviewBytes = ReadBounded(args[offset + 2], 64 * 1024 * 1024);
    var optionsBytes = ReadBounded(args[offset + 3], 4096);
    var review = JsonSerializer.Deserialize<MspdiPlanReview>(reviewBytes, jsonOptions)
        ?? throw new JsonException("Expected a plan review record.");
    var options = JsonSerializer.Deserialize<PilotOptions>(optionsBytes, jsonOptions)
        ?? throw new JsonException("Expected pilot options.");

    MspdiPreflightOptions? limits = registerPlantV0 ? new MspdiPreflightOptions(MaxFileBytes: 4 * 1024 * 1024, MaxXmlCharacters: 4 * 1024 * 1024, MaxNodes: 500_000, MaxAttributes: 500_000, MaxValueCharacters: 4 * 1024 * 1024) : null;
    var preview = await MspdiPlanPreview.OpenAsync(args[offset], config, cancellation.Token, limits, allowShiftCalendar: registerPlantV0);
    var evaluation = preview.Evaluate(review);
    if (!evaluation.PlanPreviewReady || evaluation.Plan is null)
    {
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            outcome = "ReviewRejected", dataOrigin = PilotRequest.DataOrigin, production = false,
            evaluation.Binding, evaluation.Issues, evaluation.ReviewErrors
        }, jsonOptions));
        return 2;
    }

    var registryPath = Path.Combine(AppContext.BaseDirectory, "contracts", "CORE-CANONICAL-1.1.0-REGISTRY.json");
    var registry = ReadBounded(registryPath, 1024 * 1024);
    string registryHash = PilotRequest.Hash(registry);
    if (registryHash != "14d7c611d2e02a719fd728f0951f721ed635578558beeafe69dc3f0f509d851e")
        throw new InvalidDataException("The bundled frozen A2 registry does not match the pilot baseline.");

    var input = PilotRequest.Create(evaluation.Plan, evaluation.Binding, review.ReviewerLabel, options,
        PilotRequest.Hash(reviewBytes), PilotRequest.Hash(optionsBytes), registryHash);
    if (isV0)
    {
        string bindingSha = "sha256:" + input.Binding.Digests.XmlSha256;
        if (!string.Equals(bindingSha, sourceOriginSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Admitted raw XML buffer digest does not match reviewed binding digest.");
        var identity = ImmutableScheduleWorkflow.ReadRequestIdentity(input.RequestJson);
        string provenanceJson = JsonSerializer.Serialize(new
        {
            converter = registerPlantV0 ? "ScheduleDesk.MspdiPilot.Cli/03-05-plant-shift" : "ScheduleDesk.MspdiPilot.Cli/03-05-deterministic",
            sourceOriginSha256,
            configSha256 = "sha256:" + PilotRequest.Hash(config),
            reviewSha256 = "sha256:" + PilotRequest.Hash(reviewBytes),
            optionsSha256 = "sha256:" + PilotRequest.Hash(optionsBytes),
            registrySha256 = "sha256:" + registryHash
        });
        string expectedReqSha = ImmutableScheduleWorkflow.ComputeRequestContentSha256(input.RequestJson);
        string dbPath = ValidateIsolatedV0DbPath(args[5], args[6], identity.ProjectId, identity.ScheduleVersionId,
            sourceOriginSha256!, expectedReqSha, provenanceJson);
        var admission = ControlledV0Admission.CreateVerified(identity.ProjectId, identity.ScheduleVersionId,
            registerPlantV0 ? "Plant-Controlled-V0" : "Controlled-V0", $"mspdi:{Path.GetFileName(args[offset])}", rawXmlBytes!, provenanceJson, input.RequestJson);
        var regRepo = SqliteImmutableScheduleRepository.OpenP2BActualsF1(dbPath);
        var regWorkflow = new ImmutableScheduleWorkflow(regRepo, new PublishedScheduleEngineDispatcher(),
            new FrozenPilotRegistry(Encoding.UTF8.GetString(registry)));
        regWorkflow.CreateSyntheticProject(identity.ProjectId, registerPlantV0 ? "Synthetic-Industrial-Plant-400D" : "Synthetic-MSPDI-V0");
        var registered = regWorkflow.RegisterControlledBaselineV0(admission);

        var verifyRepo = SqliteImmutableScheduleRepository.OpenP2BActualsF1(dbPath);
        var verifyWorkflow = new ImmutableScheduleWorkflow(verifyRepo, new PublishedScheduleEngineDispatcher(),
            new FrozenPilotRegistry(Encoding.UTF8.GetString(registry)));
        var reopened = verifyWorkflow.GetControlledBaselineV0(identity.ProjectId)
            ?? throw new InvalidDataException("Registered V0 could not be read back after reopen.");
        string readbackRawSha = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(reopened.SourceRawBytes));
        if (readbackRawSha != sourceOriginSha256 || !reopened.SourceRawBytes.AsSpan().SequenceEqual(rawXmlBytes!))
            throw new InvalidDataException("Readback source bytes do not match original raw XML bytes.");
        var ver = verifyRepo.GetScheduleVersion(identity.ProjectId, identity.ScheduleVersionId)
            ?? throw new InvalidDataException("Registered ScheduleVersion could not be read back.");
        string readbackRequestSha = ImmutableScheduleWorkflow.ComputeRequestContentSha256(ver.RequestJson);
        if (readbackRequestSha != ver.RequestContentSha256)
            throw new InvalidDataException("Readback Request digest mismatch.");
        var run = verifyWorkflow.RunCalculation(identity.ProjectId, identity.ScheduleVersionId);
        var calcResult = verifyRepo.GetCalculationResult(identity.ProjectId, identity.ScheduleVersionId, run.RunId);
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            outcome = run.Outcome,
            mode = registerPlantV0 ? "register-synthetic-v0-plant" : "register-synthetic-v0",
            dataOrigin = PilotRequest.DataOrigin,
            production = false,
            projectId = identity.ProjectId,
            scheduleVersionId = identity.ScheduleVersionId,
            sourceOriginSha256 = registered.SourceOriginSha256,
            readbackRawSha256 = readbackRawSha,
            requestContentSha256 = ver.RequestContentSha256,
            readbackRequestSha256 = readbackRequestSha,
            inputHash = calcResult?.InputHash,
            coreOutputHash = calcResult?.CoreOutputHash,
            provenance = JsonSerializer.Deserialize<JsonElement>(reopened.ProvenanceJson)
        }, jsonOptions));
        return run.Outcome == "Computed" ? 0 : 2;
    }
    var snapshots = new PilotSnapshots(new(), new FrozenPilotRegistry(Encoding.UTF8.GetString(registry)));
    var report = commit
        ? snapshots.Commit(input, args[5], cancellation.Token)
        : snapshots.Verify(input, cancellation.Token);
    Console.WriteLine(JsonSerializer.Serialize(report, jsonOptions));
    return report.Outcome == "Computed" ? 0 : 2;
}
catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
{
    Console.Error.WriteLine("Pilot cancelled before publication.");
    return 130;
}
catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
    or MspdiPreflightException or SqliteException or ArgumentException or InvalidDataException)
{
    Console.Error.WriteLine("Pilot rejected: " + ex.Message);
    return 3;
}

static byte[] ReadBounded(string path, int limit) => ReadBoundedFile(path, ".json", limit);

static byte[] ReadBoundedFile(string path, string expectedExt, int limit)
{
    if (!Path.GetExtension(path).Equals(expectedExt, StringComparison.OrdinalIgnoreCase))
        throw new InvalidDataException($"The pilot expects a {expectedExt} file at this argument.");
    using var file = File.OpenRead(path);
    if (file.Length > limit)
        throw new IOException("Input exceeds the pilot file-size limit.");
    var bytes = new byte[(int)file.Length];
    file.ReadExactly(bytes);
    return bytes;
}

static string ValidateIsolatedV0DbPath(string rootArg, string fileNameArg, Guid expectedProjectId, Guid expectedVersionId,
    string expectedSourceOriginSha, string expectedRequestContentSha, string expectedProvenanceJson)
{
    if (string.IsNullOrWhiteSpace(rootArg) || rootArg.StartsWith(@"\\", StringComparison.Ordinal))
        throw new InvalidDataException("Isolated test root must be a local fixed-volume directory, not a UNC or device path.");
    string rootFull = Path.GetFullPath(rootArg);
    if (!Directory.Exists(rootFull))
        throw new InvalidDataException("Isolated test root directory must already exist.");
    var current = new DirectoryInfo(rootFull);
    while (current is not null)
    {
        if ((current.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException($"Isolated test root ancestry contains a reparse point: {current.FullName}");
        current = current.Parent;
    }
    var drive = new DriveInfo(Path.GetPathRoot(rootFull)!);
    if (drive.DriveType != DriveType.Fixed)
        throw new InvalidDataException("Isolated test root must reside on a fixed local volume.");
    if (string.IsNullOrWhiteSpace(fileNameArg) || Path.GetFileName(fileNameArg) != fileNameArg
        || !fileNameArg.EndsWith(".sqlite3", StringComparison.OrdinalIgnoreCase) || fileNameArg.Contains(".."))
        throw new InvalidDataException("Database filename must be a simple .sqlite3 filename without path segments.");
    string dbFull = Path.GetFullPath(Path.Combine(rootFull, fileNameArg));
    if (!dbFull.StartsWith(rootFull.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        throw new InvalidDataException("Database path escapes the isolated test root.");
    if (File.Exists(dbFull))
    {
        if ((File.GetAttributes(dbFull) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Existing database path must not be a reparse point.");
        using var conn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = dbFull, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        conn.Open();
        using var verCmd = conn.CreateCommand();
        verCmd.CommandText = "PRAGMA user_version;";
        int ver = Convert.ToInt32(verCmd.ExecuteScalar());
        if (ver is not (2 or 3))
            throw new InvalidDataException($"Existing database at target has unsupported schema version {ver}; refusing to open or migrate unrecognized database.");
        using var tblCmd = conn.CreateCommand();
        tblCmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='ProjectBaselineV0';";
        if (Convert.ToInt32(tblCmd.ExecuteScalar()) != 1)
            throw new InvalidDataException("Existing database is not a recognized controlled-V0 test database.");
        using var nonSynCmd = conn.CreateCommand();
        nonSynCmd.CommandText = "SELECT COUNT(*) FROM Projects WHERE data_origin <> 'Synthetic/Test';";
        if (Convert.ToInt32(nonSynCmd.ExecuteScalar()) > 0)
            throw new InvalidDataException("Existing database contains non-Synthetic/Test projects; refusing write.");
        using var totalCmd = conn.CreateCommand();
        totalCmd.CommandText = "SELECT COUNT(*) FROM ProjectBaselineV0;";
        int totalV0 = Convert.ToInt32(totalCmd.ExecuteScalar());
        if (totalV0 == 0)
            throw new InvalidDataException("Existing v2/v3 database has no positive V0 ownership record (empty database refused).");
        using var matchCmd = conn.CreateCommand();
        matchCmd.CommandText = """
            SELECT COUNT(*)
            FROM ProjectBaselineV0 v0
            JOIN ScheduleVersions sv ON sv.project_id = v0.project_id AND sv.schedule_version_id = v0.schedule_version_id
            WHERE v0.project_id = $pid
              AND v0.schedule_version_id = $vid
              AND v0.source_origin_sha256 = $srcSha
              AND v0.provenance_json = $prov
              AND sv.request_content_sha256 = $reqSha;
            """;
        matchCmd.Parameters.AddWithValue("$pid", expectedProjectId.ToString("D").ToLowerInvariant());
        matchCmd.Parameters.AddWithValue("$vid", expectedVersionId.ToString("D").ToLowerInvariant());
        matchCmd.Parameters.AddWithValue("$srcSha", expectedSourceOriginSha);
        matchCmd.Parameters.AddWithValue("$prov", expectedProvenanceJson);
        matchCmd.Parameters.AddWithValue("$reqSha", expectedRequestContentSha);
        if (totalV0 != 1 || Convert.ToInt32(matchCmd.ExecuteScalar()) != 1)
            throw new InvalidDataException("Existing controlled-V0 database does not positively match the expected project/version/source/request/provenance identity; refusing write.");
    }
    return dbFull;
}

internal sealed class FrozenPilotRegistry(string json) : ICalculationEngineRegistryProvider
{
    public string ReadRegistryJson(string requestSchemaVersion) => requestSchemaVersion == PilotRequest.Schema
        ? json : throw new InvalidDataException("The pilot uses the frozen A2 Request only.");
}
