using System.Text.Json;
using System.Text.Json.Serialization;

namespace ScheduleDesk.Scheduling;

internal sealed class F1InstantConverter : JsonConverter<DateTimeOffset>
{
    public override DateTimeOffset Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
    {
        string? text = reader.TokenType == JsonTokenType.String ? reader.GetString() : null;
        bool offset = text is { Length: >= 6 } && (text[^6] == '+' || text[^6] == '-') && text[^3] == ':';
        if (text is null || (!text.EndsWith('Z') && !offset) || !reader.TryGetDateTimeOffset(out var value) ||
            value.Ticks % TimeSpan.TicksPerSecond != 0)
            throw new JsonException("F1 timestamps require whole seconds and an explicit UTC offset.");
        return value;
    }

    public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value);
}

public sealed record FinishTarget(string TaskId, DateTimeOffset? ContractDate = null,
    DateTimeOffset? ApprovedPlanDate = null, DateTimeOffset? InternalTargetDate = null);
public sealed record MilestoneReportOptions(int SecondsPerWorkingDay, long NearThresholdSeconds = 28800,
    int MaxPaths = 16, int SearchBudget = 8192, IReadOnlyList<FinishTarget>? FinishTargets = null)
{
    internal static readonly JsonSerializerOptions InputFormat = new()
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new F1InstantConverter() }
    };

    public static MilestoneReportOptions FromJson(string json) =>
        JsonSerializer.Deserialize<MilestoneReportOptions>(json, InputFormat) ?? throw new JsonException("Missing report options.");
}
public sealed record DateVariance(string Basis, DateTimeOffset? Target, string State, int? CalendarDays,
    long? WorkingSeconds, decimal? WorkingDays, string WorkingBasis);
public sealed record DrivingLink(string From, string To, long LagSeconds, string LagCalendarId, DateTimeOffset Arrival);
public sealed record ForecastPath(IReadOnlyList<string> TaskIds, DateTimeOffset ChainFinish, long GapSeconds);
public sealed record PathDisplay(IReadOnlyList<ForecastPath> Paths, bool Truncated, int SearchSteps);
public sealed record MilestoneForecast(string TaskId, string Kind, DateTimeOffset ForecastFinish,
    string CalendarId, IReadOnlyList<DateVariance> Variances, IReadOnlyList<DrivingLink> DrivingLinks,
    PathDisplay DrivingPaths, PathDisplay NearPaths, IReadOnlyList<string> Warnings);
public sealed record MilestoneReport(string Status, string? Diagnostic, string? Detail,
    string? InputOverlaySha256, string? CoreOutputHash, MilestoneReportOptions Options,
    IReadOnlyList<MilestoneForecast> Milestones);

