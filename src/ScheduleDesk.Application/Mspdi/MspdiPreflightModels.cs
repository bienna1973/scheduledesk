namespace ScheduleDesk.Application.Mspdi;

public enum MspdiDiagnosticSeverity { Blocking, Warning, Informational }

/// <summary>Source parsing and A2 mapping are deliberately separate status axes.</summary>
public enum MspdiSourceStatus { SourceParseFailed, SourceStructureNotPreviewable, SourcePreviewable }
public enum MspdiMappingStatus { MappingBlocked, MappingNeedsDecision, CandidateOnly }
public enum MspdiTaskKind { ProjectSummary, WbsSummary, LeafTaskCandidate, ExplicitMilestone, UnresolvedTaskKind }
public enum MspdiOverallGateStatus { Blocked, ReviewRequired, PreviewOnly }

public sealed record MspdiSourceGate(int BlockingCount, int WarningCount);
public sealed record MspdiMappingGate(int BlockingCount, int NeedsDecisionCount, int CandidateOnlyCount);

public sealed record MspdiOverallPreflightGate(int SourceBlockingCount, int MappingBlockingCount, int SourceWarningCount,
    MspdiOverallGateStatus Status, bool CanMapToApprovedA2Request)
{
    public static MspdiOverallPreflightGate From(MspdiPreflightResult source, MspdiMappingAnalysis mapping)
    {
        int sourceBlocks = source.Diagnostics.Count(x => x.Severity == MspdiDiagnosticSeverity.Blocking);
        int mapBlocks = mapping.MappingBlockedCount;
        var status = sourceBlocks > 0 || mapBlocks > 0 ? MspdiOverallGateStatus.Blocked :
            mapping.MappingNeedsDecisionCount > 0 ? MspdiOverallGateStatus.ReviewRequired : MspdiOverallGateStatus.PreviewOnly;
        return new(sourceBlocks, mapBlocks, source.WarningCount, status, false);
    }
}

public static class MspdiTaskClassification
{
    public static MspdiTaskKind Classify(MspdiTask task)
    {
        ArgumentNullException.ThrowIfNull(task);
        string? uid = task.SourceUidRaw?.Trim(), summary = task.SummaryRaw?.Trim();
        string? milestone = task.MilestoneRaw?.Trim(), level = task.OutlineLevelRaw?.Trim();
        if (string.IsNullOrEmpty(uid)) return MspdiTaskKind.UnresolvedTaskKind;
        if (uid == "0") return summary == "1" && (level is null or "0") && milestone != "1" ? MspdiTaskKind.ProjectSummary : MspdiTaskKind.UnresolvedTaskKind;
        if (summary == "1") return level != "0" && milestone != "1" ? MspdiTaskKind.WbsSummary : MspdiTaskKind.UnresolvedTaskKind;
        if (summary != "0" || level == "0") return MspdiTaskKind.UnresolvedTaskKind;
        return milestone switch { "1" => MspdiTaskKind.ExplicitMilestone, "0" or null => MspdiTaskKind.LeafTaskCandidate, _ => MspdiTaskKind.UnresolvedTaskKind };
    }
}

public sealed record MspdiSourceField(string? SourceTaskUid, string FieldPath, string FieldName, string? RawValue, int? ChildRecordCount = null);

public sealed record MspdiMappingFinding(
    string RuleId,
    MspdiMappingStatus Status,
    MspdiDiagnosticSeverity Severity,
    string? SourceTaskUid,
    string FieldPath,
    string? RawValue,
    string Basis,
    string RequiredDecision)
{
    public string StatusLabel => Status switch
    {
        MspdiMappingStatus.MappingBlocked => "映射阻断",
        MspdiMappingStatus.MappingNeedsDecision => "映射待决",
        MspdiMappingStatus.CandidateOnly => "候选兼容（非授权）",
        _ => Status.ToString()
    };
}

public sealed record MspdiMappingAnalysis(
    MspdiSourceStatus SourceStatus,
    MspdiMappingStatus? MappingStatus,
    bool CanMapToApprovedA2Request,
    IReadOnlyList<MspdiMappingFinding> Findings)
{
    public int MappingBlockedCount => Findings.Count(x => x.Status == MspdiMappingStatus.MappingBlocked);
    public int CandidateOnlyCount => Findings.Count(x => x.Status == MspdiMappingStatus.CandidateOnly);
    public int MappingNeedsDecisionCount => Findings.Count(x => x.Status == MspdiMappingStatus.MappingNeedsDecision);
}

public static class MspdiMappingStatusLabels
{
    public static string ToChinese(this MspdiMappingStatus status) => status switch
    {
        MspdiMappingStatus.MappingBlocked => "映射阻断",
        MspdiMappingStatus.MappingNeedsDecision => "映射待决",
        MspdiMappingStatus.CandidateOnly => "候选兼容（非授权）",
        _ => status.ToString()
    };
}

