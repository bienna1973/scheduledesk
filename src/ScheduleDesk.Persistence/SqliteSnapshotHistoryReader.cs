using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using ScheduleDesk.Application.ScheduleSnapshots;

namespace ScheduleDesk.Persistence;

/// <summary>Opens an existing SQLite snapshot database in SQLite read-only mode and scopes every query.</summary>
public sealed class SqliteSnapshotHistoryReader : ISnapshotHistoryReader
{
    private readonly string path;

    public SqliteSnapshotHistoryReader(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        path = Path.GetFullPath(databasePath);
    }

    public IReadOnlyList<SnapshotBrowserProject> ListProjects()
    {
        var opened = Open(); using var connection = opened.Connection; int schema = opened.SchemaVersion;
        if (schema == 0) return Array.Empty<SnapshotBrowserProject>();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT project_id,name,data_origin,created_at_utc FROM Projects WHERE data_origin='Synthetic/Test' ORDER BY created_at_utc,project_id;";
        using var reader = command.ExecuteReader();
        var rows = new List<SnapshotBrowserProject>();
        while (reader.Read()) rows.Add(new(Guid.Parse(reader.GetString(0)), reader.GetString(1), reader.GetString(2), ParseInstant(reader.GetString(3))));
        return rows.AsReadOnly();
    }

    public IReadOnlyList<SnapshotBrowserVersion> ListVersions(Guid projectId)
    {
        var opened = Open(); using var connection = opened.Connection; int schema = opened.SchemaVersion;
        if (schema == 0) return Array.Empty<SnapshotBrowserVersion>();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT v.project_id,v.schedule_version_id,v.name,v.source_schema_version,v.source_reference,
                   v.request_content_sha256,v.created_at_utc
            FROM ScheduleVersions v
            JOIN Projects p ON p.project_id=v.project_id AND p.data_origin='Synthetic/Test'
            WHERE v.project_id=$project
            ORDER BY v.created_at_utc,v.schedule_version_id;
            """;
        command.Parameters.AddWithValue("$project", Id(projectId));
        using var reader = command.ExecuteReader();
        var rows = new List<SnapshotBrowserVersion>();
        while (reader.Read()) rows.Add(new(Guid.Parse(reader.GetString(0)), Guid.Parse(reader.GetString(1)), reader.GetString(2),
            reader.GetString(3), reader.GetString(4), reader.GetString(5), ParseInstant(reader.GetString(6))));
        return rows.AsReadOnly();
    }

    public IReadOnlyList<SnapshotBrowserRun> ListRuns(Guid projectId, Guid scheduleVersionId)
    {
        var opened = Open(); using var connection = opened.Connection; int schema = opened.SchemaVersion;
        if (schema == 0) return Array.Empty<SnapshotBrowserRun>();
        using var command = connection.CreateCommand();
        command.CommandText = RunSelect + " WHERE r.project_id=$project AND r.schedule_version_id=$version ORDER BY r.started_at_utc,r.run_id;";
        command.Parameters.AddWithValue("$project", Id(projectId));
        command.Parameters.AddWithValue("$version", Id(scheduleVersionId));
        using var reader = command.ExecuteReader();
        var rows = new List<SnapshotBrowserRun>();
        while (reader.Read()) rows.Add(ReadRun(reader));
        return rows.AsReadOnly();
    }

    public SnapshotBrowserRunDetail? ReadRun(Guid projectId, Guid scheduleVersionId, Guid runId)
    {
        var opened = Open(); using var connection = opened.Connection; int schema = opened.SchemaVersion;
        if (schema == 0) return null;
        using var command = connection.CreateCommand();
        command.CommandText = RunSelect + " WHERE r.project_id=$project AND r.schedule_version_id=$version AND r.run_id=$run;";
        command.Parameters.AddWithValue("$project", Id(projectId));
        command.Parameters.AddWithValue("$version", Id(scheduleVersionId));
        command.Parameters.AddWithValue("$run", Id(runId));
        using var reader = command.ExecuteReader();
        if (!reader.Read()) return null;
        var run = ReadRun(reader);
        string? json = reader.IsDBNull(14) ? null : reader.GetString(14);
        string? warning = ValidateResultEnvelope(run, json);
        return new(run, json, ReadDiagnosticSummary(json), warning);
    }

    public IReadOnlyList<F1WeeklySnapshotRecord> ListF1Snapshots(Guid projectId)
    {
        var opened = Open(); using var connection = opened.Connection; int schema = opened.SchemaVersion;
        if (schema < 3) return Array.Empty<F1WeeklySnapshotRecord>();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT f.f1_snapshot_id,f.project_id,f.v0_schedule_version_id,f.cycle_number,f.revision_number,
                   f.cutoff_utc,f.data_date_utc,f.time_zone_id,f.utc_offset_minutes,f.approved_by,f.approved_at_utc,
                   f.confirmed_fact_ids_json,f.canonical_input_json,f.input_overlay_sha256,f.result_json,f.core_output_hash,
                   f.prior_f1_snapshot_id
            FROM F1WeeklySnapshots f
            JOIN Projects p ON p.project_id=f.project_id AND p.data_origin='Synthetic/Test'
            WHERE f.project_id=$project
            ORDER BY f.cycle_number,f.revision_number;
            """;
        command.Parameters.AddWithValue("$project", Id(projectId));
        using var reader = command.ExecuteReader();
        var rows = new List<F1WeeklySnapshotRecord>();
        while (reader.Read())
        {
            rows.Add(new(
                Guid.Parse(reader.GetString(0)),
                Guid.Parse(reader.GetString(1)),
                Guid.Parse(reader.GetString(2)),
                reader.GetInt32(3),
                reader.GetInt32(4),
                ParseInstant(reader.GetString(5)),
                ParseInstant(reader.GetString(6)),
                reader.GetString(7),
                reader.GetInt32(8),
                reader.GetString(9),
                ParseInstant(reader.GetString(10)),
                reader.GetString(11),
                reader.GetString(12),
                reader.GetString(13),
                reader.GetString(14),
                reader.GetString(15),
                reader.IsDBNull(16) ? null : Guid.Parse(reader.GetString(16))));
        }
        return rows.AsReadOnly();
    }

