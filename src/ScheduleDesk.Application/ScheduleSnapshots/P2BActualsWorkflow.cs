using System.Text.Json;
using System.Text.Json.Nodes;
using ScheduleDesk.Scheduling;

namespace ScheduleDesk.Application.ScheduleSnapshots;

public interface IP2BActualsRepository
{
    BaselineV0Record? GetBaselineV0(Guid projectId);
    ScheduleVersionRecord? GetScheduleVersion(Guid projectId, Guid scheduleVersionId);
    PendingE1FactRecord StagePendingE1Fact(Guid factId, Guid projectId, Guid v0VersionId, string taskId,
        string activityStatus, DateTimeOffset? actualStartUtc, DateTimeOffset? actualFinishUtc,
        long remainingDurationSeconds, bool partialHandoverFlag, DateTimeOffset observedAtUtc, DateTimeOffset reportedAtUtc);
    void ConfirmPendingE1Fact(Guid factId, string confirmedBy, DateTimeOffset confirmedAtUtc);
    void RejectPendingE1Fact(Guid factId, string rejectionReason);
    IReadOnlyList<PendingE1FactRecord> ListE1Facts(Guid projectId, string? factState = null);
    F1WeeklySnapshotRecord ApproveF1WeeklySnapshot(F1SnapshotAdmission admission);
    IReadOnlyList<F1WeeklySnapshotRecord> ListF1WeeklySnapshots(Guid projectId);
}

/// <summary>Authoritative P2-B business workflow: F1 inputs are derived solely from persisted V0 + Confirmed E1 facts within exclusive Monday cutoff.</summary>
public sealed class P2BActualsWorkflow(IP2BActualsRepository repository, IUtcClock? clock = null)
{
    private readonly IUtcClock utcClock = clock ?? new SystemUtcClock();

    public PendingE1FactRecord StageE1(Guid factId, Guid projectId, string taskId, string activityStatus,
        DateTimeOffset? actualStart, DateTimeOffset? actualFinish, long remainingDurationSeconds,
        bool partialHandover, DateTimeOffset observedAt, DateTimeOffset reportedAt)
    {
        var v0 = repository.GetBaselineV0(projectId)
            ?? throw new KeyNotFoundException($"Controlled V0 not found for project {projectId:D}.");
        var v0Ver = repository.GetScheduleVersion(projectId, v0.ScheduleVersionId)
            ?? throw new InvalidDataException($"V0 ScheduleVersion {v0.ScheduleVersionId:D} missing.");
        if (observedAt.ToUniversalTime() > reportedAt.ToUniversalTime())
            throw new InvalidDataException("E1 occurrence observedAt cannot succeed reportedAt.");
        var reqNode = JsonNode.Parse(v0Ver.RequestJson)!.AsObject();
        bool taskExists = reqNode["activities"]!.AsArray().Any(a => a?["taskId"]?.GetValue<string>() == taskId);
        if (!taskExists)
            throw new InvalidDataException($"TaskId '{taskId}' does not belong to Project {projectId:D} V0.");
        return repository.StagePendingE1Fact(factId, projectId, v0.ScheduleVersionId, taskId, activityStatus,
            actualStart?.ToUniversalTime(), actualFinish?.ToUniversalTime(), remainingDurationSeconds,
            partialHandover, observedAt.ToUniversalTime(), reportedAt.ToUniversalTime());
    }

    public void ConfirmE1(Guid factId, string confirmedBy) =>
        repository.ConfirmPendingE1Fact(factId, confirmedBy, utcClock.UtcNow);

    public void RejectE1(Guid factId, string reason) =>
        repository.RejectPendingE1Fact(factId, reason);

