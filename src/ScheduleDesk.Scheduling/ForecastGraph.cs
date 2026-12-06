namespace ScheduleDesk.Scheduling;

internal sealed class ForecastGraph
{
    private readonly Dictionary<string, P2BActualTaskInput> tasks;
    private readonly Dictionary<string, P2BTaskScheduleResult> results;
    private readonly Dictionary<string, P2BCalendarProfile> calendars;
    private readonly Dictionary<string, string[]> predecessors;
    private readonly Dictionary<string, string[]> drivers;
    private readonly Dictionary<(string From, string To), P2BActualLinkInput> links;
    private readonly DateTimeOffset floor;

    public ForecastGraph(P2BCanonicalPayload input, P2BCalculationOutcome outcome)
    {
        tasks = input.tasks.ToDictionary(t => t.TaskId);
        results = outcome.Tasks.ToDictionary(t => t.TaskId);
        calendars = (input.calendars ?? []).ToDictionary(c => c.CalendarId);
        links = input.links.ToDictionary(l => (l.PredecessorTaskId, l.SuccessorTaskId));
        var incoming = input.links.ToLookup(l => l.SuccessorTaskId, l => l.PredecessorTaskId);
        predecessors = new(); drivers = new();
        foreach (var task in results.Values)
        {
            bool fixedByActual = task.EffectiveStatus == "Completed" || (task.EffectiveStatus == "InProgress" && !input.retainedLogic);
            predecessors[task.TaskId] = fixedByActual || task.DrivingPredecessors.Count == 0
                ? [] : incoming[task.TaskId].Order(StringComparer.Ordinal).ToArray();
            drivers[task.TaskId] = fixedByActual ? [] : task.DrivingPredecessors.ToArray();
        }
        var anchor = input.projectEarliestStartUtc > input.dataDateUtc ? input.projectEarliestStartUtc.Value : input.dataDateUtc;
        floor = anchor.ToOffset(TimeSpan.FromMinutes(input.utcOffsetMinutes));
    }

    public MilestoneForecast Analyze(FinishTarget target, MilestoneReportOptions options)
    {
        var task = tasks[target.TaskId];
        var result = results[task.TaskId];
        var calendar = calendars.GetValueOrDefault(task.CalendarId) ??
            new P2BCalendarProfile(task.CalendarId, task.CalendarIs7Day, task.CalendarIsContinuous24h);
        var variances = new[] {
            MilestoneVariance.Compare("Contract",target.ContractDate ?? task.ContractDate,result.EarlyFinish,calendar,options.SecondsPerWorkingDay),
            MilestoneVariance.Compare("ApprovedImplementation",target.ApprovedPlanDate ?? task.ApprovedPlanDate,result.EarlyFinish,calendar,options.SecondsPerWorkingDay),
            MilestoneVariance.Compare("Internal",target.InternalTargetDate ?? task.InternalTargetDate,result.EarlyFinish,calendar,options.SecondsPerWorkingDay)
        };
        var drivingLinks = new List<DrivingLink>();
        var pending = new Stack<string>();
        var visited = new HashSet<string>();
        pending.Push(target.TaskId);
        while (pending.TryPop(out var to))
        {
            if (!visited.Add(to)) continue;
            foreach (var from in drivers[to])
            {
                var link = links[(from, to)];
                drivingLinks.Add(new(from, to, link.LagSeconds, link.LagCalendarId, Arrival(link, results[from].EarlyFinish)));
                pending.Push(from);
            }
        }
        var driving = Paths(target.TaskId, options, true);
        var near = Paths(target.TaskId, options, false);
        var warnings = variances.Where(v => v.State == "Late").Select(v => "Forecast after " + v.Basis + " target").ToList();
        foreach (var id in visited.Order(StringComparer.Ordinal))
        {
            if (results[id].IsOutOfSequence) warnings.Add("Out-of-sequence actual: " + id);
            if (results[id].PartialHandoverNotComplete) warnings.Add("Partial handover remains incomplete: " + id);
            if (results[id].ResourceLocked) warnings.Add("Resource lock recorded: " + id);
        }
        if (near.Paths.Count > 0) warnings.Add("Alternative chain within the elapsed finish-gap threshold");
        if (driving.Truncated || near.Truncated) warnings.Add("Path display is incomplete at the requested bounds");
        if (variances.Any(v => v.Target.HasValue && !v.WorkingDays.HasValue)) warnings.Add("Working variance outside verified calendar coverage");
        return new(task.TaskId, task.IsMilestone ? "Milestone" : "SelectedActivityFinish", result.EarlyFinish, task.CalendarId, variances,
            drivingLinks.OrderBy(e => e.From, StringComparer.Ordinal).ThenBy(e => e.To, StringComparer.Ordinal).ToArray(), driving, near, warnings);
    }

