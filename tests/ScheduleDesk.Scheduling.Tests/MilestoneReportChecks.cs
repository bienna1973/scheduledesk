using System.Text.Json;
using System.Text.Json.Nodes;
using ScheduleDesk.Scheduling;

internal static class MilestoneReportChecks
{
    public static void Run(Action<string, Action> check)
    {
        string Fixture(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "p2c", file + ".json"));
        var canonical = Fixture("hand");
        var options = JsonSerializer.Deserialize<MilestoneReportOptions>(Fixture("options"))!;
        var expected = JsonNode.Parse(Fixture("expected"))!.AsObject();
        var report = MilestoneRiskReport.Analyze(canonical, options);
        void Equal<T>(T actual, T wanted)
        {
            if (!EqualityComparer<T>.Default.Equals(actual, wanted))
                throw new Exception($"Expected {wanted}, actual {actual}");
        }
        void JsonEqual(object actual, JsonNode? wanted)
        {
            var node = JsonSerializer.SerializeToNode(actual);
            if (!JsonNode.DeepEquals(node, wanted)) throw new Exception($"Expected {wanted}, actual {node}");
        }
        void State(MilestoneReport r, string status, string code)
        {
            Equal(r.Status, status); Equal(r.Diagnostic, code); Equal(r.Milestones.Count, 0);
        }
        MilestoneReport Mutate(Action<JsonObject> modify)
        {
            var input = JsonNode.Parse(canonical)!.AsObject(); modify(input);
            return MilestoneRiskReport.Analyze(input.ToJsonString(), options);
        }
        check("P2C both milestones computed", () => { Equal(report.Status, "Computed"); Equal(report.Milestones.Count, 2); });
        foreach (var pair in expected)
        {
            var e = pair.Value!;
            MilestoneForecast Row() => report.Milestones.Single(r => r.TaskId == pair.Key);
            check("P2C " + pair.Key + " independent forecast", () => Equal(Row().ForecastFinish, DateTimeOffset.Parse((string)e["finish"]!)));
            check("P2C " + pair.Key + " driving subgraph", () => JsonEqual(Row().DrivingLinks.Select(l => new[] { l.From, l.To }), e["edges"]));
            check("P2C " + pair.Key + " all driving chains", () =>
            {
                JsonEqual(Row().DrivingPaths.Paths.Select(p => p.TaskIds), e["driving"]);
                Equal(Row().DrivingPaths.Truncated, false);
                foreach (var p in Row().DrivingPaths.Paths) Equal(p.GapSeconds, 0L);
            });
            check("P2C " + pair.Key + " alternative chain and arrival", () =>
            {
                var near = Row().NearPaths;
                JsonEqual(near.Paths.Select(p => p.TaskIds), e["near"]);
                Equal(near.Paths.Single().GapSeconds, (long)e["gap"]!);
                Equal(near.Paths.Single().ChainFinish, DateTimeOffset.Parse((string)e["nearFinish"]!));
                Equal(near.Truncated, false);
            });
            check("P2C " + pair.Key + " three separate date comparisons", () => JsonEqual(
                Row().Variances.Select(v => new object?[] { v.Basis, v.State, v.CalendarDays, v.WorkingSeconds, v.WorkingDays }), e["variances"]));
            check("P2C " + pair.Key + " risk reasons", () =>
            {
                Equal(Row().Warnings.Contains("Forecast after Contract target"), true);
                Equal(Row().Warnings.Any(s => s.Contains("finish-gap")), true);
            });
        }
        check("P2C deterministic tie prefix and independent second target", () =>
        {
            var limited = MilestoneRiskReport.Analyze(canonical, options with { MaxPaths = 1 });
            Equal(limited.Milestones[0].DrivingPaths.Truncated, true);
            Equal(string.Join("/", limited.Milestones[0].DrivingPaths.Paths.Single().TaskIds), "A/A2/M1");
            Equal(limited.Milestones[1].DrivingPaths.Truncated, false);
            Equal(limited.Milestones[0].DrivingLinks.Count, 3);
        });
        check("P2C visit bound preserves forecast and marks partial search", () =>
        {
            var limited = MilestoneRiskReport.Analyze(canonical, options with { SearchBudget = 1 });
            foreach (var r in limited.Milestones)
            {
                Equal(r.DrivingPaths.Truncated, true); Equal(r.NearPaths.Truncated, true);
                Equal(r.NearPaths.SearchSteps, 1); Equal(r.ForecastFinish, report.Milestones.Single(x => x.TaskId == r.TaskId).ForecastFinish);
            }
        });
        check("P2C stricter near threshold excludes both alternatives", () =>
            Equal(MilestoneRiskReport.Analyze(canonical, options with { NearThresholdSeconds = 3599 }).Milestones.Sum(r => r.NearPaths.Paths.Count), 0));
        check("P2C input order does not change reports", () =>
        {
            var other = Mutate(q =>
            {
                foreach (var key in new[] { "tasks", "links", "calendars" }) q[key] = new JsonArray(q[key]!.AsArray().Reverse().Select(n => n!.DeepClone()).ToArray());
            });
            Equal(JsonSerializer.Serialize(other), JsonSerializer.Serialize(report));
        });
        check("P2C near path accumulates across successive merges", () =>
        {
            MilestoneReport r = Mutate(q =>
            {
                void Task(string id, int seconds, bool milestone = false)
                {
                    var node = q["tasks"]!.AsArray().Single(t => (string?)t!["TaskId"] == "D")!.DeepClone();
                    node["TaskId"] = id; node["Name"] = id; node["BaselineDurationSeconds"] = seconds; node["IsMilestone"] = milestone;
                    q["tasks"]!.AsArray().Add(node);
                }
                void Link(string from, string to)
                {
                    var link = q["links"]!.AsArray().Last()!.DeepClone();
                    link["PredecessorTaskId"] = from; link["SuccessorTaskId"] = to; link["LagSeconds"] = 0;
                    q["links"]!.AsArray().Add(link);
                }
                // The competitor finishes Wed 09:30. M2 arrives at 09:00; the D chain at 08:00.
                Task("Competitor", 49 * 3600 + 1800); Task("M3", 0, true);
                Link("M2", "M3"); Link("Competitor", "M3");
            });
            var row = r.Milestones.Single(m => m.TaskId == "M3");
            Equal(row.NearPaths.Paths.Count, 1);
            Equal(string.Join("/", row.NearPaths.Paths.Single().TaskIds), "C/C2/M2/M3");
            Equal(row.NearPaths.Paths.Single().GapSeconds, 1800L);
            Equal(row.NearPaths.Truncated, false);
        });
        check("P2C explicit activity finish remains an activity", () =>
        {
            var r = MilestoneRiskReport.Analyze(canonical, options with { FinishTargets = [new("B")] });
            Equal(r.Milestones.Single().Kind, "SelectedActivityFinish");
            Equal(r.Milestones.Single().Variances.All(v => v.State == "NotSupplied"), true);
        });
        check("P2C implicit local time rejected", () => State(Mutate(q => q["dataDateUtc"] = "2026-01-05T00:00:00"), "Rejected", "P2C_INPUT"));
        check("P2C unknown scheduling inputs rejected", () => State(Mutate(q => q["constraints"] = new JsonArray("unrecognized")), "Rejected", "P2C_INPUT"));
        check("P2C invalid path limits rejected", () => State(MilestoneRiskReport.Analyze(canonical, options with { MaxPaths = 65 }), "Rejected", "P2C_REPORT_OPTIONS"));
        check("P2C cycle blocked", () => State(Mutate(q =>
        {
            var l = q["links"]![0]!.DeepClone(); l["PredecessorTaskId"] = "M1"; l["SuccessorTaskId"] = "A"; q["links"]!.AsArray().Add(l);
        }), "Blocked", "P2B_CYCLE_DETECTED"));
        check("P2C unsupported relation blocked", () => State(Mutate(q => q["links"]![0]!["RelationType"] = "SS"), "Blocked", "P2B_UNSUPPORTED_RELATION"));
        check("P2C bad data date rejected", () => State(Mutate(q => q["dataDateUtc"] = "2025-12-31T00:00:00Z"), "Rejected", "P2B_INVALID_DATA_DATE"));
        check("P2C unknown target rejected", () => State(MilestoneRiskReport.Analyze(canonical, options with { FinishTargets = [new("unknown")] }), "Rejected", "P2C_TARGET_ID"));
        check("P2C conflicting supplied date rejected", () => State(MilestoneRiskReport.Analyze(canonical, options with { FinishTargets = [new("M1", DateTimeOffset.UnixEpoch)] }), "Rejected", "P2C_TARGET_CONFLICT"));
        check("P2C missing finish selection distinguished", () => State(MilestoneRiskReport.Analyze(canonical, options with { FinishTargets = [] }), "NoTargets", "P2C_NO_TARGETS"));
        check("P2C calendar coverage does not fabricate working variance", () =>
        {
            var r = MilestoneRiskReport.Analyze(canonical, options with { FinishTargets = [new("M1", InternalTargetDate: DateTimeOffset.UnixEpoch)] });
            var variance = r.Milestones.Single().Variances.Single(v => v.Basis == "Internal");
            Equal(variance.WorkingDays, null); Equal(variance.WorkingBasis, "OutsideCoverage"); Equal(variance.State, "Late");
        });
    }
}