    private static readonly string RunSelect = """
        SELECT r.run_id,r.project_id,r.schedule_version_id,r.outcome,r.engine_version,r.started_at_utc,r.completed_at_utc,
               r.error_type,r.error_message,cr.result_schema_version,cr.calculation_status,cr.input_hash,cr.core_output_hash,
               cr.created_at_utc,cr.result_json
        FROM CalculationRuns r
        JOIN ScheduleVersions v ON v.project_id=r.project_id AND v.schedule_version_id=r.schedule_version_id
        JOIN Projects p ON p.project_id=v.project_id AND p.data_origin='Synthetic/Test'
        LEFT JOIN CalculationResults cr ON cr.run_id=r.run_id
        """;

    private static SnapshotBrowserRun ReadRun(SqliteDataReader reader) => new(
        Guid.Parse(reader.GetString(1)), Guid.Parse(reader.GetString(2)), Guid.Parse(reader.GetString(0)), reader.GetString(3),
        NullableString(reader, 4), ParseInstant(reader.GetString(5)), ParseInstant(reader.GetString(6)), NullableString(reader, 7),
        NullableString(reader, 8), NullableString(reader, 9), NullableString(reader, 10), NullableString(reader, 11),
        NullableString(reader, 12), reader.IsDBNull(13) ? null : ParseInstant(reader.GetString(13)));

