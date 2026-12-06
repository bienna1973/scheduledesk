using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using ScheduleDesk.Application.ScheduleSnapshots;

namespace ScheduleDesk.Persistence;

/// <summary>SQLite file-backed repository with database-enforced immutable version/run/result rows.</summary>
public sealed class SqliteImmutableScheduleRepository : IImmutableScheduleRepository, IP2BActualsRepository
{
    private readonly string databasePath;
    private readonly string connectionString;
    private readonly int targetSchemaVersion;

    public Action<string>? FaultInjectionHook { get; set; }
    public static Action<string>? MigrationFaultHook { get; set; }

    public SqliteImmutableScheduleRepository(string databasePath) : this(databasePath, targetSchemaVersion: 1) { }

    public SqliteImmutableScheduleRepository(string databasePath, bool enableControlledV0Schema)
        : this(databasePath, targetSchemaVersion: enableControlledV0Schema ? 2 : 1) { }

    private SqliteImmutableScheduleRepository(string databasePath, int targetSchemaVersion)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        if (databasePath == ":memory:") throw new ArgumentException("A file-backed database is required for persistent snapshots.", nameof(databasePath));
        this.databasePath = Path.GetFullPath(databasePath);
        this.targetSchemaVersion = targetSchemaVersion;
        Directory.CreateDirectory(Path.GetDirectoryName(this.databasePath)!);
        connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = this.databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Private,
            Pooling = false,
            ForeignKeys = true,
            DefaultTimeout = 5
        }.ToString();
        Migrate();
    }

    public static SqliteImmutableScheduleRepository OpenControlledV0(string databasePath) => new(databasePath, targetSchemaVersion: 2);
    public static SqliteImmutableScheduleRepository OpenP2BActualsF1(string databasePath) => new(databasePath, targetSchemaVersion: 3);

    public ProjectRecord CreateProject(ProjectRecord project)
    {
        if (project.ProjectId == Guid.Empty) throw new ArgumentException("ProjectId must be a non-empty UUID.", nameof(project));
        if (string.IsNullOrWhiteSpace(project.Name)) throw new ArgumentException("Project name is required.", nameof(project));
        if (project.DataOrigin != "Synthetic/Test") throw new ArgumentException("This slice accepts Synthetic/Test data only.", nameof(project));
        using var connection = Open();
        var existing = ReadProject(connection, project.ProjectId);
        if (existing is not null)
        {
            if (existing.Name != project.Name || existing.DataOrigin != project.DataOrigin)
                throw new SnapshotIdentityConflictException($"ProjectId {project.ProjectId:D} already exists with different immutable metadata.");
            return existing;
        }
        using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO Projects(project_id,name,data_origin,created_at_utc) VALUES($id,$name,$origin,$created);";
        command.Parameters.AddWithValue("$id", Id(project.ProjectId));
        command.Parameters.AddWithValue("$name", project.Name);
        command.Parameters.AddWithValue("$origin", project.DataOrigin);
        command.Parameters.AddWithValue("$created", Instant(project.CreatedAtUtc));
        command.ExecuteNonQuery();
        return project;
    }

    public ProjectRecord? GetProject(Guid projectId)
    {
        using var connection = Open();
        return ReadProject(connection, projectId);
    }

    public BaselineV0Record RegisterBaselineV0(ControlledV0Admission admission, DateTimeOffset registeredAtUtc)
    {
        ArgumentNullException.ThrowIfNull(admission);
        if (targetSchemaVersion < 2)
            throw new InvalidOperationException("Controlled V0 registration requires explicitly opting into Schema v2/v3 via OpenControlledV0 or OpenP2BActualsF1.");
        Guid projectId = admission.ProjectId;
        Guid scheduleVersionId = admission.ScheduleVersionId;
        string versionName = admission.VersionName;
        string sourceSchemaVersion = admission.SourceSchemaVersion;
        string sourceReference = admission.SourceReference;
        string provenanceJson = admission.ProvenanceJson;
        string requestJson = admission.RequestJson;
        byte[] rawCopy = admission.FrozenSourceRawBytes.ToArray();

        string contentHash = ImmutableScheduleWorkflow.ComputeRequestContentSha256(requestJson);
        string actualOriginSha = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(rawCopy));
        if (!string.Equals(actualOriginSha, admission.SourceOriginSha256, StringComparison.Ordinal))
            throw new SnapshotIdentityConflictException("Persisted byte copy SHA-256 disagrees with admitted SourceOriginSha256.");
        var provNode = JsonNode.Parse(provenanceJson)?.AsObject();
        if (!string.Equals(provNode?["sourceOriginSha256"]?.GetValue<string>(), actualOriginSha, StringComparison.Ordinal))
            throw new SnapshotIdentityConflictException("Provenance sourceOriginSha256 disagrees with persisted byte copy.");
        string sourceOriginSha256 = actualOriginSha;

        using var connection = Open();
        using var transaction = connection.BeginTransaction(System.Data.IsolationLevel.Serializable, deferred: false);
        try
        {
            var existingV0 = ReadBaselineV0(connection, projectId, transaction);
            if (existingV0 is not null)
            {
                var existingVersion = ReadVersionById(connection, existingV0.ScheduleVersionId, transaction);
                bool same = existingV0.ScheduleVersionId == scheduleVersionId
                    && existingV0.SourceOriginSha256 == sourceOriginSha256
                    && existingV0.SourceReference == sourceReference
                    && existingV0.ProvenanceJson == provenanceJson
                    && existingV0.SourceRawBytes.AsSpan().SequenceEqual(rawCopy)
                    && existingVersion is not null
                    && existingVersion.ProjectId == projectId
                    && existingVersion.Name == versionName
                    && existingVersion.SourceSchemaVersion == sourceSchemaVersion
                    && existingVersion.SourceReference == sourceReference
                    && existingVersion.RequestContentSha256 == contentHash
                    && existingVersion.RequestJson == requestJson;
                if (!same)
                    throw new SnapshotIdentityConflictException($"Project {projectId:D} already has a different controlled V0 registration.");
                transaction.Commit();
                return existingV0;
            }

            var existingVer = ReadVersionById(connection, scheduleVersionId, transaction);
            if (existingVer is not null)
            {
                bool sameVer = existingVer.ProjectId == projectId
                    && existingVer.Name == versionName
                    && existingVer.SourceSchemaVersion == sourceSchemaVersion
                    && existingVer.SourceReference == sourceReference
                    && existingVer.RequestContentSha256 == contentHash
                    && existingVer.RequestJson == requestJson;
                if (!sameVer)
                    throw new SnapshotIdentityConflictException($"ScheduleVersionId {scheduleVersionId:D} is already bound to different project or snapshot content.");
            }
            else
            {
                using var insVer = connection.CreateCommand();
                insVer.Transaction = transaction;
                insVer.CommandText = "INSERT INTO ScheduleVersions(schedule_version_id,project_id,name,source_schema_version,source_reference,request_json,request_content_sha256,created_at_utc) VALUES($version,$project,$name,$schema,$source,$request,$hash,$created);";
                insVer.Parameters.AddWithValue("$version", Id(scheduleVersionId));
                insVer.Parameters.AddWithValue("$project", Id(projectId));
                insVer.Parameters.AddWithValue("$name", versionName);
                insVer.Parameters.AddWithValue("$schema", sourceSchemaVersion);
                insVer.Parameters.AddWithValue("$source", sourceReference);
                insVer.Parameters.AddWithValue("$request", requestJson);
                insVer.Parameters.AddWithValue("$hash", contentHash);
                insVer.Parameters.AddWithValue("$created", Instant(registeredAtUtc));
                insVer.ExecuteNonQuery();
            }

            FaultInjectionHook?.Invoke("after_snapshot_insert");

            using var insV0 = connection.CreateCommand();
            insV0.Transaction = transaction;
            insV0.CommandText = "INSERT INTO ProjectBaselineV0(project_id,schedule_version_id,source_origin_sha256,source_reference,source_raw_bytes,provenance_json,registered_at_utc) VALUES($project,$version,$originHash,$source,$rawBytes,$prov,$registered);";
            insV0.Parameters.AddWithValue("$project", Id(projectId));
            insV0.Parameters.AddWithValue("$version", Id(scheduleVersionId));
            insV0.Parameters.AddWithValue("$originHash", sourceOriginSha256);
            insV0.Parameters.AddWithValue("$source", sourceReference);
            insV0.Parameters.AddWithValue("$rawBytes", rawCopy);
            insV0.Parameters.AddWithValue("$prov", provenanceJson);
            insV0.Parameters.AddWithValue("$registered", Instant(registeredAtUtc));
            insV0.ExecuteNonQuery();

            FaultInjectionHook?.Invoke("after_v0_insert");

            transaction.Commit();
            return new BaselineV0Record(projectId, scheduleVersionId, sourceOriginSha256, sourceReference, rawCopy, provenanceJson, registeredAtUtc);
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
        {
            transaction.Rollback();
            throw new SnapshotIdentityConflictException($"Controlled V0 registration conflict for project {projectId:D}: {ex.Message}");
        }
        catch
        {
            transaction.Rollback();
            throw;
        }
    }

    public BaselineV0Record? GetBaselineV0(Guid projectId)
    {
        if (targetSchemaVersion < 2) return null;
        using var connection = Open();
        return ReadBaselineV0(connection, projectId, null);
    }

    public PendingE1FactRecord StagePendingE1Fact(Guid factId, Guid projectId, Guid v0VersionId, string taskId,
        string activityStatus, DateTimeOffset? actualStartUtc, DateTimeOffset? actualFinishUtc,
        long remainingDurationSeconds, bool partialHandoverFlag, DateTimeOffset observedAtUtc, DateTimeOffset reportedAtUtc)
    {
        if (targetSchemaVersion < 3) throw new InvalidOperationException("P2-B E1 facts require OpenP2BActualsF1 (Schema v3).");
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO PendingE1Facts(fact_id,project_id,v0_schedule_version_id,task_id,fact_state,activity_status,actual_start_utc,actual_finish_utc,remaining_duration_seconds,partial_handover_flag,observed_at_utc,reported_at_utc,confirmed_by,confirmed_at_utc,rejection_reason)
            VALUES($fid,$pid,$vid,$tid,'Pending',$status,$as,$af,$rem,$ph,$obs,$rep,NULL,NULL,NULL);
            """;
        cmd.Parameters.AddWithValue("$fid", Id(factId));
        cmd.Parameters.AddWithValue("$pid", Id(projectId));
        cmd.Parameters.AddWithValue("$vid", Id(v0VersionId));
        cmd.Parameters.AddWithValue("$tid", taskId);
        cmd.Parameters.AddWithValue("$status", activityStatus);
        cmd.Parameters.AddWithValue("$as", actualStartUtc.HasValue ? Instant(actualStartUtc.Value) : DBNull.Value);
        cmd.Parameters.AddWithValue("$af", actualFinishUtc.HasValue ? Instant(actualFinishUtc.Value) : DBNull.Value);
        cmd.Parameters.AddWithValue("$rem", remainingDurationSeconds);
        cmd.Parameters.AddWithValue("$ph", partialHandoverFlag ? 1 : 0);
        cmd.Parameters.AddWithValue("$obs", Instant(observedAtUtc));
        cmd.Parameters.AddWithValue("$rep", Instant(reportedAtUtc));
        cmd.ExecuteNonQuery();
        return new(factId, projectId, v0VersionId, taskId, "Pending", activityStatus, actualStartUtc, actualFinishUtc, remainingDurationSeconds, partialHandoverFlag, observedAtUtc, reportedAtUtc, null, null, null);
    }

    public void ConfirmPendingE1Fact(Guid factId, string confirmedBy, DateTimeOffset confirmedAtUtc)
    {
        if (targetSchemaVersion < 3) throw new InvalidOperationException("P2-B E1 facts require OpenP2BActualsF1 (Schema v3).");
        ArgumentException.ThrowIfNullOrWhiteSpace(confirmedBy);
        using var conn = Open();
        using (var chk = conn.CreateCommand())
        {
            chk.CommandText = "SELECT fact_state, reported_at_utc FROM PendingE1Facts WHERE fact_id=$fid;";
            chk.Parameters.AddWithValue("$fid", Id(factId));
            using var r = chk.ExecuteReader();
            if (!r.Read()) throw new InvalidOperationException($"PendingE1Fact {factId:D} does not exist.");
            if (r.GetString(0) != "Pending") throw new InvalidOperationException($"PendingE1Fact {factId:D} is not in Pending state.");
            var reportedAt = ParseInstant(r.GetString(1));
            if (confirmedAtUtc.ToUniversalTime() < reportedAt)
                throw new InvalidDataException($"ConfirmedAtUtc ({confirmedAtUtc:O}) cannot precede ReportedAtUtc ({reportedAt:O}).");
        }
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE PendingE1Facts SET fact_state='Confirmed', confirmed_by=$by, confirmed_at_utc=$at, rejection_reason=NULL WHERE fact_id=$fid AND fact_state='Pending';";
        cmd.Parameters.AddWithValue("$by", confirmedBy.Trim());
        cmd.Parameters.AddWithValue("$at", Instant(confirmedAtUtc));
        cmd.Parameters.AddWithValue("$fid", Id(factId));
        if (cmd.ExecuteNonQuery() != 1) throw new InvalidOperationException($"PendingE1Fact {factId:D} is not in Pending state or does not exist.");
    }

    public void RejectPendingE1Fact(Guid factId, string rejectionReason)
    {
        if (targetSchemaVersion < 3) throw new InvalidOperationException("P2-B E1 facts require OpenP2BActualsF1 (Schema v3).");
        ArgumentException.ThrowIfNullOrWhiteSpace(rejectionReason);
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE PendingE1Facts SET fact_state='Rejected', rejection_reason=$rr WHERE fact_id=$fid AND fact_state='Pending';";
        cmd.Parameters.AddWithValue("$rr", rejectionReason.Trim());
        cmd.Parameters.AddWithValue("$fid", Id(factId));
        if (cmd.ExecuteNonQuery() != 1) throw new InvalidOperationException($"PendingE1Fact {factId:D} is not in Pending state or does not exist.");
    }

    public IReadOnlyList<PendingE1FactRecord> ListE1Facts(Guid projectId, string? factState = null)
    {
        if (targetSchemaVersion < 3) return [];
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = factState is null
            ? "SELECT fact_id,project_id,v0_schedule_version_id,task_id,fact_state,activity_status,actual_start_utc,actual_finish_utc,remaining_duration_seconds,partial_handover_flag,observed_at_utc,reported_at_utc,confirmed_by,confirmed_at_utc,rejection_reason FROM PendingE1Facts WHERE project_id=$pid ORDER BY observed_at_utc,fact_id;"
            : "SELECT fact_id,project_id,v0_schedule_version_id,task_id,fact_state,activity_status,actual_start_utc,actual_finish_utc,remaining_duration_seconds,partial_handover_flag,observed_at_utc,reported_at_utc,confirmed_by,confirmed_at_utc,rejection_reason FROM PendingE1Facts WHERE project_id=$pid AND fact_state=$st ORDER BY observed_at_utc,fact_id;";
        cmd.Parameters.AddWithValue("$pid", Id(projectId));
        if (factState is not null) cmd.Parameters.AddWithValue("$st", factState);
        var list = new List<PendingE1FactRecord>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(new(
                Guid.Parse(r.GetString(0)), Guid.Parse(r.GetString(1)), Guid.Parse(r.GetString(2)), r.GetString(3),
                r.GetString(4), r.GetString(5),
                r.IsDBNull(6) ? null : ParseInstant(r.GetString(6)),
                r.IsDBNull(7) ? null : ParseInstant(r.GetString(7)),
                r.GetInt64(8), r.GetInt32(9) == 1, ParseInstant(r.GetString(10)), ParseInstant(r.GetString(11)),
                r.IsDBNull(12) ? null : r.GetString(12),
                r.IsDBNull(13) ? null : ParseInstant(r.GetString(13)),
                r.IsDBNull(14) ? null : r.GetString(14)));
        }
        return list;
    }

    public F1WeeklySnapshotRecord ApproveF1WeeklySnapshot(F1SnapshotAdmission admission)
    {
        ArgumentNullException.ThrowIfNull(admission);
        var snapshot = admission.Snapshot;
        if (targetSchemaVersion < 3) throw new InvalidOperationException("P2-B F1 snapshots require OpenP2BActualsF1 (Schema v3).");
        using var conn = Open();
        using var tx = conn.BeginTransaction(System.Data.IsolationLevel.Serializable, deferred: false);
        try
        {
            var existing = ReadF1Snapshot(conn, snapshot.ProjectId, snapshot.CycleNumber, snapshot.RevisionNumber, tx);
            if (existing is not null)
            {
                bool same = existing.F1SnapshotId == snapshot.F1SnapshotId
                    && existing.V0ScheduleVersionId == snapshot.V0ScheduleVersionId
                    && existing.CutoffUtc == snapshot.CutoffUtc
                    && existing.DataDateUtc == snapshot.DataDateUtc
                    && existing.TimeZoneId == snapshot.TimeZoneId
                    && existing.UtcOffsetMinutes == snapshot.UtcOffsetMinutes
                    && existing.ApprovedBy == snapshot.ApprovedBy
                    && existing.ConfirmedFactIdsJson == snapshot.ConfirmedFactIdsJson
                    && existing.CanonicalInputJson == snapshot.CanonicalInputJson
                    && existing.InputOverlaySha256 == snapshot.InputOverlaySha256
                    && existing.CoreOutputHash == snapshot.CoreOutputHash
                    && existing.ResultJson == snapshot.ResultJson
                    && existing.PriorF1SnapshotId == snapshot.PriorF1SnapshotId;
                if (!same)
                    throw new SnapshotIdentityConflictException($"Project {snapshot.ProjectId:D} Cycle {snapshot.CycleNumber} Rev {snapshot.RevisionNumber} F1 already exists with different content.");
                tx.Commit();
                return existing;
            }
            if (snapshot.CycleNumber == 1 && snapshot.RevisionNumber == 1)
            {
                if (snapshot.PriorF1SnapshotId.HasValue)
                    throw new SnapshotIdentityConflictException("First cycle and revision cannot reference a prior F1 snapshot.");
            }
            else
            {
                if (!snapshot.PriorF1SnapshotId.HasValue)
                    throw new SnapshotIdentityConflictException("Subsequent cycle or revision requires priorF1SnapshotId.");
                using var priorCmd = conn.CreateCommand();
                priorCmd.Transaction = tx;
                if (snapshot.RevisionNumber > 1)
                {
                    priorCmd.CommandText = "SELECT f1_snapshot_id, cutoff_utc FROM F1WeeklySnapshots WHERE project_id=$pid AND v0_schedule_version_id=$vid AND cycle_number=$cyc AND revision_number=$prevRev LIMIT 1;";
                    priorCmd.Parameters.AddWithValue("$pid", Id(snapshot.ProjectId));
                    priorCmd.Parameters.AddWithValue("$vid", Id(snapshot.V0ScheduleVersionId));
                    priorCmd.Parameters.AddWithValue("$cyc", snapshot.CycleNumber);
                    priorCmd.Parameters.AddWithValue("$prevRev", snapshot.RevisionNumber - 1);
                    using var pr = priorCmd.ExecuteReader();
                    if (!pr.Read() || pr.GetString(0) != Id(snapshot.PriorF1SnapshotId.Value) || DateTimeOffset.Parse(pr.GetString(1)).ToUniversalTime() != snapshot.CutoffUtc)
                        throw new SnapshotIdentityConflictException("Same-cycle revision must reference prior revision with identical cutoff.");
                }
                else
                {
                    priorCmd.CommandText = "SELECT f1_snapshot_id, cutoff_utc FROM F1WeeklySnapshots WHERE project_id=$pid AND v0_schedule_version_id=$vid AND cycle_number=$prevCyc ORDER BY revision_number DESC LIMIT 1;";
                    priorCmd.Parameters.AddWithValue("$pid", Id(snapshot.ProjectId));
                    priorCmd.Parameters.AddWithValue("$vid", Id(snapshot.V0ScheduleVersionId));
                    priorCmd.Parameters.AddWithValue("$prevCyc", snapshot.CycleNumber - 1);
                    using var pr = priorCmd.ExecuteReader();
                    if (!pr.Read() || pr.GetString(0) != Id(snapshot.PriorF1SnapshotId.Value) || (snapshot.CutoffUtc - DateTimeOffset.Parse(pr.GetString(1)).ToUniversalTime()) != TimeSpan.FromDays(7))
                        throw new SnapshotIdentityConflictException("New cycle must reference latest revision of preceding cycle by exactly 7 days.");
                }
            }
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO F1WeeklySnapshots(f1_snapshot_id,project_id,v0_schedule_version_id,cycle_number,revision_number,cutoff_utc,data_date_utc,time_zone_id,utc_offset_minutes,approved_by,approved_at_utc,confirmed_fact_ids_json,canonical_input_json,input_overlay_sha256,result_json,core_output_hash,prior_f1_snapshot_id)
                VALUES($id,$pid,$vid,$cyc,$rev,$cut,$dd,$tz,$off,$by,$at,$fids,$canon,$inSha,$res,$outHash,$prior);
                """;
            cmd.Parameters.AddWithValue("$id", Id(snapshot.F1SnapshotId));
            cmd.Parameters.AddWithValue("$pid", Id(snapshot.ProjectId));
            cmd.Parameters.AddWithValue("$vid", Id(snapshot.V0ScheduleVersionId));
            cmd.Parameters.AddWithValue("$cyc", snapshot.CycleNumber);
            cmd.Parameters.AddWithValue("$rev", snapshot.RevisionNumber);
            cmd.Parameters.AddWithValue("$cut", Instant(snapshot.CutoffUtc));
            cmd.Parameters.AddWithValue("$dd", Instant(snapshot.DataDateUtc));
            cmd.Parameters.AddWithValue("$tz", snapshot.TimeZoneId);
            cmd.Parameters.AddWithValue("$off", snapshot.UtcOffsetMinutes);
            cmd.Parameters.AddWithValue("$by", snapshot.ApprovedBy);
            cmd.Parameters.AddWithValue("$at", Instant(snapshot.ApprovedAtUtc));
            cmd.Parameters.AddWithValue("$fids", snapshot.ConfirmedFactIdsJson);
            cmd.Parameters.AddWithValue("$canon", snapshot.CanonicalInputJson);
            cmd.Parameters.AddWithValue("$inSha", snapshot.InputOverlaySha256);
            cmd.Parameters.AddWithValue("$res", snapshot.ResultJson);
            cmd.Parameters.AddWithValue("$outHash", snapshot.CoreOutputHash);
            cmd.Parameters.AddWithValue("$prior", snapshot.PriorF1SnapshotId.HasValue ? Id(snapshot.PriorF1SnapshotId.Value) : DBNull.Value);
            cmd.ExecuteNonQuery();

            FaultInjectionHook?.Invoke("after_f1_insert");
            tx.Commit();
            return snapshot;
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
        {
            tx.Rollback();
            throw new SnapshotIdentityConflictException($"F1 snapshot conflict: {ex.Message}");
        }
        catch
        {
            tx.Rollback();
            throw;
        }
    }

    public IReadOnlyList<F1WeeklySnapshotRecord> ListF1WeeklySnapshots(Guid projectId)
    {
        if (targetSchemaVersion < 3) return [];
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT f1_snapshot_id,project_id,v0_schedule_version_id,cycle_number,revision_number,cutoff_utc,data_date_utc,time_zone_id,utc_offset_minutes,approved_by,approved_at_utc,confirmed_fact_ids_json,canonical_input_json,input_overlay_sha256,result_json,core_output_hash,prior_f1_snapshot_id FROM F1WeeklySnapshots WHERE project_id=$pid ORDER BY cycle_number,revision_number;";
        cmd.Parameters.AddWithValue("$pid", Id(projectId));
        var list = new List<F1WeeklySnapshotRecord>();
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(ReadF1Row(r));
        return list;
    }

    private static F1WeeklySnapshotRecord? ReadF1Snapshot(SqliteConnection conn, Guid projectId, int cycleNumber, int revisionNumber, SqliteTransaction? tx)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT f1_snapshot_id,project_id,v0_schedule_version_id,cycle_number,revision_number,cutoff_utc,data_date_utc,time_zone_id,utc_offset_minutes,approved_by,approved_at_utc,confirmed_fact_ids_json,canonical_input_json,input_overlay_sha256,result_json,core_output_hash,prior_f1_snapshot_id FROM F1WeeklySnapshots WHERE project_id=$pid AND cycle_number=$cyc AND revision_number=$rev;";
        cmd.Parameters.AddWithValue("$pid", Id(projectId));
        cmd.Parameters.AddWithValue("$cyc", cycleNumber);
        cmd.Parameters.AddWithValue("$rev", revisionNumber);
        using var r = cmd.ExecuteReader();
        return r.Read() ? ReadF1Row(r) : null;
    }

    private static F1WeeklySnapshotRecord ReadF1Row(SqliteDataReader r) => new(
        Guid.Parse(r.GetString(0)), Guid.Parse(r.GetString(1)), Guid.Parse(r.GetString(2)),
        r.GetInt32(3), r.GetInt32(4), ParseInstant(r.GetString(5)), ParseInstant(r.GetString(6)),
        r.GetString(7), r.GetInt32(8), r.GetString(9), ParseInstant(r.GetString(10)),
        r.GetString(11), r.GetString(12), r.GetString(13), r.GetString(14), r.GetString(15),
        r.IsDBNull(16) ? null : Guid.Parse(r.GetString(16)));

    public ScheduleVersionRecord CommitScheduleVersion(Guid projectId, Guid scheduleVersionId, string name,
        string sourceSchemaVersion, string sourceReference, string requestJson, DateTimeOffset createdAtUtc)
    {
        if (projectId == Guid.Empty || scheduleVersionId == Guid.Empty) throw new ArgumentException("Project and ScheduleVersion identities must be non-empty UUIDs.");
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        name = name.Trim();
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceSchemaVersion);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceReference);
        var identity = ImmutableScheduleWorkflow.ReadRequestIdentity(requestJson);
        if (identity.ProjectId != projectId || identity.ScheduleVersionId != scheduleVersionId || identity.SchemaVersion != sourceSchemaVersion)
            throw new SnapshotIdentityConflictException("Request project/version/schema identity does not match the snapshot row.");
        var contentHash = ImmutableScheduleWorkflow.ComputeRequestContentSha256(requestJson);
        using var connection = Open();
        var existing = ReadVersionById(connection, scheduleVersionId);
        if (existing is not null)
        {
            bool same = existing.ProjectId == projectId && existing.Name == name && existing.SourceSchemaVersion == sourceSchemaVersion &&
                existing.SourceReference == sourceReference && existing.RequestContentSha256 == contentHash && existing.RequestJson == requestJson;
            if (!same) throw new SnapshotIdentityConflictException($"ScheduleVersionId {scheduleVersionId:D} is already bound to different project or snapshot content.");
            return existing;
        }
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "INSERT INTO ScheduleVersions(schedule_version_id,project_id,name,source_schema_version,source_reference,request_json,request_content_sha256,created_at_utc) VALUES($version,$project,$name,$schema,$source,$request,$hash,$created);";
        command.Parameters.AddWithValue("$version", Id(scheduleVersionId));
        command.Parameters.AddWithValue("$project", Id(projectId));
        command.Parameters.AddWithValue("$name", name.Trim());
        command.Parameters.AddWithValue("$schema", sourceSchemaVersion);
        command.Parameters.AddWithValue("$source", sourceReference);
        command.Parameters.AddWithValue("$request", requestJson);
        command.Parameters.AddWithValue("$hash", contentHash);
        command.Parameters.AddWithValue("$created", Instant(createdAtUtc));
        command.ExecuteNonQuery();
        transaction.Commit();
        return new(projectId, scheduleVersionId, name.Trim(), sourceSchemaVersion, sourceReference, requestJson, contentHash, createdAtUtc);
    }

    public ScheduleVersionRecord? GetScheduleVersion(Guid projectId, Guid scheduleVersionId)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT project_id,schedule_version_id,name,source_schema_version,source_reference,request_json,request_content_sha256,created_at_utc FROM ScheduleVersions WHERE project_id=$project AND schedule_version_id=$version;";
        command.Parameters.AddWithValue("$project", Id(projectId)); command.Parameters.AddWithValue("$version", Id(scheduleVersionId));
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadVersion(reader) : null;
    }

    public IReadOnlyList<ScheduleVersionRecord> ListScheduleVersions(Guid projectId)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT project_id,schedule_version_id,name,source_schema_version,source_reference,request_json,request_content_sha256,created_at_utc FROM ScheduleVersions WHERE project_id=$project ORDER BY created_at_utc,schedule_version_id;";
        command.Parameters.AddWithValue("$project", Id(projectId));
        using var reader = command.ExecuteReader();
        var result = new List<ScheduleVersionRecord>();
        while (reader.Read()) result.Add(ReadVersion(reader));
        return result.AsReadOnly();
    }

    public void SaveCalculationRun(CalculationRunRecord run, CalculationResultRecord? result)
    {
        ValidateRunAndResult(run, result);
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "INSERT INTO CalculationRuns(run_id,project_id,schedule_version_id,outcome,engine_version,started_at_utc,completed_at_utc,error_type,error_message) VALUES($run,$project,$version,$outcome,$engine,$started,$completed,$errorType,$errorMessage);";
            command.Parameters.AddWithValue("$run", Id(run.RunId)); command.Parameters.AddWithValue("$project", Id(run.ProjectId));
            command.Parameters.AddWithValue("$version", Id(run.ScheduleVersionId)); command.Parameters.AddWithValue("$outcome", run.Outcome);
            command.Parameters.AddWithValue("$engine", (object?)run.EngineVersion ?? DBNull.Value);
            command.Parameters.AddWithValue("$started", Instant(run.StartedAtUtc)); command.Parameters.AddWithValue("$completed", Instant(run.CompletedAtUtc));
            command.Parameters.AddWithValue("$errorType", (object?)run.ErrorType ?? DBNull.Value); command.Parameters.AddWithValue("$errorMessage", (object?)run.ErrorMessage ?? DBNull.Value);
            command.ExecuteNonQuery();
        }
        if (result is not null)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "INSERT INTO CalculationResults(run_id,result_schema_version,calculation_status,input_hash,core_output_hash,result_json,created_at_utc) VALUES($run,$schema,$status,$inputHash,$outputHash,$json,$created);";
            command.Parameters.AddWithValue("$run", Id(result.RunId)); command.Parameters.AddWithValue("$schema", result.ResultSchemaVersion);
            command.Parameters.AddWithValue("$status", result.CalculationStatus); command.Parameters.AddWithValue("$inputHash", result.InputHash);
            command.Parameters.AddWithValue("$outputHash", result.CoreOutputHash); command.Parameters.AddWithValue("$json", result.ResultJson);
            command.Parameters.AddWithValue("$created", Instant(result.CreatedAtUtc));
            command.ExecuteNonQuery();
        }
        transaction.Commit();
    }

    public CalculationRunRecord? GetCalculationRun(Guid projectId, Guid scheduleVersionId, Guid runId)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT run_id,project_id,schedule_version_id,outcome,engine_version,started_at_utc,completed_at_utc,error_type,error_message FROM CalculationRuns WHERE project_id=$project AND schedule_version_id=$version AND run_id=$run;";
        command.Parameters.AddWithValue("$project", Id(projectId)); command.Parameters.AddWithValue("$version", Id(scheduleVersionId)); command.Parameters.AddWithValue("$run", Id(runId));
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadRun(reader) : null;
    }

    public IReadOnlyList<CalculationRunRecord> ListCalculationRuns(Guid projectId, Guid scheduleVersionId)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT run_id,project_id,schedule_version_id,outcome,engine_version,started_at_utc,completed_at_utc,error_type,error_message FROM CalculationRuns WHERE project_id=$project AND schedule_version_id=$version ORDER BY started_at_utc,run_id;";
        command.Parameters.AddWithValue("$project", Id(projectId)); command.Parameters.AddWithValue("$version", Id(scheduleVersionId));
        using var reader = command.ExecuteReader();
        var result = new List<CalculationRunRecord>();
        while (reader.Read()) result.Add(ReadRun(reader));
        return result.AsReadOnly();
    }

    public CalculationResultRecord? GetCalculationResult(Guid projectId, Guid scheduleVersionId, Guid runId)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT cr.run_id,cr.result_schema_version,cr.calculation_status,cr.input_hash,cr.core_output_hash,cr.result_json,cr.created_at_utc
            FROM CalculationResults cr
            JOIN CalculationRuns r ON r.run_id=cr.run_id
            JOIN ScheduleVersions v ON v.project_id=r.project_id AND v.schedule_version_id=r.schedule_version_id
            WHERE r.project_id=$project AND r.schedule_version_id=$version AND r.run_id=$run;
            """;
        command.Parameters.AddWithValue("$project", Id(projectId));
        command.Parameters.AddWithValue("$version", Id(scheduleVersionId));
        command.Parameters.AddWithValue("$run", Id(runId));
        using var reader = command.ExecuteReader();
        if (!reader.Read()) return null;
        return new(Guid.Parse(reader.GetString(0)), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4), reader.GetString(5), ParseInstant(reader.GetString(6)));
    }

    private void Migrate()
    {
        using var connection = Open();
        using var versionCommand = connection.CreateCommand();
        versionCommand.CommandText = "PRAGMA user_version;";
        var version = Convert.ToInt32(versionCommand.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
        int maxSupported = targetSchemaVersion;
        if (version > maxSupported) throw new InvalidOperationException($"Database schema version {version} is newer than this application supports.");
        if (version == maxSupported) return;
        if (version == 0)
        {
            ApplyMigrationScript(connection, "ScheduleDesk.Persistence.Migrations.001_InitialSchema.sql", 1, "Initial immutable synthetic schedule snapshots");
            version = 1;
        }
        if (targetSchemaVersion >= 2 && version == 1)
        {
            ApplyMigrationScript(connection, "ScheduleDesk.Persistence.Migrations.002_ControlledBaselineV0.sql", 2, "Controlled business V0 registration and raw source binding");
            version = 2;
        }
        if (targetSchemaVersion >= 3 && version == 2)
        {
            ApplyMigrationScript(connection, "ScheduleDesk.Persistence.Migrations.003_ActualsAndF1Snapshots.sql", 3, "P2-B E1 facts and immutable F1 weekly snapshots");
        }
    }

    private static void ApplyMigrationScript(SqliteConnection connection, string resourceName, int targetVersion, string description)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Embedded SQLite schema migration {resourceName} is missing.");
        using var text = new StreamReader(stream, Encoding.UTF8);
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = text.ReadToEnd();
        command.ExecuteNonQuery();
        using (var migrationRecord = connection.CreateCommand())
        {
            migrationRecord.Transaction = transaction;
            migrationRecord.CommandText = "INSERT INTO SchemaMigrations(version,applied_at_utc,description) VALUES($ver,$applied,$description);";
            migrationRecord.Parameters.AddWithValue("$ver", targetVersion);
            migrationRecord.Parameters.AddWithValue("$applied", Instant(DateTimeOffset.UtcNow));
            migrationRecord.Parameters.AddWithValue("$description", description);
            migrationRecord.ExecuteNonQuery();
        }
        MigrationFaultHook?.Invoke($"before_migration_{targetVersion}_commit");
        transaction.Commit();
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(connectionString);
        connection.Open();
        return connection;
    }

    private static ProjectRecord? ReadProject(SqliteConnection connection, Guid projectId)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT project_id,name,data_origin,created_at_utc FROM Projects WHERE project_id=$id;";
        command.Parameters.AddWithValue("$id", Id(projectId));
        using var reader = command.ExecuteReader();
        return reader.Read() ? new(Guid.Parse(reader.GetString(0)), reader.GetString(1), reader.GetString(2), ParseInstant(reader.GetString(3))) : null;
    }

    private static BaselineV0Record? ReadBaselineV0(SqliteConnection connection, Guid projectId, SqliteTransaction? transaction)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT project_id,schedule_version_id,source_origin_sha256,source_reference,source_raw_bytes,provenance_json,registered_at_utc FROM ProjectBaselineV0 WHERE project_id=$project;";
        command.Parameters.AddWithValue("$project", Id(projectId));
        using var reader = command.ExecuteReader();
        if (!reader.Read()) return null;
        return new BaselineV0Record(
            Guid.Parse(reader.GetString(0)),
            Guid.Parse(reader.GetString(1)),
            reader.GetString(2),
            reader.GetString(3),
            (byte[])reader["source_raw_bytes"],
            reader.GetString(5),
            ParseInstant(reader.GetString(6)));
    }

    private static ScheduleVersionRecord? ReadVersionById(SqliteConnection connection, Guid scheduleVersionId, SqliteTransaction? transaction = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT project_id,schedule_version_id,name,source_schema_version,source_reference,request_json,request_content_sha256,created_at_utc FROM ScheduleVersions WHERE schedule_version_id=$id;";
        command.Parameters.AddWithValue("$id", Id(scheduleVersionId));
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadVersion(reader) : null;
    }

    private static ScheduleVersionRecord ReadVersion(SqliteDataReader reader) => new(
        Guid.Parse(reader.GetString(0)), Guid.Parse(reader.GetString(1)), reader.GetString(2), reader.GetString(3), reader.GetString(4),
        reader.GetString(5), reader.GetString(6), ParseInstant(reader.GetString(7)));

    private static CalculationRunRecord ReadRun(SqliteDataReader reader) => new(
        Guid.Parse(reader.GetString(0)), Guid.Parse(reader.GetString(1)), Guid.Parse(reader.GetString(2)), reader.GetString(3),
        reader.IsDBNull(4) ? null : reader.GetString(4), ParseInstant(reader.GetString(5)), ParseInstant(reader.GetString(6)),
        reader.IsDBNull(7) ? null : reader.GetString(7), reader.IsDBNull(8) ? null : reader.GetString(8));

    private static void ValidateRunAndResult(CalculationRunRecord run, CalculationResultRecord? result)
    {
        if (run.RunId == Guid.Empty || run.ProjectId == Guid.Empty || run.ScheduleVersionId == Guid.Empty) throw new ArgumentException("Run identities must be non-empty UUIDs.", nameof(run));
        if (run.Outcome is not ("Computed" or "Blocked" or "InputRejected" or "Failed")) throw new ArgumentException("Unknown calculation run outcome.", nameof(run));
        bool resultRequired = run.Outcome is "Computed" or "Blocked";
        if (resultRequired != (result is not null)) throw new ArgumentException("Only Computed and Blocked runs must have an immutable Result snapshot.", nameof(result));
        if (result is null)
        {
            if (run.Outcome == "Failed" && (string.IsNullOrWhiteSpace(run.ErrorType) || string.IsNullOrWhiteSpace(run.ErrorMessage))) throw new ArgumentException("Failed runs require error type and message.", nameof(run));
            if (run.Outcome == "InputRejected" && string.IsNullOrWhiteSpace(run.ErrorMessage)) throw new ArgumentException("InputRejected runs require a rejection message.", nameof(run));
            return;
        }
        if (result.RunId != run.RunId || result.CalculationStatus != run.Outcome || string.IsNullOrWhiteSpace(result.ResultSchemaVersion) ||
            !IsHash(result.InputHash) || !IsHash(result.CoreOutputHash)) throw new ArgumentException("Result identity, status, schema, or hashes do not match its CalculationRun.", nameof(result));
        var root = JsonNode.Parse(result.ResultJson)?.AsObject() ?? throw new ArgumentException("Result snapshot must contain a JSON object.", nameof(result));
        if (!Guid.TryParse(root["projectId"]?.GetValue<string>(), out var resultProjectId) || resultProjectId != run.ProjectId ||
            !Guid.TryParse(root["scheduleVersionId"]?.GetValue<string>(), out var resultVersionId) || resultVersionId != run.ScheduleVersionId ||
            root["calculationStatus"]?.GetValue<string>() != run.Outcome || root["resultSchemaVersion"]?.GetValue<string>() != result.ResultSchemaVersion)
            throw new ArgumentException("Result identity/schema/status fields do not match the stored run.", nameof(result));
    }

    private static bool IsHash(string value) => value.Length == 71 && value.StartsWith("sha256:", StringComparison.Ordinal) && value.AsSpan(7).ToString().All(Uri.IsHexDigit);
    private static string Id(Guid id) => id.ToString("D").ToLowerInvariant();
    private static string Instant(DateTimeOffset value) => value.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture);
    private static DateTimeOffset ParseInstant(string value) => DateTimeOffset.Parse(value, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind);
}