    public F1WeeklySnapshotRecord ApproveWeeklyF1Cycle(
        Guid f1SnapshotId,
        Guid projectId,
        int cycleNumber,
        int revisionNumber,
        P2BScheduleOptions options,
        string approvedBy,
        Guid? priorF1SnapshotId = null,
        IReadOnlyDictionary<string, DateTimeOffset?>? contractDates = null,
        IReadOnlyDictionary<string, DateTimeOffset?>? approvedPlanDates = null,
        IReadOnlyDictionary<string, DateTimeOffset?>? internalTargetDates = null)
    {
        var localCut = options.ExclusiveCutoffLocal.ToOffset(TimeSpan.FromMinutes(options.UtcOffsetMinutes));
        if (localCut.DayOfWeek != DayOfWeek.Monday || localCut.TimeOfDay != TimeSpan.Zero)
            throw new InvalidDataException("Exclusive F1 cutoff must be an exact Monday 00:00:00 local boundary.");
        if (options.DataDateLocal.ToUniversalTime() != options.ExclusiveCutoffLocal.ToUniversalTime())
            throw new InvalidDataException("Data Date must equal exclusive Monday cutoff for weekly F1.");
        if (utcClock.UtcNow < options.ExclusiveCutoffLocal.ToUniversalTime())
            throw new InvalidDataException("F1 approval timestamp cannot precede the exclusive Monday cutoff.");

        var v0 = repository.GetBaselineV0(projectId)
            ?? throw new KeyNotFoundException($"Controlled V0 not found for project {projectId:D}.");
        var v0Version = repository.GetScheduleVersion(projectId, v0.ScheduleVersionId)
            ?? throw new InvalidDataException($"V0 ScheduleVersion {v0.ScheduleVersionId:D} missing.");

        var reqNode = JsonNode.Parse(v0Version.RequestJson)!.AsObject();
        if (reqNode["constraints"] is JsonArray cArr && cArr.Count > 0)
            throw new InvalidOperationException("F1 approval blocked/rejected (P2B_UNSUPPORTED_CONSTRAINTS): Non-empty request constraints are not supported in P2-B.");
        var calProfiles = new List<P2BCalendarProfile>();
        var calLookup = new Dictionary<string, P2BCalendarProfile>(StringComparer.Ordinal);
        if (reqNode["calendars"] is JsonArray calsArr)
        {
            foreach (var c in calsArr)
            {
                var co = c!.AsObject();
                string cid = co["calendarId"]!.GetValue<string>();
                bool is7 = co["is7Day"]?.GetValue<bool>() ?? true;
                bool is24 = co["isContinuous24h"]?.GetValue<bool>() ?? false;
                List<P2BWorkInterval>? intervals = null;
                if (co["resolvedWorkIntervals"] is JsonArray ivArr)
                {
                    intervals = new List<P2BWorkInterval>(ivArr.Count);
                    foreach (var iv in ivArr)
                    {
                        var io = iv!.AsObject();
                        long s = io["start"]?["utcEpochSeconds"]?.GetValue<long>() ?? io["startUtcEpochSeconds"]!.GetValue<long>();
                        long e = io["end"]?["utcEpochSeconds"]?.GetValue<long>() ?? io["endUtcEpochSeconds"]!.GetValue<long>();
                        intervals.Add(new P2BWorkInterval(s, e));
                    }
                }
                var prof = new P2BCalendarProfile(cid, is7, is24, intervals);
                calProfiles.Add(prof);
                calLookup[cid] = prof;
            }
        }
        if (options.Calendars is not null)
        {
            foreach (var p in options.Calendars)
            {
                if (!calLookup.ContainsKey(p.CalendarId)) { calProfiles.Add(p); calLookup[p.CalendarId] = p; }
            }
        }

        var tasks = new List<P2BActualTaskInput>();
        foreach (var act in reqNode["activities"]!.AsArray())
        {
            var a = act!.AsObject();
            string tid = a["taskId"]!.GetValue<string>();
            string name = a["name"]?.GetValue<string>() ?? tid;
            long dur = (a["calculationDurationSeconds"] ?? a["durationSeconds"])!.GetValue<long>();
            string nodeKind = a["nodeKind"]?.GetValue<string>() ?? "CpmActivity";
            bool isMs = nodeKind == "Milestone" || (a["isMilestone"]?.GetValue<bool>() ?? (dur == 0));
            string calId = a["calendarId"]?.GetValue<string>() ?? "CAL-DEFAULT";
            bool cal7 = calLookup.TryGetValue(calId, out var cp) ? cp.Is7Day : (a["calendarIs7Day"]?.GetValue<bool>() ?? true);
            bool cal24 = cp is not null ? cp.IsContinuous24h : (a["calendarIsContinuous24h"]?.GetValue<bool>() ?? false);
            tasks.Add(new P2BActualTaskInput(tid, name, dur, isMs, cal7,
                contractDates is not null && contractDates.TryGetValue(tid, out var cd) ? cd : null,
                approvedPlanDates is not null && approvedPlanDates.TryGetValue(tid, out var apd) ? apd : null,
                internalTargetDates is not null && internalTargetDates.TryGetValue(tid, out var itd) ? itd : null,
                calId, cal24));
        }
        var links = new List<P2BActualLinkInput>();
        foreach (var rel in reqNode["relationships"]!.AsArray())
        {
            var r = rel!.AsObject();
            links.Add(new P2BActualLinkInput(
                r["predecessorTaskId"]!.GetValue<string>(),
                r["successorTaskId"]!.GetValue<string>(),
                r["lagSeconds"]?.GetValue<long>() ?? 0L,
                (r["kind"] ?? r["relationType"])?.GetValue<string>() ?? "FS",
                r["lagCalendarId"]?.GetValue<string>() ?? "CAL-DEFAULT"));
        }

        var cutoffUtc = options.ExclusiveCutoffLocal.ToUniversalTime();
        var confirmed = repository.ListE1Facts(projectId, "Confirmed")
            .Where(f => f.V0ScheduleVersionId == v0.ScheduleVersionId
                && f.ObservedAtUtc < cutoffUtc
                && f.ReportedAtUtc < cutoffUtc
                && f.ConfirmedAtUtc.HasValue && f.ConfirmedAtUtc.Value < cutoffUtc)
            .OrderBy(f => f.ObservedAtUtc)
            .ThenBy(f => f.FactId)
            .ToList();

        var perTaskLatest = new Dictionary<string, PendingE1FactRecord>(StringComparer.Ordinal);
        foreach (var f in confirmed) perTaskLatest[f.TaskId] = f;

        var factInputs = perTaskLatest.Values
            .Select(f => new P2BActualFactInput(
                f.FactId.ToString("D"), f.TaskId, f.ActivityStatus, f.ActualStartUtc, f.ActualFinishUtc,
                f.RemainingDurationSeconds, f.ObservedAtUtc, f.ReportedAtUtc, f.ConfirmedAtUtc, f.PartialHandoverFlag, false, f.ConfirmedBy))
            .OrderBy(f => f.TaskId, StringComparer.Ordinal)
            .ToList();

        DateTimeOffset? earliestStart = null;
        if (reqNode["projectEarliestStart"]?["utcEpochSeconds"] is JsonValue esVal && esVal.TryGetValue<long>(out var esEpoch))
            earliestStart = DateTimeOffset.FromUnixTimeSeconds(esEpoch).ToOffset(TimeSpan.FromMinutes(options.UtcOffsetMinutes));

        var effectiveOptions = options with
        {
            Calendars = calProfiles,
            ProjectEarliestStartLocal = options.ProjectEarliestStartLocal ?? earliestStart
        };
        var outcome = P2BActualsCpmEngine.Calculate(tasks, links, factInputs, effectiveOptions);
        if (outcome.Status != "Computed")
            throw new InvalidOperationException($"F1 approval blocked/rejected ({outcome.DiagnosticCode}): {outcome.DiagnosticMessage}");

        string factIdsJson = JsonSerializer.Serialize(factInputs.Select(f => f.FactId).OrderBy(x => x, StringComparer.Ordinal).ToArray());
        var record = new F1WeeklySnapshotRecord(
            f1SnapshotId, projectId, v0.ScheduleVersionId, cycleNumber, revisionNumber,
            outcome.ExclusiveCutoffUtc, outcome.DataDateUtc, options.TimeZoneId, options.UtcOffsetMinutes,
            approvedBy, utcClock.UtcNow, factIdsJson, outcome.CanonicalInputJson, outcome.InputOverlaySha256,
            outcome.ResultJson, outcome.CoreOutputHash, priorF1SnapshotId);
        return repository.ApproveF1WeeklySnapshot(F1SnapshotAdmission.CreateVerified(record));
    }
}
