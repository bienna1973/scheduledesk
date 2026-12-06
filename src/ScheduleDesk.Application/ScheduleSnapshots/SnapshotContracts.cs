namespace ScheduleDesk.Application.ScheduleSnapshots;

/// <summary>All records created by this first storage slice are explicitly synthetic test data.</summary>
public sealed record ProjectRecord(Guid ProjectId, string Name, string DataOrigin, DateTimeOffset CreatedAtUtc);

/// <summary>An inserted schedule version is committed and immutable from its first persisted state.</summary>
public sealed record ScheduleVersionRecord(
    Guid ProjectId,
    Guid ScheduleVersionId,
    string Name,
    string SourceSchemaVersion,
    string SourceReference,
    string RequestJson,
    string RequestContentSha256,
    DateTimeOffset CreatedAtUtc);

/// <summary>Controlled business V0 registration binding raw source bytes and provenance to an immutable ScheduleVersion.</summary>
public sealed record BaselineV0Record(
    Guid ProjectId,
    Guid ScheduleVersionId,
    string SourceOriginSha256,
    string SourceReference,
    byte[] SourceRawBytes,
    string ProvenanceJson,
    DateTimeOffset RegisteredAtUtc);

/// <summary>Provisional daily E1 fact before review/approval into an immutable F1 weekly snapshot.</summary>
public sealed record PendingE1FactRecord(
    Guid FactId,
    Guid ProjectId,
    Guid V0ScheduleVersionId,
    string TaskId,
    string FactState,
    string ActivityStatus,
    DateTimeOffset? ActualStartUtc,
    DateTimeOffset? ActualFinishUtc,
    long RemainingDurationSeconds,
    bool PartialHandoverFlag,
    DateTimeOffset ObservedAtUtc,
    DateTimeOffset ReportedAtUtc,
    string? ConfirmedBy,
    DateTimeOffset? ConfirmedAtUtc,
    string? RejectionReason);

/// <summary>Approved immutable F1 weekly forecast snapshot bound to V0 and confirmed facts.</summary>
public sealed record F1WeeklySnapshotRecord(
    Guid F1SnapshotId,
    Guid ProjectId,
    Guid V0ScheduleVersionId,
    int CycleNumber,
    int RevisionNumber,
    DateTimeOffset CutoffUtc,
    DateTimeOffset DataDateUtc,
    string TimeZoneId,
    int UtcOffsetMinutes,
    string ApprovedBy,
    DateTimeOffset ApprovedAtUtc,
    string ConfirmedFactIdsJson,
    string CanonicalInputJson,
    string InputOverlaySha256,
    string ResultJson,
    string CoreOutputHash,
    Guid? PriorF1SnapshotId);

/// <summary>Application-owned verified F1 admission product; prevents raw caller-constructed snapshot writes.</summary>
public sealed class F1SnapshotAdmission
{
    public F1WeeklySnapshotRecord Snapshot { get; }

    private F1SnapshotAdmission(F1WeeklySnapshotRecord snapshot) => Snapshot = snapshot;

    internal static F1SnapshotAdmission CreateVerified(F1WeeklySnapshotRecord snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return new F1SnapshotAdmission(snapshot);
    }
}

/// <summary>Application-owned verified V0 admission product. Freezes immutable byte copy and validates digest/provenance/identity before any persistence.</summary>
public sealed class ControlledV0Admission
{
    private readonly byte[] frozenSourceRawBytes;

    public Guid ProjectId { get; }
    public Guid ScheduleVersionId { get; }
    public string VersionName { get; }
    public string SourceSchemaVersion { get; }
    public string SourceReference { get; }
    public ReadOnlyMemory<byte> FrozenSourceRawBytes => new([.. frozenSourceRawBytes]);
    public string SourceOriginSha256 { get; }
    public string ProvenanceJson { get; }
    public string RequestJson { get; }

    private ControlledV0Admission(Guid projectId, Guid scheduleVersionId, string versionName, string sourceSchemaVersion,
        string sourceReference, byte[] frozenSourceRawBytes, string sourceOriginSha256, string provenanceJson, string requestJson)
    {
        ProjectId = projectId;
        ScheduleVersionId = scheduleVersionId;
        VersionName = versionName;
        SourceSchemaVersion = sourceSchemaVersion;
        SourceReference = sourceReference;
        this.frozenSourceRawBytes = frozenSourceRawBytes;
        SourceOriginSha256 = sourceOriginSha256;
        ProvenanceJson = provenanceJson;
        RequestJson = requestJson;
    }