    private (SqliteConnection Connection, int SchemaVersion) Open()
    {
        if (!File.Exists(path)) throw new FileNotFoundException("所选SQLite文件不存在；只读浏览不会创建文件。", path);
        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadOnly,
            Cache = SqliteCacheMode.Private,
            Pooling = false,
            ForeignKeys = true,
            DefaultTimeout = 3
        };
        var connection = new SqliteConnection(builder.ToString());
        try
        {
            connection.Open();
            using (var check = connection.CreateCommand())
            {
                check.CommandText = "PRAGMA quick_check(1);";
                var result = Convert.ToString(check.ExecuteScalar(), CultureInfo.InvariantCulture);
                if (!string.Equals(result, "ok", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("SQLite quick_check未通过：" + result);
            }
            int version;
            using (var command = connection.CreateCommand())
            {
                command.CommandText = "PRAGMA user_version;";
                version = Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
            }
            if (version == 0)
            {
                using var command = connection.CreateCommand();
                command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%';";
                if (Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture) == 0) return (connection, 0);
                throw new InvalidDataException("数据库没有ScheduleDesk Schema版本标记，无法安全浏览。");
            }
            if (version is not (1 or 2 or 3)) throw new InvalidDataException($"不支持SQLite Schema版本 {version}；当前只读浏览器支持Schema v1/v2/v3。");
            using (var command = connection.CreateCommand())
            {
                command.CommandText = """
                    SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name IN
                    ('Projects','ScheduleVersions','CalculationRuns','CalculationResults');
                    """;
                if (Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture) != 4)
                    throw new InvalidDataException("数据库缺少ScheduleDesk Schema v1所需表。");
            }
            return (connection, version);
        }
        catch { connection.Dispose(); throw; }
    }

    private static string? ValidateResultEnvelope(SnapshotBrowserRun run, string? json)
    {
        bool needs = run.Outcome is "Computed" or "Blocked";
        if (needs && json is null) return "数据完整性提示：该运行状态应有Result，但数据库中没有对应Result记录。";
        if (!needs && json is not null) return "数据完整性提示：InputRejected/Failed记录不应包含正式Result。";
        if (json is null) return null;
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            string? project = StringProperty(root, "projectId");
            string? version = StringProperty(root, "scheduleVersionId");
            string? status = StringProperty(root, "calculationStatus");
            string? schema = StringProperty(root, "resultSchemaVersion");
            if (!Guid.TryParse(project, out var projectId) || projectId != run.ProjectId ||
                !Guid.TryParse(version, out var versionId) || versionId != run.ScheduleVersionId ||
                !string.Equals(status, run.ResultStatus, StringComparison.Ordinal) ||
                !string.Equals(schema, run.ResultSchemaVersion, StringComparison.Ordinal))
                return "数据完整性提示：保存的Result身份、状态或Schema与当前Project/Version/Run不一致。";
            if (run.ResultStatus != run.Outcome || string.IsNullOrWhiteSpace(run.InputHash) || string.IsNullOrWhiteSpace(run.CoreOutputHash))
                return "数据完整性提示：CalculationRun与Result状态或Hash元数据不一致。";
            return null;
        }
        catch (JsonException) { return "数据完整性提示：保存的Result JSON无法解析。"; }
    }

    private static string? ReadDiagnosticSummary(string? json)
    {
        if (json is null) return null;
        try
        {
            using var document = JsonDocument.Parse(json);
            if (!document.RootElement.TryGetProperty("diagnostics", out var diagnostics) || diagnostics.ValueKind != JsonValueKind.Array)
                return "此Result未提供diagnostics数组。";
            if (diagnostics.GetArrayLength() == 0) return "无诊断。";
            return JsonSerializer.Serialize(diagnostics, new JsonSerializerOptions { WriteIndented = true });
        }
        catch (JsonException) { return "诊断无法读取：Result JSON格式无效。"; }
    }

    private static string? StringProperty(JsonElement element, string key) =>
        element.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    private static string? NullableString(SqliteDataReader reader, int ordinal) => reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);
    private static string Id(Guid id) => id.ToString("D").ToLowerInvariant();
    private static DateTimeOffset ParseInstant(string value) => DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
}

public sealed class SqliteSnapshotHistoryReaderFactory : ISnapshotHistoryReaderFactory
{
    public ISnapshotHistoryReader OpenExistingReadOnly(string databasePath) => new SqliteSnapshotHistoryReader(databasePath);
}
