using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml;

namespace ScheduleDesk.Scheduling;

public sealed record P2BWorkInterval(
    long StartUtcEpochSeconds,
    long EndUtcEpochSeconds);

public sealed record P2BCalendarProfile(
    string CalendarId,
    bool Is7Day,
    bool IsContinuous24h,
    IReadOnlyList<P2BWorkInterval>? ResolvedWorkIntervals = null);

public sealed record P2BActualTaskInput(
    string TaskId,
    string Name,
    long BaselineDurationSeconds,
    bool IsMilestone,
    bool CalendarIs7Day,
    DateTimeOffset? ContractDate = null,
    DateTimeOffset? ApprovedPlanDate = null,
    DateTimeOffset? InternalTargetDate = null,
    string CalendarId = "CAL-DEFAULT",
    bool CalendarIsContinuous24h = false);

public sealed record P2BActualLinkInput(
    string PredecessorTaskId,
    string SuccessorTaskId,
    long LagSeconds = 0,
    string RelationType = "FS",
    string LagCalendarId = "CAL-DEFAULT");

public sealed record P2BActualFactInput(
    string FactId,
    string TaskId,
    string ActivityStatus, // NotStarted, InProgress, Completed
    DateTimeOffset? ActualStart,
    DateTimeOffset? ActualFinish,
    long RemainingDurationSeconds,
    DateTimeOffset ObservedAtUtc,
    DateTimeOffset ReportedAtUtc,
    DateTimeOffset? ConfirmedAtUtc = null,
    bool PartialHandover = false,
    bool ResourceLocked = false,
    string? ConfirmedBy = null);

public sealed record P2BScheduleOptions(
    string TimeZoneId,
    int UtcOffsetMinutes,
    DateTimeOffset ExclusiveCutoffLocal,
    DateTimeOffset DataDateLocal,
    bool RetainedLogic = true,
    string RulesVersion = "P2B-ACTUALS-1.0.0",
    IReadOnlyList<P2BCalendarProfile>? Calendars = null,
    DateTimeOffset? ProjectEarliestStartLocal = null);

public sealed record P2BTaskScheduleResult(
    string TaskId,
    string Name,
    string EffectiveStatus,
    DateTimeOffset EarlyStart,
    DateTimeOffset EarlyFinish,
    long RemainingDurationSeconds,
    bool IsOutOfSequence,
    bool PartialHandoverNotComplete,
    bool ResourceLocked,
    IReadOnlyList<string> DrivingPredecessors,
    DateTimeOffset? ContractDate,
    DateTimeOffset? ApprovedPlanDate,
    DateTimeOffset? InternalTargetDate);

public sealed record P2BCalculationOutcome(
    string Status, // Computed, Blocked, Rejected
    string? DiagnosticCode,
    string? DiagnosticMessage,
    string CanonicalInputJson,
    string InputOverlaySha256,
    string CoreOutputHash,
    DateTimeOffset ExclusiveCutoffUtc,
    DateTimeOffset DataDateUtc,
    IReadOnlyList<P2BTaskScheduleResult> Tasks,
    string ResultJson);

internal sealed record P2BCanonicalPayload(
    string rulesVersion,
    string timeZoneId,
    int utcOffsetMinutes,
    DateTimeOffset exclusiveCutoffUtc,
    DateTimeOffset dataDateUtc,
    bool retainedLogic,
    IReadOnlyList<P2BCalendarProfile>? calendars,
    IReadOnlyList<P2BActualTaskInput> tasks,
    IReadOnlyList<P2BActualLinkInput> links,
    IReadOnlyList<P2BActualFactInput> confirmedFacts,
    DateTimeOffset? projectEarliestStartUtc = null);

internal sealed class CalendarExhaustedException(string message) : InvalidOperationException(message);