    internal static ControlledV0Admission CreateVerified(Guid projectId, Guid scheduleVersionId, string versionName,
        string sourceReference, byte[] sourceRawBytes, string provenanceJson, string requestJson)
    {
        if (sourceRawBytes is null || sourceRawBytes.Length == 0)
            throw new ArgumentException("Source raw bytes must be non-empty.", nameof(sourceRawBytes));
        ArgumentException.ThrowIfNullOrWhiteSpace(versionName);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceReference);
        ArgumentException.ThrowIfNullOrWhiteSpace(provenanceJson);
        byte[] frozenCopy = [.. sourceRawBytes];
        string computedOriginSha = "sha256:" + Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(frozenCopy));
        System.Text.Json.Nodes.JsonObject provObj;
        try { provObj = System.Text.Json.Nodes.JsonNode.Parse(provenanceJson)?.AsObject() ?? throw new InvalidDataException("Provenance must be a JSON object."); }
        catch (System.Text.Json.JsonException ex) { throw new InvalidDataException("Provenance JSON is invalid.", ex); }
        string? provOriginSha = provObj["sourceOriginSha256"]?.GetValue<string>();
        if (!string.Equals(provOriginSha, computedOriginSha, StringComparison.Ordinal))
            throw new SnapshotIdentityConflictException("Provenance sourceOriginSha256 does not match the admitted source raw bytes.");
        string? converter = provObj["converter"]?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(converter))
            throw new SnapshotIdentityConflictException("Provenance must declare a non-empty trusted converter identity.");
        var identity = ImmutableScheduleWorkflow.ReadRequestIdentity(requestJson);
        if (identity.ProjectId != projectId || identity.ScheduleVersionId != scheduleVersionId)
            throw new SnapshotIdentityConflictException("Request ProjectId/ScheduleVersionId do not match the requested V0 identity.");
        return new ControlledV0Admission(projectId, scheduleVersionId, versionName.Trim(), identity.SchemaVersion,
            sourceReference, frozenCopy, computedOriginSha, provenanceJson, requestJson);
    }
}

public sealed record CalculationRunRecord(
    Guid RunId,
    Guid ProjectId,
    Guid ScheduleVersionId,
    string Outcome,
    string? EngineVersion,
    DateTimeOffset StartedAtUtc,
    DateTimeOffset CompletedAtUtc,
    string? ErrorType,
    string? ErrorMessage);

/// <summary>Immutable engine output snapshot; only Computed and Blocked outcomes have one.</summary>
public sealed record CalculationResultRecord(
    Guid RunId,
    string ResultSchemaVersion,
    string CalculationStatus,
    string InputHash,
    string CoreOutputHash,
    string ResultJson,
    DateTimeOffset CreatedAtUtc);

public sealed record SnapshotBrowserProject(Guid ProjectId, string Name, string DataOrigin, DateTimeOffset CreatedAtUtc);
public sealed record SnapshotBrowserVersion(Guid ProjectId, Guid ScheduleVersionId, string Name, string SourceSchemaVersion,
    string SourceReference, string RequestContentSha256, DateTimeOffset CreatedAtUtc);
public sealed record SnapshotBrowserRun(Guid ProjectId, Guid ScheduleVersionId, Guid RunId, string Outcome,
    string? EngineVersion, DateTimeOffset StartedAtUtc, DateTimeOffset CompletedAtUtc, string? ErrorType,
    string? ErrorMessage, string? ResultSchemaVersion, string? ResultStatus, string? InputHash, string? CoreOutputHash,
    DateTimeOffset? ResultCreatedAtUtc);
public sealed record SnapshotBrowserRunDetail(SnapshotBrowserRun Run, string? ResultJson, string? DiagnosticSummary,
    string? IntegrityWarning);

/// <summary>Read-only snapshot history contract. Implementations must never create or migrate the selected file.</summary>
public interface ISnapshotHistoryReader
{
    IReadOnlyList<SnapshotBrowserProject> ListProjects();
    IReadOnlyList<SnapshotBrowserVersion> ListVersions(Guid projectId);
    IReadOnlyList<SnapshotBrowserRun> ListRuns(Guid projectId, Guid scheduleVersionId);
    SnapshotBrowserRunDetail? ReadRun(Guid projectId, Guid scheduleVersionId, Guid runId);
    IReadOnlyList<F1WeeklySnapshotRecord> ListF1Snapshots(Guid projectId);
}

public interface ISnapshotHistoryReaderFactory
{
    ISnapshotHistoryReader OpenExistingReadOnly(string databasePath);
}

public interface IImmutableScheduleRepository
{
    ProjectRecord CreateProject(ProjectRecord project);
    ProjectRecord? GetProject(Guid projectId);
    ScheduleVersionRecord CommitScheduleVersion(Guid projectId, Guid scheduleVersionId, string name,
        string sourceSchemaVersion, string sourceReference, string requestJson, DateTimeOffset createdAtUtc);
    ScheduleVersionRecord? GetScheduleVersion(Guid projectId, Guid scheduleVersionId);
    IReadOnlyList<ScheduleVersionRecord> ListScheduleVersions(Guid projectId);
    BaselineV0Record RegisterBaselineV0(ControlledV0Admission admission, DateTimeOffset registeredAtUtc);
    BaselineV0Record? GetBaselineV0(Guid projectId);
    void SaveCalculationRun(CalculationRunRecord run, CalculationResultRecord? result);
    CalculationRunRecord? GetCalculationRun(Guid projectId, Guid scheduleVersionId, Guid runId);
    IReadOnlyList<CalculationRunRecord> ListCalculationRuns(Guid projectId, Guid scheduleVersionId);
    CalculationResultRecord? GetCalculationResult(Guid projectId, Guid scheduleVersionId, Guid runId);
}

public interface ICalculationEngineRegistryProvider
{
    string? ReadRegistryJson(string requestSchemaVersion);
}

public interface IUtcClock
{
    DateTimeOffset UtcNow { get; }
}

public sealed class SystemUtcClock : IUtcClock
{
    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
}