    private DateTimeOffset Arrival(P2BActualLinkInput link, DateTimeOffset finish)
    {
        var cal = calendars.GetValueOrDefault(link.LagCalendarId);
        return P2BActualsCpmEngine.AdvanceWork(finish, link.LagSeconds, cal?.Is7Day ?? true, cal?.IsContinuous24h ?? true, cal?.ResolvedWorkIntervals);
    }

    // Evaluate this chain alone, keeping actual anchors, remaining work, the data-date floor,
    // each task calendar and each FS lag calendar. Gap is elapsed time at this endpoint.
    private DateTimeOffset? ChainFinish(List<string> reverse)
    {
        var finish = results[reverse[^1]].EarlyFinish;
        for (int i = reverse.Count - 2; i >= 0; i--)
        {
            var task = tasks[reverse[i]];
            var start = Arrival(links[(reverse[i + 1], task.TaskId)], finish);
            if (start < floor) return null; // This prefix is absorbed by the data date or project anchor.
            var cal = calendars.GetValueOrDefault(task.CalendarId);
            finish = P2BActualsCpmEngine.AdvanceWork(start, results[task.TaskId].RemainingDurationSeconds,
                cal?.Is7Day ?? task.CalendarIs7Day, cal?.IsContinuous24h ?? task.CalendarIsContinuous24h, cal?.ResolvedWorkIntervals);
        }
        return finish;
    }

    // Iterative DFS. Both prefix visits and chain evaluations consume the per-target budget.
    private PathDisplay Paths(string target, MilestoneReportOptions options, bool drivingOnly)
    {
        var paths = new List<ForecastPath>();
        var graph = drivingOnly ? drivers : predecessors;
        var reverse = new List<string> { target };
        var next = new List<int> { 0 };
        var alternatives = new List<bool> { false };
        int steps = 0;
        while (reverse.Count > 0)
        {
            if (steps == options.SearchBudget) return new(paths, true, steps);
            steps++;
            string id = reverse[^1];
            var incoming = graph[id];
            if (incoming.Length == 0 && (drivingOnly || alternatives[^1]))
            {
                if (options.SearchBudget - steps < reverse.Count) return new(paths, true, steps);
                steps += reverse.Count;
                var finish = drivingOnly ? results[target].EarlyFinish : ChainFinish(reverse);
                long? gap = finish.HasValue ? (long)(results[target].EarlyFinish - finish.Value).TotalSeconds : null;
                if (gap < 0) throw new InvalidDataException("Isolated chain exceeds the F1 forecast.");
                if (gap.HasValue && gap <= options.NearThresholdSeconds)
                {
                    if (paths.Count == options.MaxPaths) return new(paths, true, steps);
                    paths.Add(new(reverse.AsEnumerable().Reverse().ToArray(), finish!.Value, gap.Value));
                }
            }
            if (next[^1] < incoming.Length)
            {
                string pred = incoming[next[^1]++];
                bool nonDriving = !drivingOnly && !drivers[id].Contains(pred, StringComparer.Ordinal);
                reverse.Add(pred);
                if (nonDriving)
                {
                    // The full F1 finish of this predecessor is an upper bound on every
                    // incoming chain. FS scheduling with nonnegative lag is monotone.
                    if (options.SearchBudget - steps < reverse.Count) return new(paths, true, steps);
                    steps += reverse.Count;
                    var latest = ChainFinish(reverse);
                    if (!latest.HasValue || (results[target].EarlyFinish - latest.Value).TotalSeconds > options.NearThresholdSeconds)
                    {
                        reverse.RemoveAt(reverse.Count - 1);
                        continue;
                    }
                }
                next.Add(0); alternatives.Add(alternatives[^1] || nonDriving);
            }
            else
            {
                int last = reverse.Count - 1;
                reverse.RemoveAt(last); next.RemoveAt(last); alternatives.RemoveAt(last);
            }
        }
        return new(paths, false, steps);
    }
}
