using System.Text.Json;
using Microsoft.Data.Sqlite;
using ScheduleDesk.Application.Mspdi;
using ScheduleDesk.Application.ScheduleSnapshots;
using ScheduleDesk.Persistence;

internal sealed record PilotReadback(SnapshotBrowserProject Project, SnapshotBrowserVersion Version,
    SnapshotBrowserRun Run, string DatabaseSha256);
internal sealed record PilotReport(string Outcome, string Mode, string DataOrigin, bool Production,
    PilotBinding Binding, IReadOnlyList<PilotTask> TaskMap, IReadOnlyList<MspdiFs0Relation> SourceRelations,
    string RequestFileSha256, JsonElement Request, string? ResultFileSha256, JsonElement? Result,
    string? InputHash, string? CoreOutputHash, string? EngineVersion, string? Reason,
    PilotReadback? Snapshot, string? PublishedDirectory);

internal sealed class PilotSnapshots(PublishedScheduleEngineDispatcher dispatcher,
    ICalculationEngineRegistryProvider registries)
{
    private static readonly JsonSerializerOptions JsonOptions = MspdiReviewGate.JsonOptions;

    public PilotReport Verify(PilotRequest pilot, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var calculated = dispatcher.Calculate(pilot.RequestJson, registries.ReadRegistryJson(PilotRequest.Schema));
        cancellationToken.ThrowIfCancellationRequested();
        return Report(pilot, "Verify", calculated.Outcome, calculated.ResultJson, calculated.InputHash,
            calculated.CoreOutputHash, calculated.EngineVersion, calculated.RejectionMessage, null, null);
    }

    public PilotReport Commit(PilotRequest pilot, string outputParent, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var parent = RequireLocalParent(outputParent);
        var options = pilot.Binding.Options;
        string destination = Path.Combine(parent.FullName, $"pilot-{options.ProjectId:N}-{options.ScheduleVersionId:N}");
        if (Path.Exists(destination))
            throw new IOException("The pilot snapshot destination already exists.");

        string pending = Path.Combine(parent.FullName, ".pilot-pending-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(pending);
        try
        {
            // Only the complete child directory can be published. The parent remains private staging.
            if (OperatingSystem.IsWindows())
                File.SetAttributes(pending, File.GetAttributes(pending) | FileAttributes.Hidden);

            cancellationToken.ThrowIfCancellationRequested();
            string stage = Path.Combine(pending, "unpublished");
            string database = Path.Combine(stage, "snapshot.sqlite3");
            var repository = new SqliteImmutableScheduleRepository(database);
            var workflow = new ImmutableScheduleWorkflow(repository, dispatcher, registries);
            var project = workflow.CreateSyntheticProject(options.ProjectId, "Synthetic/Test MSPDI Pilot");
            string provenance = JsonSerializer.Serialize(pilot.Binding, JsonOptions);
            var version = workflow.CommitRequestSnapshot(options.ProjectId, options.ScheduleVersionId,
                "Synthetic/Test V0 Pilot", provenance, pilot.RequestJson);
            Console.Error.WriteLine("Pilot staged an unpublished request.");
            cancellationToken.ThrowIfCancellationRequested();

            var run = workflow.RunCalculation(options.ProjectId, options.ScheduleVersionId);
            cancellationToken.ThrowIfCancellationRequested();
            var result = repository.GetCalculationResult(options.ProjectId, options.ScheduleVersionId, run.RunId);
            if (run.Outcome != "Computed")
                return Report(pilot, "Commit", run.Outcome, result?.ResultJson, result?.InputHash,
                    result?.CoreOutputHash, run.EngineVersion, run.ErrorMessage, null, null);
            if (result is null)
                throw new InvalidDataException("A computed pilot run has no persisted result.");

            var readback = VerifyReadback(database, project, version, run, result);
            var report = Report(pilot, "Commit", run.Outcome, result.ResultJson, result.InputHash,
                result.CoreOutputHash, run.EngineVersion, null, readback, destination);
            File.WriteAllText(Path.Combine(stage, "request.json"), pilot.RequestJson);
            File.WriteAllText(Path.Combine(stage, "result.json"), result.ResultJson);
            File.WriteAllText(Path.Combine(stage, "receipt.json"), JsonSerializer.Serialize(report, JsonOptions));
            cancellationToken.ThrowIfCancellationRequested();

            // A same-volume directory rename is the only publication point and cannot replace an existing target.
            Directory.Move(stage, destination);
            return report;
        }
        finally
        {
            try
            {
                // The name is a random child created by this invocation. The destination is never cleaned up.
                Directory.Delete(pending, recursive: true);
            }
            catch (IOException ex) { Console.Error.WriteLine("Could not remove unpublished staging: " + ex.Message); }
            catch (UnauthorizedAccessException ex) { Console.Error.WriteLine("Could not remove unpublished staging: " + ex.Message); }
        }
    }

    private static DirectoryInfo RequireLocalParent(string path)
    {
        var parent = new DirectoryInfo(Path.GetFullPath(path));
        if (parent.Parent is null || !parent.Exists)
            throw new IOException("Use an existing local test container directory below a volume root.");
        if (OperatingSystem.IsWindows() && new DriveInfo(parent.Root.FullName).DriveType != DriveType.Fixed)
            throw new IOException("Pilot output requires a local fixed volume.");
        for (DirectoryInfo? directory = parent; directory is not null; directory = directory.Parent)
        {
            if ((directory.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Pilot output does not follow reparse points.");
        }
        return parent;
    }

    private static PilotReadback VerifyReadback(string database, ProjectRecord project, ScheduleVersionRecord version,
        CalculationRunRecord run, CalculationResultRecord result)
    {
        string before = HashFile(database);
        var reader = new SqliteSnapshotHistoryReader(database);
        var readProject = reader.ListProjects().Single();
        var readVersion = reader.ListVersions(project.ProjectId).Single();
        var readRun = reader.ListRuns(project.ProjectId, version.ScheduleVersionId).Single();
        var detail = reader.ReadRun(project.ProjectId, version.ScheduleVersionId, run.RunId);

        var expectedProject = new SnapshotBrowserProject(project.ProjectId, project.Name, project.DataOrigin, project.CreatedAtUtc);
        var expectedVersion = new SnapshotBrowserVersion(version.ProjectId, version.ScheduleVersionId, version.Name,
            version.SourceSchemaVersion, version.SourceReference, version.RequestContentSha256, version.CreatedAtUtc);
        var expectedRun = new SnapshotBrowserRun(run.ProjectId, run.ScheduleVersionId, run.RunId, run.Outcome,
            run.EngineVersion, run.StartedAtUtc, run.CompletedAtUtc, run.ErrorType, run.ErrorMessage,
            result.ResultSchemaVersion, result.CalculationStatus, result.InputHash, result.CoreOutputHash, result.CreatedAtUtc);

        if (readProject != expectedProject || readVersion != expectedVersion || readRun != expectedRun ||
            detail is null || detail.Run != expectedRun || detail.IntegrityWarning is not null ||
            detail.ResultJson != result.ResultJson || ReadRequest(database, version) != version.RequestJson ||
            HashFile(database) != before)
            throw new InvalidDataException("Independent read-only SQLite reconciliation failed.");

        return new(readProject, readVersion, readRun, before);
    }

    private static string? ReadRequest(string path, ScheduleVersionRecord version)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path, Mode = SqliteOpenMode.ReadOnly, Cache = SqliteCacheMode.Private, Pooling = false
        }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT request_json FROM ScheduleVersions WHERE project_id=$project AND schedule_version_id=$version;";
        command.Parameters.AddWithValue("$project", version.ProjectId.ToString("D"));
        command.Parameters.AddWithValue("$version", version.ScheduleVersionId.ToString("D"));
        return command.ExecuteScalar() as string;
    }

    private static string HashFile(string database)
    {
        using var file = File.OpenRead(database);
        return Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(file));
    }

    private static PilotReport Report(PilotRequest pilot, string mode, string outcome, string? result,
        string? inputHash, string? coreHash, string? engine, string? reason, PilotReadback? snapshot, string? destination) =>
        new(outcome, mode, PilotRequest.DataOrigin, false, pilot.Binding, pilot.Tasks, pilot.SourceRelations,
            PilotRequest.HashText(pilot.RequestJson), AsJson(pilot.RequestJson), result is null ? null : PilotRequest.HashText(result),
            result is null ? null : AsJson(result), inputHash, coreHash, engine, reason, snapshot, destination);

    private static JsonElement AsJson(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }
}
