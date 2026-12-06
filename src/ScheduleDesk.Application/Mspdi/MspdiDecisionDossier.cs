using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ScheduleDesk.Application.Mspdi;

public sealed record MspdiDecisionDossier(string SchemaVersion, string SourceFileName, string SourceSha256,
    string SourceFormat, string RuleVersion, string GeneratorVersion, bool Executable, bool Approved,
    MspdiOverallPreflightGate OverallGate, IReadOnlyList<MspdiDecisionRecord> Decisions);

public sealed record MspdiDecisionRecord(string DecisionKey, string RuleId, string? SourceTaskUid,
    string FieldPath, string? RawValue, string SourceStatus, string MappingStatus, string Reason,
    string RecommendedDecision, string ApprovalStatus);

public static class MspdiDecisionDossierWriter
{
    public const string RuleVersion = "MSPDI-MAPPING-RULES-1";
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.Default,
        Converters = { new JsonStringEnumConverter() }
    };

    public static byte[] CreateJson(MspdiPreflightResult source, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        cancellationToken.ThrowIfCancellationRequested();
        var records = new List<MspdiDecisionRecord>();
        foreach (var diagnostic in source.Diagnostics)
        {
            cancellationToken.ThrowIfCancellationRequested();
            records.Add(Create(source, diagnostic.RuleId, diagnostic.SourceTaskUid, diagnostic.FieldPath,
                diagnostic.Message, "核查并处理源数据诊断后重新预检。", "Source", diagnostic.Severity.ToString()));
        }
        foreach (var finding in source.MappingAnalysis.Findings)
        {
            cancellationToken.ThrowIfCancellationRequested();
            records.Add(Create(source, finding.RuleId, finding.SourceTaskUid, finding.FieldPath,
                finding.Basis, finding.RequiredDecision, "Mapping", finding.Status.ToString(), finding.RawValue));
        }
        var dossier = new MspdiDecisionDossier("1", source.FileName, source.SourceSha256, source.SourceFormat,
            RuleVersion, "ScheduleDesk MSPDI Decision Dossier", false, false, source.OverallGate,
            records.OrderBy(x => x.DecisionKey, StringComparer.Ordinal).ToArray());
        return JsonSerializer.SerializeToUtf8Bytes(dossier, JsonOptions);
    }

    public static Task WriteNewAsync(string path, MspdiPreflightResult source, CancellationToken cancellationToken = default)
        => WriteCoreAsync(path, source, afterStagingFlush: null, cancellationToken);

    // Test-only deterministic hook: invoked after actual bytes are written and flushed to staging.
    // Never expose this via production UI or application services.
    internal static Task WriteNewWithStagingHookAsync(string path, MspdiPreflightResult source,
        Func<string, CancellationToken, Task> afterStagingFlush, CancellationToken cancellationToken = default)
        => WriteCoreAsync(path, source, afterStagingFlush ?? throw new ArgumentNullException(nameof(afterStagingFlush)), cancellationToken);

    private static async Task WriteCoreAsync(string path, MspdiPreflightResult source,
        Func<string, CancellationToken, Task>? afterStagingFlush, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string fullPath = Path.GetFullPath(path);
        if (string.Equals(fullPath, Path.GetFullPath(source.FileName), StringComparison.OrdinalIgnoreCase))
            throw new IOException("案卷输出路径不能覆盖预检源文件。");
        if (string.Equals(Path.GetExtension(fullPath), ".sqlite", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(Path.GetExtension(fullPath), ".sqlite3", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(Path.GetExtension(fullPath), ".db", StringComparison.OrdinalIgnoreCase))
            throw new IOException("案卷不得写入 SQLite/数据库文件。");
        byte[] bytes = CreateJson(source, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        string directory = Path.GetDirectoryName(fullPath) ?? throw new IOException("无效的输出目录。");
        string staging = Path.Combine(directory, "." + Path.GetFileName(fullPath) + "." + Guid.NewGuid().ToString("N") + ".tmp");
        Exception? primaryError = null;
        try
        {
            await using (var stream = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536,
                FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
                if (afterStagingFlush is not null)
                    await afterStagingFlush(staging, cancellationToken).ConfigureAwait(false);
            }
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(staging, fullPath, overwrite: false);
        }
        catch (Exception ex)
        {
            primaryError = ex;
            throw;
        }
        finally
        {
            if (File.Exists(staging))
            {
                try { File.Delete(staging); }
                catch (Exception cleanupError) when (primaryError is not null &&
                    cleanupError is IOException or UnauthorizedAccessException)
                {
                    // Preserve the original failure, but retain cleanup evidence for diagnosis.
                    primaryError!.Data["StagingCleanupException"] = cleanupError.ToString();
                }
            }
        }
    }

    private static MspdiDecisionRecord Create(MspdiPreflightResult source, string rule, string? uid, string path,
        string reason, string recommendation, string sourceStatus, string mappingStatus, string? raw = null)
    {
        string canonical = string.Join("\n", source.SourceSha256, RuleVersion, uid ?? "<null>", path, rule, sourceStatus, mappingStatus);
        string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))).ToLowerInvariant();
        return new(key, rule, uid, path, raw, sourceStatus, mappingStatus, reason, recommendation, "Unreviewed");
    }
}