/// <summary>Opt-in P2-B deterministic CPM engine supporting Actuals, exclusive Data Date cutoff, resolvedWorkIntervals, and canonical replay.</summary>
public static class P2BActualsCpmEngine
{
    public static long ParseIso8601DurationSeconds(string isoDuration)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(isoDuration);
        var ts = XmlConvert.ToTimeSpan(isoDuration);
        if (ts.Ticks < 0 || ts.Ticks % TimeSpan.TicksPerSecond != 0)
            throw new InvalidDataException($"Unsupported or fractional MSPDI duration: {isoDuration}");
        return (long)ts.TotalSeconds;
    }

    public static (DateTimeOffset ExclusiveMondayCutoff, DateTimeOffset MondayDataDate) ComputeDefaultWeeklyBoundary(DateTimeOffset referenceDate, int utcOffsetMinutes)
    {
        var offset = TimeSpan.FromMinutes(utcOffsetMinutes);
        var local = referenceDate.ToOffset(offset);
        int daysToNextMonday = ((int)DayOfWeek.Monday - (int)local.DayOfWeek + 7) % 7;
        if (daysToNextMonday == 0) daysToNextMonday = 7;
        var nextMonday = local.Date.AddDays(daysToNextMonday);
        var boundary = new DateTimeOffset(nextMonday.Year, nextMonday.Month, nextMonday.Day, 0, 0, 0, offset);
        return (boundary, boundary);
    }

    public static (DateTimeOffset InclusiveEnd, DateTimeOffset ExclusiveEnd) ComputeCalendarDayBoundary(DateTimeOffset day1Start, int calendarDays)
    {
        if (calendarDays < 1) throw new ArgumentOutOfRangeException(nameof(calendarDays));
        var inclusive = day1Start.Date.AddDays(calendarDays - 1);
        var exclusive = day1Start.Date.AddDays(calendarDays);
        return (
            new DateTimeOffset(inclusive.Year, inclusive.Month, inclusive.Day, 0, 0, 0, day1Start.Offset),
            new DateTimeOffset(exclusive.Year, exclusive.Month, exclusive.Day, 0, 0, 0, day1Start.Offset));
    }

    public static P2BCalculationOutcome RecalculateFromCanonicalInputJson(string canonicalInputJson)
    {
        var p = JsonSerializer.Deserialize<P2BCanonicalPayload>(canonicalInputJson)
            ?? throw new InvalidDataException("Invalid canonical P2-B input JSON.");
        var offset = TimeSpan.FromMinutes(p.utcOffsetMinutes);
        var opts = new P2BScheduleOptions(
            p.timeZoneId,
            p.utcOffsetMinutes,
            p.exclusiveCutoffUtc.ToOffset(offset),
            p.dataDateUtc.ToOffset(offset),
            p.retainedLogic,
            p.rulesVersion,
            p.calendars,
            p.projectEarliestStartUtc?.ToOffset(offset));
        return Calculate(p.tasks, p.links, p.confirmedFacts, opts);
    }

    public static P2BCalculationOutcome Calculate(
        IReadOnlyList<P2BActualTaskInput> tasks,
        IReadOnlyList<P2BActualLinkInput> links,
        IReadOnlyList<P2BActualFactInput> confirmedFacts,
        P2BScheduleOptions options)
    {
        var offset = TimeSpan.FromMinutes(options.UtcOffsetMinutes);
        var exclusiveCutoffUtc = options.ExclusiveCutoffLocal.ToUniversalTime();
        var dataDateUtc = options.DataDateLocal.ToUniversalTime();
        var earliestStartUtc = options.ProjectEarliestStartLocal?.ToUniversalTime();

        var orderedTasks = tasks.OrderBy(t => t.TaskId, StringComparer.Ordinal).ToList();
        var orderedLinks = links.OrderBy(l => l.PredecessorTaskId, StringComparer.Ordinal).ThenBy(l => l.SuccessorTaskId, StringComparer.Ordinal).ToList();
        var orderedFacts = confirmedFacts.OrderBy(f => f.TaskId, StringComparer.Ordinal).ThenBy(f => f.FactId, StringComparer.Ordinal).ToList();
        var orderedCals = options.Calendars?.OrderBy(c => c.CalendarId, StringComparer.Ordinal).ToList();

        string canonicalInputJson = JsonSerializer.Serialize(new P2BCanonicalPayload(
            options.RulesVersion, options.TimeZoneId, options.UtcOffsetMinutes,
            exclusiveCutoffUtc, dataDateUtc, options.RetainedLogic, orderedCals,
            orderedTasks, orderedLinks, orderedFacts, earliestStartUtc));
        string inputSha = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonicalInputJson)));

        if (options.TimeZoneId != "Asia/Shanghai" || options.UtcOffsetMinutes != 480)
            return Blocked("P2B_UNSUPPORTED_TIMEZONE", $"Unsupported timezone profile: {options.TimeZoneId} ({options.UtcOffsetMinutes}).", canonicalInputJson, inputSha, exclusiveCutoffUtc, dataDateUtc);
        if (dataDateUtc < exclusiveCutoffUtc)
            return Reject("P2B_INVALID_DATA_DATE", "Data Date cannot precede exclusive cutoff.", canonicalInputJson, inputSha, exclusiveCutoffUtc, dataDateUtc);

        foreach (var l in orderedLinks)
        {
            if (!string.Equals(l.RelationType, "FS", StringComparison.Ordinal))
                return Blocked("P2B_UNSUPPORTED_RELATION", $"Unsupported relation type {l.RelationType}; P2-B supports FS only.", canonicalInputJson, inputSha, exclusiveCutoffUtc, dataDateUtc);
            if (l.LagSeconds < 0)
                return Blocked("P2B_NEGATIVE_LAG", $"Negative lag {l.LagSeconds}s is unsupported.", canonicalInputJson, inputSha, exclusiveCutoffUtc, dataDateUtc);
        }

        var calMap = orderedCals?.ToDictionary(c => c.CalendarId, StringComparer.Ordinal)
            ?? new Dictionary<string, P2BCalendarProfile>(StringComparer.Ordinal);
        if (orderedCals is not null && orderedCals.Count > 0)
        {
            foreach (var t in orderedTasks)
                if (!calMap.ContainsKey(t.CalendarId))
                    return Blocked("P2B_UNKNOWN_CALENDAR", $"Task {t.TaskId} references undeclared calendarId '{t.CalendarId}'.", canonicalInputJson, inputSha, exclusiveCutoffUtc, dataDateUtc);
            foreach (var l in orderedLinks)
                if (!calMap.ContainsKey(l.LagCalendarId))
                    return Blocked("P2B_UNKNOWN_CALENDAR", $"Link {l.PredecessorTaskId}->{l.SuccessorTaskId} references undeclared lagCalendarId '{l.LagCalendarId}'.", canonicalInputJson, inputSha, exclusiveCutoffUtc, dataDateUtc);
        }

        var factMap = new Dictionary<string, P2BActualFactInput>(StringComparer.Ordinal);
        foreach (var f in orderedFacts)
        {
            if (f.RemainingDurationSeconds < 0)
                return Reject("P2B_NEGATIVE_REMAINING", $"Task {f.TaskId} has negative remaining duration.", canonicalInputJson, inputSha, exclusiveCutoffUtc, dataDateUtc);
            if (f.ObservedAtUtc.ToUniversalTime() >= exclusiveCutoffUtc)
                return Reject("P2B_LATE_OR_FUTURE_ACTUAL", $"Task {f.TaskId} observedAtUtc >= exclusive cutoff.", canonicalInputJson, inputSha, exclusiveCutoffUtc, dataDateUtc);
            if (f.ActualStart.HasValue && f.ActualStart.Value.ToUniversalTime() >= exclusiveCutoffUtc)
                return Reject("P2B_LATE_OR_FUTURE_ACTUAL", $"Task {f.TaskId} actualStart >= exclusive cutoff.", canonicalInputJson, inputSha, exclusiveCutoffUtc, dataDateUtc);
            if (f.ActualFinish.HasValue && f.ActualFinish.Value.ToUniversalTime() >= exclusiveCutoffUtc)
                return Reject("P2B_LATE_OR_FUTURE_ACTUAL", $"Task {f.TaskId} actualFinish >= exclusive cutoff.", canonicalInputJson, inputSha, exclusiveCutoffUtc, dataDateUtc);
            if (f.ActualStart.HasValue && f.ActualFinish.HasValue && f.ActualFinish.Value < f.ActualStart.Value)
                return Reject("P2B_INVALID_ACTUAL_ORDER", $"Task {f.TaskId} actualFinish precedes actualStart.", canonicalInputJson, inputSha, exclusiveCutoffUtc, dataDateUtc);
            if (f.ActivityStatus == "Completed" && (!f.ActualStart.HasValue || !f.ActualFinish.HasValue || f.RemainingDurationSeconds != 0))
                return Reject("P2B_INVALID_COMPLETED_FACT", $"Completed task {f.TaskId} must have actualStart, actualFinish, and 0 remaining duration.", canonicalInputJson, inputSha, exclusiveCutoffUtc, dataDateUtc);
            if (f.ActivityStatus == "InProgress" && !f.ActualStart.HasValue)
                return Reject("P2B_INVALID_INPROGRESS_FACT", $"InProgress task {f.TaskId} requires actualStart.", canonicalInputJson, inputSha, exclusiveCutoffUtc, dataDateUtc);
            factMap[f.TaskId] = f;
        }

        var taskMap = orderedTasks.ToDictionary(t => t.TaskId, StringComparer.Ordinal);
        var preds = orderedTasks.ToDictionary(t => t.TaskId, _ => new List<P2BActualLinkInput>(), StringComparer.Ordinal);
        var succs = orderedTasks.ToDictionary(t => t.TaskId, _ => new List<P2BActualLinkInput>(), StringComparer.Ordinal);
        var indeg = orderedTasks.ToDictionary(t => t.TaskId, _ => 0, StringComparer.Ordinal);
        foreach (var l in orderedLinks)
        {
            if (!taskMap.ContainsKey(l.PredecessorTaskId) || !taskMap.ContainsKey(l.SuccessorTaskId))
                return Reject("P2B_UNKNOWN_LINK_TASK", "Link references unknown task.", canonicalInputJson, inputSha, exclusiveCutoffUtc, dataDateUtc);
            preds[l.SuccessorTaskId].Add(l);
            succs[l.PredecessorTaskId].Add(l);
            indeg[l.SuccessorTaskId]++;
        }

        var queue = new Queue<string>(indeg.Where(kv => kv.Value == 0).Select(kv => kv.Key).OrderBy(x => x, StringComparer.Ordinal));
        var topo = new List<string>(orderedTasks.Count);
        while (queue.Count > 0)
        {
            string u = queue.Dequeue();
            topo.Add(u);
            foreach (var edge in succs[u])
            {
                indeg[edge.SuccessorTaskId]--;
                if (indeg[edge.SuccessorTaskId] == 0) queue.Enqueue(edge.SuccessorTaskId);
            }
        }
        if (topo.Count != orderedTasks.Count)
            return Blocked("P2B_CYCLE_DETECTED", "Dependency network contains a cycle; CPM calculation blocked.", canonicalInputJson, inputSha, exclusiveCutoffUtc, dataDateUtc);

        var esMap = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
        var efMap = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
        var driversMap = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var oosTasks = new List<string>();
        DateTimeOffset floorLocal = options.ProjectEarliestStartLocal.HasValue && options.ProjectEarliestStartLocal.Value > options.DataDateLocal
            ? options.ProjectEarliestStartLocal.Value
            : options.DataDateLocal;

        try
        {
            foreach (string id in topo)
            {
                var t = taskMap[id];
                calMap.TryGetValue(t.CalendarId, out var calProf);
                bool is7Day = calProf is not null ? calProf.Is7Day : t.CalendarIs7Day;
                bool is24h = calProf is not null ? calProf.IsContinuous24h : t.CalendarIsContinuous24h;

                factMap.TryGetValue(id, out var fact);
                string status = fact?.ActivityStatus ?? "NotStarted";
                long remSec = fact is not null ? fact.RemainingDurationSeconds : t.BaselineDurationSeconds;

                bool isOos = false;
                if (status is "InProgress" or "Completed")
                {
                    foreach (var pEdge in preds[id])
                    {
                        string pStatus = factMap.TryGetValue(pEdge.PredecessorTaskId, out var pf) ? pf.ActivityStatus : "NotStarted";
                        if (pStatus != "Completed") { isOos = true; break; }
                    }
                }
                if (isOos) oosTasks.Add(id);

                if (status == "Completed")
                {
                    esMap[id] = fact!.ActualStart!.Value.ToOffset(offset);
                    efMap[id] = fact.ActualFinish!.Value.ToOffset(offset);
                    driversMap[id] = [];
                    continue;
                }

                DateTimeOffset maxPredBound = floorLocal;
                var drivers = new List<string>();
                foreach (var pEdge in preds[id])
                {
                    calMap.TryGetValue(pEdge.LagCalendarId, out var lagProf);
                    bool lag7Day = lagProf is not null ? lagProf.Is7Day : true;
                    bool lag24h = lagProf is not null ? lagProf.IsContinuous24h : true;
                    var bound = AdvanceWork(efMap[pEdge.PredecessorTaskId], pEdge.LagSeconds, lag7Day, lag24h, lagProf?.ResolvedWorkIntervals);
                    if (bound > maxPredBound)
                    {
                        maxPredBound = bound;
                        drivers.Clear();
                        drivers.Add(pEdge.PredecessorTaskId);
                    }
                    else if (bound == maxPredBound && bound > floorLocal)
                    {
                        drivers.Add(pEdge.PredecessorTaskId);
                    }
                }

                if (status == "InProgress")
                {
                    esMap[id] = fact!.ActualStart!.Value.ToOffset(offset);
                    var remStart = options.RetainedLogic && maxPredBound > floorLocal ? maxPredBound : floorLocal;
                    efMap[id] = AdvanceWork(remStart, remSec, is7Day, is24h, calProf?.ResolvedWorkIntervals);
                }
                else
                {
                    esMap[id] = maxPredBound;
                    efMap[id] = AdvanceWork(maxPredBound, remSec, is7Day, is24h, calProf?.ResolvedWorkIntervals);
                }
                driversMap[id] = drivers.Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal).ToList();
            }
        }
        catch (CalendarExhaustedException ex)
        {
            return Blocked("P2B_CALENDAR_COVERAGE_EXHAUSTED", ex.Message, canonicalInputJson, inputSha, exclusiveCutoffUtc, dataDateUtc);
        }

        var results = topo.Select(id =>
        {
            var t = taskMap[id];
            factMap.TryGetValue(id, out var fact);
            string effStatus = fact?.ActivityStatus ?? "NotStarted";
            long remSec = fact is not null ? fact.RemainingDurationSeconds : t.BaselineDurationSeconds;
            bool partialHandover = fact?.PartialHandover == true && effStatus != "Completed";
            return new P2BTaskScheduleResult(
                id, t.Name, effStatus, esMap[id], efMap[id], remSec,
                oosTasks.Contains(id), partialHandover, fact?.ResourceLocked == true,
                driversMap[id], t.ContractDate, t.ApprovedPlanDate, t.InternalTargetDate);
        }).OrderBy(r => r.TaskId, StringComparer.Ordinal).ToList();

        string? diagCode = oosTasks.Count > 0 ? "P2B_OUT_OF_SEQUENCE_RETAINED" : null;
        string? diagMsg = oosTasks.Count > 0 ? $"Out-of-sequence work detected on tasks [{string.Join(",", oosTasks)}]; retained logic applied." : null;
        string resultJson = JsonSerializer.Serialize(new { status = "Computed", rulesVersion = options.RulesVersion, diagCode, diagMsg, exclusiveCutoffUtc, dataDateUtc, tasks = results });
        string outHash = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(resultJson)));
        return new P2BCalculationOutcome("Computed", diagCode, diagMsg, canonicalInputJson, inputSha, outHash, exclusiveCutoffUtc, dataDateUtc, results, resultJson);
    }

    internal static DateTimeOffset AdvanceWork(DateTimeOffset start, long seconds, bool is7Day, bool isContinuous24h, IReadOnlyList<P2BWorkInterval>? intervals)
    {
        if (seconds == 0) return start;
        if (intervals is not null && intervals.Count > 0)
        {
            long curEpoch = start.ToUnixTimeSeconds();
            long rem = seconds;
            foreach (var iv in intervals)
            {
                if (iv.EndUtcEpochSeconds <= curEpoch) continue;
                long segStart = Math.Max(curEpoch, iv.StartUtcEpochSeconds);
                long avail = iv.EndUtcEpochSeconds - segStart;
                if (avail <= 0) continue;
                if (rem <= avail)
                    return DateTimeOffset.FromUnixTimeSeconds(segStart + rem).ToOffset(start.Offset);
                rem -= avail;
                curEpoch = iv.EndUtcEpochSeconds;
            }
            throw new CalendarExhaustedException($"Calendar resolvedWorkIntervals exhausted with {rem}s remaining.");
        }
        return AddWorkSeconds(start, seconds, is7Day, isContinuous24h);
    }

    private static DateTimeOffset AddWorkSeconds(DateTimeOffset start, long seconds, bool is7Day, bool isContinuous24h)
    {
        if (seconds == 0) return start;
        if (isContinuous24h && is7Day) return start.AddSeconds(seconds);
        long remaining = seconds;
        var cur = start;
        while (remaining > 0)
        {
            if (!is7Day && cur.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
            {
                cur = new DateTimeOffset(cur.Date.AddDays(1), cur.Offset);
                continue;
            }
            if (isContinuous24h)
            {
                var nextMidnight = new DateTimeOffset(cur.Date.AddDays(1), cur.Offset);
                long avail = (long)(nextMidnight - cur).TotalSeconds;
                long step = Math.Min(remaining, avail);
                cur = cur.AddSeconds(step);
                remaining -= step;
                continue;
            }
            var mStart = new DateTimeOffset(cur.Year, cur.Month, cur.Day, 8, 0, 0, cur.Offset);
            var mEnd = new DateTimeOffset(cur.Year, cur.Month, cur.Day, 12, 0, 0, cur.Offset);
            var aStart = new DateTimeOffset(cur.Year, cur.Month, cur.Day, 13, 0, 0, cur.Offset);
            var aEnd = new DateTimeOffset(cur.Year, cur.Month, cur.Day, 17, 0, 0, cur.Offset);
            if (cur < mStart) cur = mStart;
            if (cur >= mStart && cur < mEnd)
            {
                long avail = (long)(mEnd - cur).TotalSeconds;
                long step = Math.Min(remaining, avail);
                cur = cur.AddSeconds(step);
                remaining -= step;
                if (remaining == 0) break;
            }
            if (cur >= mEnd && cur < aStart) cur = aStart;
            if (cur >= aStart && cur < aEnd)
            {
                long avail = (long)(aEnd - cur).TotalSeconds;
                long step = Math.Min(remaining, avail);
                cur = cur.AddSeconds(step);
                remaining -= step;
                if (remaining == 0) break;
            }
            if (cur >= aEnd)
                cur = new DateTimeOffset(cur.Date.AddDays(1), cur.Offset);
        }
        return cur;
    }

    private static P2BCalculationOutcome Reject(string code, string msg, string canonicalInputJson, string inputSha, DateTimeOffset cutoffUtc, DateTimeOffset dataDateUtc)
    {
        string json = JsonSerializer.Serialize(new { status = "Rejected", code, msg, cutoffUtc, dataDateUtc });
        string outHash = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
        return new P2BCalculationOutcome("Rejected", code, msg, canonicalInputJson, inputSha, outHash, cutoffUtc, dataDateUtc, [], json);
    }

    private static P2BCalculationOutcome Blocked(string code, string msg, string canonicalInputJson, string inputSha, DateTimeOffset cutoffUtc, DateTimeOffset dataDateUtc)
    {
        string json = JsonSerializer.Serialize(new { status = "Blocked", code, msg, cutoffUtc, dataDateUtc });
        string outHash = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
        return new P2BCalculationOutcome("Blocked", code, msg, canonicalInputJson, inputSha, outHash, cutoffUtc, dataDateUtc, [], json);
    }
}
