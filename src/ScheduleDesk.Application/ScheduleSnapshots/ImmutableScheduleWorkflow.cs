using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ScheduleDesk.Application.ScheduleSnapshots;

public sealed class SnapshotIdentityConflictException(string message) : InvalidOperationException(message);

/// <summary>Orchestrates immutable snapshot persistence and published-engine execution.</summary>
public sealed class ImmutableScheduleWorkflow(
    IImmutableScheduleRepository repository,
    PublishedScheduleEngineDispatcher dispatcher,
    ICalculationEngineRegistryProvider registries,
    IUtcClock? clock = null)
{
    private readonly IUtcClock utcClock = clock ?? new SystemUtcClock();

    public ProjectRecord CreateSyntheticProject(Guid projectId, string name)
    {
        if (projectId == Guid.Empty) throw new ArgumentException("ProjectId must be a stable non-empty UUID.", nameof(projectId));
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Project name is required.", nameof(name));
        return repository.CreateProject(new(projectId, name.Trim(), "Synthetic/Test", utcClock.UtcNow));
    }

    public ScheduleVersionRecord CommitRequestSnapshot(Guid projectId, Guid scheduleVersionId, string name,
        string sourceReference, string requestJson)
    {
        var identity = ReadRequestIdentity(requestJson);
        if (identity.ProjectId != projectId || identity.ScheduleVersionId != scheduleVersionId)
            throw new SnapshotIdentityConflictException("Request ProjectId/ScheduleVersionId do not match the requested immutable snapshot identity.");
        if (string.IsNullOrWhiteSpace(sourceReference)) throw new ArgumentException("A source reference is required.", nameof(sourceReference));
        return repository.CommitScheduleVersion(projectId, scheduleVersionId, name, identity.SchemaVersion,
            sourceReference, requestJson, utcClock.UtcNow);
    }

    public BaselineV0Record RegisterControlledBaselineV0(ControlledV0Admission admission)
    {
        ArgumentNullException.ThrowIfNull(admission);
        return repository.RegisterBaselineV0(admission, utcClock.UtcNow);
    }

    public BaselineV0Record? GetControlledBaselineV0(Guid projectId) => repository.GetBaselineV0(projectId);

    public CalculationRunRecord RunCalculation(Guid projectId, Guid scheduleVersionId)
    {
        var version = repository.GetScheduleVersion(projectId, scheduleVersionId)
            ?? throw new KeyNotFoundException($"Committed ScheduleVersion {scheduleVersionId} was not found under Project {projectId}.");
        var runId = Guid.NewGuid();
        var started = utcClock.UtcNow;
        EngineDispatchResult dispatch;
        try
        {
            var registry = registries.ReadRegistryJson(version.SourceSchemaVersion);
            dispatch = dispatcher.Calculate(version.RequestJson, registry);
        }
        catch (Exception ex)
        {
            var failedAt = utcClock.UtcNow;
            var failed = new CalculationRunRecord(runId, projectId, scheduleVersionId, "Failed", null, started, failedAt, ex.GetType().FullName, ex.Message);
            repository.SaveCalculationRun(failed, null);
            throw;
        }

        var completed = utcClock.UtcNow;
        if (dispatch.Outcome == "InputRejected")
        {
            var rejected = new CalculationRunRecord(runId, projectId, scheduleVersionId, "InputRejected", null, started, completed, null, dispatch.RejectionMessage);
            repository.SaveCalculationRun(rejected, null);
            return rejected;
        }

        if (dispatch.Outcome is not ("Computed" or "Blocked") || dispatch.EngineVersion is null || dispatch.ResultJson is null ||
            dispatch.InputHash is null || dispatch.CoreOutputHash is null || dispatch.ResultSchemaVersion is null)
        {
            var invalidEnvelope = new InvalidDataException("Published engine returned an inconsistent execution envelope.");
            repository.SaveCalculationRun(new(runId, projectId, scheduleVersionId, "Failed", dispatch.EngineVersion,
                started, completed, invalidEnvelope.GetType().FullName, invalidEnvelope.Message), null);
            throw invalidEnvelope;
        }

        var run = new CalculationRunRecord(runId, projectId, scheduleVersionId, dispatch.Outcome, dispatch.EngineVersion, started, completed, null, null);
        var result = new CalculationResultRecord(runId, dispatch.ResultSchemaVersion, dispatch.Outcome,
            dispatch.InputHash, dispatch.CoreOutputHash, dispatch.ResultJson, completed);
        repository.SaveCalculationRun(run, result);
        return run;
    }

    public static (Guid ProjectId, Guid ScheduleVersionId, string SchemaVersion) ReadRequestIdentity(string requestJson)
    {
        JsonObject request;
        try { request = JsonNode.Parse(requestJson)?.AsObject() ?? throw new InvalidDataException("Request root must be a JSON object."); }
        catch (JsonException ex) { throw new InvalidDataException("Request JSON is invalid.", ex); }
        string projectText = RequiredString(request, "projectId");
        string versionText = RequiredString(request, "scheduleVersionId");
        string schema = RequiredString(request, "requestSchemaVersion");
        if (!Guid.TryParse(projectText, out var projectId) || projectId == Guid.Empty ||
            !Guid.TryParse(versionText, out var versionId) || versionId == Guid.Empty)
            throw new InvalidDataException("Request ProjectId and ScheduleVersionId must be non-empty UUIDs.");
        return (projectId, versionId, schema);
    }

    public static string ComputeRequestContentSha256(string requestJson) =>
        "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(requestJson)));

    private static string RequiredString(JsonObject request, string name) =>
        request[name] is JsonValue value && value.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text)
            ? text : throw new InvalidDataException($"Request.{name} must be a non-empty string.");
}