public sealed record MspdiDiagnostic(
    string RuleId,
    MspdiDiagnosticSeverity Severity,
    string Message,
    string? SourceTaskUid,
    string FieldPath);

public sealed record MspdiPredecessorLink(
    string? PredecessorUidRaw,
    string? TypeRaw,
    string? TypeLabel,
    string? LinkLagRaw,
    string? LagFormatRaw,
    string? CrossProjectRaw,
    string? CrossProjectNameRaw,
    string FieldPath);

public sealed record MspdiTask(
    string? SourceUidRaw,
    string? SourceIdRaw,
    string? TypeRaw,
    string? NameRaw,
    string? OutlineNumberRaw,
    string? OutlineLevelRaw,
    string? SummaryRaw,
    string? MilestoneRaw,
    string? CalendarUidRaw,
    string? StartRaw,
    string? FinishRaw,
    string? DurationRaw,
    string? ManualRaw,
    string? ManualStartRaw,
    string? ManualFinishRaw,
    string? ConstraintTypeRaw,
    string? ConstraintDateRaw,
    IReadOnlyDictionary<string, string?> OtherPlanningFieldsRaw,
    IReadOnlyList<MspdiPredecessorLink> Predecessors,
    string SourcePath = "");

public sealed record MspdiCalendar(
    string? UidRaw,
    string? NameRaw,
    string? IsBaseCalendarRaw,
    string? BaseCalendarUidRaw,
    IReadOnlyList<string> WorkingTimeRaw,
    string DefinitionXml,
    string FieldPath);

public sealed record MspdiPreflightResult(
    string FileName,
    long FileLength,
    string SourceSha256,
    DateTimeOffset PreviewedAtUtc,
    string SourceFormat,
    string? ProjectNameRaw,
    string? ProjectTitleRaw,
    string? SaveVersionRaw,
    IReadOnlyList<MspdiTask> Tasks,
    IReadOnlyList<MspdiCalendar> Calendars,
    IReadOnlyList<MspdiDiagnostic> Diagnostics,
    bool ParseSucceeded,
    bool StructurePreviewable,
    bool CanMapToApprovedA2Request,
    IReadOnlyDictionary<string, string?>? ProjectPlanningFieldsRaw = null,
    IReadOnlyList<MspdiSourceField>? UnrecognizedFields = null)
{
    private MspdiMappingAnalysis? cachedMappingAnalysis;

    public int BlockingCount => Diagnostics.Count(x => x.Severity == MspdiDiagnosticSeverity.Blocking);
    public int WarningCount => Diagnostics.Count(x => x.Severity == MspdiDiagnosticSeverity.Warning);
    public MspdiSourceGate SourceGate => new(BlockingCount, WarningCount);
    public MspdiMappingGate MappingGate => new(MappingAnalysis.MappingBlockedCount, MappingAnalysis.MappingNeedsDecisionCount, MappingAnalysis.CandidateOnlyCount);
    public MspdiOverallPreflightGate OverallGate => MspdiOverallPreflightGate.From(this, MappingAnalysis);
    public string PreviewState => !ParseSucceeded ? "解析失败" : StructurePreviewable ? "结构可预览" : "解析成功但结构不可预览";
    public string A2State => CanMapToApprovedA2Request ? "可映射" : "不可映射（本轮无获批映射）";
    public MspdiMappingAnalysis MappingAnalysis
    {
        get
        {
            var cached = Volatile.Read(ref cachedMappingAnalysis);
            if (cached is not null) return cached;
            var analyzed = MspdiMappingGapAnalyzer.Analyze(this);
            return Interlocked.CompareExchange(ref cachedMappingAnalysis, analyzed, null) ?? analyzed;
        }
    }

    internal void PrecomputeMappingAnalysis(CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref cachedMappingAnalysis) is not null) return;
        var analyzed = MspdiMappingGapAnalyzer.Analyze(this, cancellationToken);
        Interlocked.CompareExchange(ref cachedMappingAnalysis, analyzed, null);
    }
}

public sealed record MspdiPreflightOptions(
    long MaxFileBytes = 8 * 1024 * 1024,
    long MaxXmlCharacters = 8 * 1024 * 1024,
    int MaxNodes = 100_000,
    int MaxAttributes = 250_000,
    int MaxDepth = 64,
    int MaxValueCharacters = 4_000_000,
    int MaxTasks = 50_000,
    int MaxLinks = 100_000);

public sealed class MspdiPreflightException(string message, Exception? inner = null) : Exception(message, inner);

public interface IMspdiPreflightReader
{
    Task<MspdiPreflightResult> ReadAsync(string path, CancellationToken cancellationToken = default);
}