/// <summary>Read-only report over a canonical P2-B F1 input. All target dates are supplied inputs.</summary>
public static class MilestoneRiskReport
{
    public static MilestoneReport Analyze(string canonicalInput, MilestoneReportOptions options)
    {
        MilestoneReport Empty(string status, string code, string detail) =>
            new(status, code, detail, null, null, options, []);
        if (options.SecondsPerWorkingDay is < 1 or > 86400 || options.NearThresholdSeconds is < 0 or > 31622400 ||
            options.MaxPaths is < 1 or > 64 || options.SearchBudget is < 1 or > 65536)
            return Empty("Rejected", "P2C_REPORT_OPTIONS", "Invalid day length, threshold, path limit or search budget.");

        P2BCanonicalPayload? input;
        try { input = JsonSerializer.Deserialize<P2BCanonicalPayload>(canonicalInput, MilestoneReportOptions.InputFormat); }
        catch (JsonException ex) { return Empty("Rejected", "P2C_INPUT", ex.Message); }
        if (input?.tasks is null || input.links is null || input.confirmedFacts is null)
            return Empty("Rejected", "P2C_INPUT", "Canonical tasks, links and confirmedFacts are required.");
        if (input.dataDateUtc == default || input.exclusiveCutoffUtc == default)
            return Empty("Rejected", "P2C_INPUT", "An explicit data date and cutoff are required.");
        if (input.tasks.Count > 4096 || input.links.Count > 16384)
            return Empty("Blocked", "P2C_GRAPH_LIMIT", "Report limit is 4096 tasks and 16384 links.");
        if (input.tasks.Any(t => t is null || string.IsNullOrWhiteSpace(t.TaskId) || t.BaselineDurationSeconds < 0 ||
                (t.IsMilestone && t.BaselineDurationSeconds != 0)) ||
            input.tasks.DistinctBy(t => t.TaskId).Count() != input.tasks.Count)
            return Empty("Rejected", "P2C_TASK", "Tasks require unique IDs and valid durations, including zero for milestones.");
        var tasks = input.tasks.ToDictionary(t => t.TaskId);
        if (input.links.Any(l => l is null || string.IsNullOrWhiteSpace(l.PredecessorTaskId) || string.IsNullOrWhiteSpace(l.SuccessorTaskId)) ||
            input.confirmedFacts.Any(f => f is null || string.IsNullOrWhiteSpace(f.TaskId) || !tasks.ContainsKey(f.TaskId) ||
                f.ActivityStatus is not ("Completed" or "InProgress" or "NotStarted")) ||
            input.confirmedFacts.DistinctBy(f => f.TaskId).Count() != input.confirmedFacts.Count)
            return Empty("Rejected", "P2C_NETWORK", "Links or effective confirmed facts are ambiguous or invalid.");
        if (input.confirmedFacts.Any(f => tasks[f.TaskId].IsMilestone && f.RemainingDurationSeconds > 0))
            return Empty("Rejected", "P2C_MILESTONE_WORK", "Milestones cannot carry remaining work.");
        if (input.links.DistinctBy(l => (l.PredecessorTaskId, l.SuccessorTaskId)).Count() != input.links.Count)
            return Empty("Blocked", "P2C_PARALLEL_LINK", "Multiple links between the same task pair are outside this report profile.");
        var calendars = input.calendars ?? [];
        if (calendars.Any(c => c is null || string.IsNullOrWhiteSpace(c.CalendarId) || !ValidIntervals(c.ResolvedWorkIntervals)) ||
            calendars.DistinctBy(c => c.CalendarId).Count() != calendars.Count)
            return Empty("Rejected", "P2C_CALENDAR", "Calendars require unique IDs and ordered, non-overlapping working intervals.");
        if (input.utcOffsetMinutes != 480 || input.timeZoneId != "Asia/Shanghai")
            return Empty("Blocked", "P2B_UNSUPPORTED_TIMEZONE", "Only the established fixed +08:00 F1 profile is supported.");
        if (input.rulesVersion != "P2B-ACTUALS-1.0.0")
            return Empty("Blocked", "P2C_RULES", "Unsupported F1 rules version.");
        if (input.tasks.Any(t => t.BaselineDurationSeconds > 316224000) ||
            input.confirmedFacts.Any(f => f.RemainingDurationSeconds > 316224000) || input.links.Any(l => l.LagSeconds > 316224000))
            return Empty("Blocked", "P2C_DURATION_LIMIT", "Duration and lag must fit the report horizon.");
        var result = P2BActualsCpmEngine.RecalculateFromCanonicalInputJson(canonicalInput);
        MilestoneReport Report(string status, string? code, string? detail, IReadOnlyList<MilestoneForecast> rows) =>
            new(status, code, detail, result.InputOverlaySha256, result.CoreOutputHash, options, rows);
        if (result.Status != "Computed") return Report(result.Status, result.DiagnosticCode, result.DiagnosticMessage, []);

        var targets = options.FinishTargets ?? input.tasks.Where(t => t.IsMilestone).Select(t => new FinishTarget(t.TaskId)).ToArray();
        if (targets.Count == 0) return Report("NoTargets", "P2C_NO_TARGETS", "No milestone or explicit finish endpoint was selected.", []);
        if (targets.Count > 32) return Report("Blocked", "P2C_TARGET_LIMIT", "At most 32 finish targets per report.", []);
        if (targets.Any(t => t is null || string.IsNullOrWhiteSpace(t.TaskId) || !tasks.ContainsKey(t.TaskId)) ||
            targets.DistinctBy(t => t.TaskId).Count() != targets.Count)
            return Report("Rejected", "P2C_TARGET_ID", "Finish targets require unique, known task IDs.", []);
        bool Conflict(DateTimeOffset? a, DateTimeOffset? b) => a.HasValue && b.HasValue && a != b;
        foreach (var target in targets)
        {
            var task = tasks[target.TaskId];
            if (Conflict(target.ContractDate, task.ContractDate) || Conflict(target.ApprovedPlanDate, task.ApprovedPlanDate) ||
                Conflict(target.InternalTargetDate, task.InternalTargetDate))
                return Report("Rejected", "P2C_TARGET_CONFLICT", "Conflicting supplied dates for " + task.TaskId, []);
        }
        var graph = new ForecastGraph(input, result);
        return Report("Computed", result.DiagnosticCode, result.DiagnosticMessage,
            targets.OrderBy(t => t.TaskId, StringComparer.Ordinal).Select(t => graph.Analyze(t, options)).ToArray());
    }

    private static bool ValidIntervals(IReadOnlyList<P2BWorkInterval>? intervals)
    {
        if (intervals is null) return true;
        if (intervals.Count == 0) return false;
        long last = long.MinValue;
        foreach (var interval in intervals)
        {
            if (interval is null || interval.StartUtcEpochSeconds < -62135596800L || interval.EndUtcEpochSeconds > 253402300799L ||
                interval.StartUtcEpochSeconds < last || interval.EndUtcEpochSeconds <= interval.StartUtcEpochSeconds) return false;
            last = interval.EndUtcEpochSeconds;
        }
        return true;
    }
}
