using System.Text.Json;
using System.Text.Json.Nodes;
using ScheduleDesk.Scheduling;

internal static class A2Checks
{
    public static void RunStageB(Action<string, Action> check, Action<JsonNode?, JsonNode?, string, List<string>> compare)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "goldens-a2", "GD-026-2");
        var registry = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "contracts", "CORE-CANONICAL-1.1.0-REGISTRY.json")))!.AsObject();
        JsonObject Fixture() => JsonNode.Parse(File.ReadAllText(Path.Combine(path, "fixture.json")))!.AsObject();
        check("Stage B GD-026-2 Frozen multi-Scope Result and formal Hash gate", () =>
        {
            var f = Fixture(); var expected = JsonNode.Parse(File.ReadAllText(Path.Combine(path, "expected.json")))!.AsObject();
            var actual = new A2ScheduleCalculationEngine().Calculate(f["request"]!.AsObject(), registry); var diffs = new List<string>();
            compare(actual.Result, expected["result"], "$.result", diffs);
            if (actual.InputHash != expected["hashes"]!["inputHash"]!.GetValue<string>()) diffs.Add("InputHash mismatch");
            if (actual.CoreOutputHash != expected["hashes"]!["coreOutputHash"]!.GetValue<string>()) diffs.Add("CoreOutputHash mismatch");
            if (diffs.Count != 0) throw new InvalidOperationException(string.Join(Environment.NewLine, diffs));
        });
        check("Stage B Scope C negative TF is Computed Advisory and isolated", () =>
        {
            var f = Fixture(); var r = new A2ScheduleCalculationEngine().Calculate(f["request"]!.AsObject(), registry);
            var c = r.Result["scopeResults"]!.AsArray().Single(s => s!["scopeId"]!.GetValue<string>().EndsWith("0002", StringComparison.Ordinal))!;
            string code = c["diagnostics"]![0]!["code"]!.GetValue<string>();
            if (r.Result["calculationStatus"]!.GetValue<string>() != "Computed" || code != "A2_TARGET_SHORTFALL") throw new InvalidOperationException("Negative target float was not retained as a Computed Advisory.");
            foreach (string suffix in new[] { "0001", "0003" })
                if (c["tasks"]!.AsArray().Single(t => t!["taskId"]!.GetValue<string>().EndsWith(suffix, StringComparison.Ordinal))!["totalFloatSeconds"]!.GetValue<long>() != -7200)
                    throw new InvalidOperationException("Scope C expected -7200 seconds for A and C.");
            foreach (string suffix in new[] { "0002", "0004" })
            {
                var t = c["tasks"]!.AsArray().Single(x => x!["taskId"]!.GetValue<string>().EndsWith(suffix, StringComparison.Ordinal))!;
                if (t["scopeMembership"]!.GetValue<string>() != "OutOfScope" || t["ls"] is not null || t["totalFloatSeconds"] is not null)
                    throw new InvalidOperationException("Scope C leaked backward/float values to an out-of-scope activity.");
            }
        });
        check("Stage B Scope D has independent zero float and Scope C free float includes its external successor", () =>
        {
            var f = Fixture(); var r = new A2ScheduleCalculationEngine().Calculate(f["request"]!.AsObject(), registry);
            var c = r.Result["scopeResults"]!.AsArray().Single(s => s!["scopeId"]!.GetValue<string>().EndsWith("0002", StringComparison.Ordinal))!;
            var d = r.Result["scopeResults"]!.AsArray().Single(s => s!["scopeId"]!.GetValue<string>().EndsWith("0001", StringComparison.Ordinal))!;
            var cTask = c["tasks"]!.AsArray().Single(t => t!["taskId"]!.GetValue<string>().EndsWith("0003", StringComparison.Ordinal))!;
            if (cTask["freeFloatSeconds"]!.GetValue<long>() != 0) throw new InvalidOperationException("Direct out-of-scope successor did not constrain Scope C free float.");
            if (d["tasks"]!.AsArray().Any(t => t!["scopeMembership"]!.GetValue<string>() == "InScope" && (t["totalFloatSeconds"]!.GetValue<long>() != 0)))
                throw new InvalidOperationException("Scope D did not preserve its independent zero-float result.");
        });
        check("Stage B AnalysisTarget order does not change Scope identity or Hash", () =>
        {
            var f = Fixture(); var q = f["request"]!.AsObject(); var first = new A2ScheduleCalculationEngine().Calculate(q, registry);
            var ts = q["analysisTargets"]!.AsArray(); var tmp = ts[0]!.DeepClone(); ts[0] = ts[1]!.DeepClone(); ts[1] = tmp;
            var second = new A2ScheduleCalculationEngine().Calculate(q, registry);
            if (!JsonNode.DeepEquals(first.Result, second.Result) || first.InputHash != second.InputHash || first.CoreOutputHash != second.CoreOutputHash)
                throw new InvalidOperationException("Scope collection order changed result or canonical Hash.");
        });
        check("Stage B Internal target date is not an earliest-schedule hard constraint", () =>
        {
            var f = Fixture(); var q = f["request"]!.AsObject(); var engine = new A2ScheduleCalculationEngine(); var baseline = engine.Calculate(q, registry);
            var target = q["analysisTargets"]!.AsArray().Single(x => x!["anchorBasis"]!.GetValue<string>() == "ExplicitTargetDate")!;
            target["targetDate"]!["localDateTime"] = "2027-01-04T17:00:00+08:00";
            target["targetDate"]!["utcEpochSeconds"] = DateTimeOffset.Parse("2027-01-04T17:00:00+08:00").ToUnixTimeSeconds();
            var changed = engine.Calculate(q, registry);
            var firstRows = baseline.Result["scopeResults"]!.AsArray()[0]!["tasks"]!.AsArray(); var changedRows = changed.Result["scopeResults"]!.AsArray()[0]!["tasks"]!.AsArray();
            for (int i = 0; i < firstRows.Count; i++)
                if (!JsonNode.DeepEquals(firstRows[i]!["es"], changedRows[i]!["es"]) || !JsonNode.DeepEquals(firstRows[i]!["ef"], changedRows[i]!["ef"]))
                    throw new InvalidOperationException("Changing an Internal AnalysisTarget modified shared earliest ES/EF.");
        });
    }

    public static void RunStageA(Action<string, Action> check, Action<JsonNode?, JsonNode?, string, List<string>> compare, string fixturePath)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "goldens-a2", "GD-016b");
        var registry = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "contracts", "CORE-CANONICAL-1.1.0-REGISTRY.json")))!.AsObject();
        JsonObject Fixture() => JsonNode.Parse(File.ReadAllText(Path.Combine(path, "fixture.json")))!.AsObject();
        check("Stage A GD-016b Frozen full Result and formal Hash gate", () =>
        {
            var f = Fixture(); var expected = JsonNode.Parse(File.ReadAllText(Path.Combine(path, "expected.json")))!.AsObject();
            var actual = new A2ScheduleCalculationEngine().Calculate(f["request"]!.AsObject(), registry);
            var errors = new List<string>(); compare(actual.Result, expected["result"], "$.result", errors);
            if (actual.InputHash != expected["hashes"]!["inputHash"]!.GetValue<string>()) errors.Add("InputHash mismatch");
            if (actual.CoreOutputHash != expected["hashes"]!["coreOutputHash"]!.GetValue<string>()) errors.Add("CoreOutputHash mismatch");
            if (errors.Count != 0) throw new InvalidOperationException(string.Join(Environment.NewLine, errors));
        });
        check("Stage A positive C24 Lag snaps to C7 legal start", () =>
        {
            var f = Fixture(); var r = new A2ScheduleCalculationEngine().Calculate(f["request"]!.AsObject(), registry);
            string local = r.Result["scopeResults"]![0]!["tasks"]![1]!["es"]!["localDateTime"]!.GetValue<string>();
            if (local != "2027-01-09T08:00:00+08:00") throw new InvalidOperationException("Expected Saturday 08:00 after Friday 19:00 bound.");
        });
        check("Stage A FS zero Lag preserves exact C5 endpoint identity", () =>
        {
            var f = Fixture(); var q = f["request"]!.AsObject(); var rel = q["relationships"]![0]!.AsObject();
            var c5 = q["calendars"]!.AsArray().Single(x => x!["calendarKey"]!.GetValue<string>() == "C5")!;
            rel["lagCalendarId"] = c5["calendarId"]!.DeepClone(); rel["lagSeconds"] = 0;
            var r = new A2ScheduleCalculationEngine().Calculate(q, registry); var relationId = rel["relationId"]!.GetValue<string>();
            var evidence = r.Result["evidenceRecords"]!.AsArray().Single(e => e!["kind"]!.GetValue<string>() == "FSStartLowerBound" && e["relationId"]!.GetValue<string>() == relationId)!;
            long fridayAt17 = DateTimeOffset.Parse("2027-01-08T17:00:00+08:00").ToUnixTimeSeconds();
            if (evidence["boundInstant"]!["utcEpochSeconds"]!.GetValue<long>() != fridayAt17) throw new InvalidOperationException("Zero Lag moved the relationship endpoint.");
            string successor = r.Result["scopeResults"]![0]!["tasks"]![1]!["es"]!["localDateTime"]!.GetValue<string>();
            if (successor != "2027-01-09T08:00:00+08:00") throw new InvalidOperationException("Successor was not snapped by its own C7 calendar.");
        });
        check("Stage A independent C7 Lag calendar changes bound", () =>
        {
            var f = Fixture(); var q = f["request"]!.AsObject(); var rel = q["relationships"]![0]!.AsObject();
            var c7 = q["calendars"]!.AsArray().Single(x => x!["calendarKey"]!.GetValue<string>() == "C7")!; rel["lagCalendarId"] = c7["calendarId"]!.DeepClone();
            var r = new A2ScheduleCalculationEngine().Calculate(q, registry);
            if (r.Result["scopeResults"]![0]!["tasks"]![1]!["es"]!["localDateTime"]!.GetValue<string>() != "2027-01-09T10:00:00+08:00") throw new InvalidOperationException("Expected two C7 work hours after Saturday session start.");
        });
        check("Stage A reordered sessions preserve the resolved schedule and Hash", () =>
        {
            var f = Fixture(); var q = f["request"]!.AsObject(); var c7 = q["calendars"]!.AsArray().Single(x => x!["calendarKey"]!.GetValue<string>() == "C7")!.AsObject();
            var first = new A2ScheduleCalculationEngine().Calculate(q, registry); var sessions = c7["ruleDefinitionFromExistingCaseSpec"]!["sessions"]!.AsArray();
            var hold = sessions[0]!.DeepClone(); sessions[0] = sessions[1]!.DeepClone(); sessions[1] = hold;
            var reordered = new A2ScheduleCalculationEngine().Calculate(q, registry);
            if (first.InputHash != reordered.InputHash || first.CoreOutputHash != reordered.CoreOutputHash || !JsonNode.DeepEquals(first.Result, reordered.Result)) throw new InvalidOperationException("Semantically equivalent session order changed output.");
        });
        check("Stage A negative Lag is explicitly rejected", () =>
        {
            var f = Fixture(); f["request"]!["relationships"]![0]!["lagSeconds"] = -1;
            var result = new A2ScheduleCalculationEngine().Calculate(f["request"]!.AsObject(), registry);
            if (result.Result["calculationStatus"]!.GetValue<string>() != "Blocked" || result.Result["scopeResults"]!.AsArray().Count != 0 ||
                result.Result["diagnostics"]![0]!["code"]!.GetValue<string>() != "A2_UNSUPPORTED_SEMANTIC" || result.Result["diagnostics"]![0]!["severity"]!.GetValue<string>() != "Error")
                throw new InvalidOperationException("Negative Lag did not produce the formal Blocked + Error shape.");
        });
        check("Stage A repeat calculation is deterministic", () =>
        {
            var q = Fixture()["request"]!.AsObject(); var a = new A2ScheduleCalculationEngine().Calculate(q, registry); var b = new A2ScheduleCalculationEngine().Calculate(q, registry);
            if (a.InputHash != b.InputHash || a.CoreOutputHash != b.CoreOutputHash || !JsonNode.DeepEquals(a.Result, b.Result)) throw new InvalidOperationException("Repeat output differs.");
        });
    }

    public static void Run(Action<string, Action> check, Action<JsonNode?, JsonNode?, string, List<string>> compare, string? evidenceDir)
    {
        string Golden(string id) => Path.Combine(AppContext.BaseDirectory, "goldens-a2", id);
        var registry = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "contracts", "CORE-CANONICAL-1.1.0-REGISTRY.json")))!.AsObject();
        foreach (var id in new[] { "GD-016b", "GD-026-2" })
        {
            check($"{id} A2 Frozen manifest identity", () =>
            {
                var mf = JsonNode.Parse(File.ReadAllText(Path.Combine(Golden(id), "manifest.json")))!;
                if (mf["frozen"]?.GetValue<bool>() != true || mf["readyForFreeze"]?.GetValue<bool>() != true) throw new InvalidOperationException("Frozen manifest lifecycle mismatch.");
            });
            check($"{id} actual A2 engine full Result and formal hashes", () =>
            {
                var fixture = JsonNode.Parse(File.ReadAllText(Path.Combine(Golden(id), "fixture.json")))!.AsObject();
                var expected = JsonNode.Parse(File.ReadAllText(Path.Combine(Golden(id), "expected.json")))!.AsObject();
                var result = new A2ScheduleCalculationEngine().Calculate(fixture["request"]!.AsObject(), registry);
                var errors = new List<string>(); compare(result.Result, expected["result"], "$.result", errors);
                if (result.InputHash != expected["hashes"]!["inputHash"]!.GetValue<string>()) errors.Add("InputHash mismatch");
                if (result.CoreOutputHash != expected["hashes"]!["coreOutputHash"]!.GetValue<string>()) errors.Add("CoreOutputHash mismatch");
                if (evidenceDir is not null)
                {
                    Directory.CreateDirectory(evidenceDir);
                    File.WriteAllText(Path.Combine(evidenceDir, id + ".actual.json"), new JsonObject { ["inputHash"] = result.InputHash, ["coreOutputHash"] = result.CoreOutputHash, ["result"] = result.Result }.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
                    File.WriteAllText(Path.Combine(evidenceDir, id + ".diff.json"), JsonSerializer.Serialize(errors, new JsonSerializerOptions { WriteIndented = true }));
                }
                if (errors.Count != 0) throw new InvalidOperationException(string.Join(Environment.NewLine, errors.Take(80)) + (errors.Count > 80 ? $" (+{errors.Count - 80} more)" : ""));
                var manifest = JsonNode.Parse(File.ReadAllText(Path.Combine(Golden(id), "manifest.json")))!;
                if (result.InputHash != manifest["inputHash"]!.GetValue<string>() || result.CoreOutputHash != manifest["coreOutputHash"]!.GetValue<string>()) throw new InvalidOperationException("Manifest hash mismatch.");
                Console.WriteLine($"A2HASH {id} InputHash={result.InputHash} CoreOutputHash={result.CoreOutputHash}");
            });
            check($"{id} A2 deterministic request/result/hash", () =>
            {
                var fixture = JsonNode.Parse(File.ReadAllText(Path.Combine(Golden(id), "fixture.json")))!.AsObject(); var q = fixture["request"]!.AsObject();
                var a = new A2ScheduleCalculationEngine().Calculate(q, registry); var b = new A2ScheduleCalculationEngine().Calculate(q, registry);
                if (!JsonNode.DeepEquals(a.Result, b.Result) || a.InputHash != b.InputHash || a.CoreOutputHash != b.CoreOutputHash) throw new InvalidOperationException("A2 calculation is not deterministic.");
            });
        }
        check("A2 immutable request snapshot is isolated from caller mutation", () =>
        {
            var fixture = JsonNode.Parse(File.ReadAllText(Path.Combine(Golden("GD-016b"), "fixture.json")))!.AsObject();
            var request = A2ScheduleCalculationRequest.FromRequest(fixture["request"]!.AsObject());
            var baseline = new A2ScheduleCalculationEngine().Calculate(request, registry);
            fixture["request"]!["activities"]![0]!["calculationDurationSeconds"] = 1;
            var afterMutation = new A2ScheduleCalculationEngine().Calculate(request, registry);
            if (baseline.InputHash != afterMutation.InputHash || baseline.CoreOutputHash != afterMutation.CoreOutputHash || !JsonNode.DeepEquals(baseline.Result, afterMutation.Result))
                throw new InvalidOperationException("Caller mutation leaked into the immutable A2 request snapshot.");
        });
        check("A2 100-run calculation repeatability/performance sample", () =>
        {
            var fixture = JsonNode.Parse(File.ReadAllText(Path.Combine(Golden("GD-026-2"), "fixture.json")))!.AsObject();
            var request = A2ScheduleCalculationRequest.FromRequest(fixture["request"]!.AsObject());
            var engine = new A2ScheduleCalculationEngine(); var timer = System.Diagnostics.Stopwatch.StartNew(); A2CalculationResult? first = null;
            for (int i = 0; i < 100; i++)
            {
                var current = engine.Calculate(request, registry);
                if (first is not null && (first.InputHash != current.InputHash || first.CoreOutputHash != current.CoreOutputHash || !JsonNode.DeepEquals(first.Result, current.Result)))
                    throw new InvalidOperationException($"A2 result changed at repetition {i}.");
                first ??= current;
            }
            timer.Stop(); Console.WriteLine($"A2_PERF repetitions=100 activities=4 scopes=2 totalMs={timer.Elapsed.TotalMilliseconds:F3} avgMs={timer.Elapsed.TotalMilliseconds / 100:F4}");
        });
        check("A2 C7 declared sessions and resolved intervals are enforced", () =>
        {
            var fixture = JsonNode.Parse(File.ReadAllText(Path.Combine(Golden("GD-016b"), "fixture.json")))!.AsObject();
            var q = fixture["request"]!.AsObject(); var c7 = q["calendars"]!.AsArray().Single(x => x!["calendarKey"]!.GetValue<string>() == "C7")!.AsObject();
            c7["resolvedWorkIntervals"]!.AsArray().RemoveAt(0);
            var result = new A2ScheduleCalculationEngine().Calculate(q, registry);
            if (result.Result["calculationStatus"]!.GetValue<string>() != "Blocked" || result.Result["scopeResults"]!.AsArray().Count != 0 || !result.Result["diagnostics"]!.AsArray().Any(d => d!["severity"]!.GetValue<string>() == "Error"))
                throw new InvalidOperationException("Canonical but contradictory C7 intervals must return Blocked + Error without scope results.");
        });
        check("A2 FS positive Lag uses its independent calendar", () =>
        {
            var fixture = JsonNode.Parse(File.ReadAllText(Path.Combine(Golden("GD-016b"), "fixture.json")))!.AsObject(); var q = fixture["request"]!.AsObject();
            var rel = q["relationships"]![0]!.AsObject(); rel["lagCalendarId"] = q["calendars"]!.AsArray().Single(x => x!["calendarKey"]!.GetValue<string>() == "C7")!["calendarId"]!.DeepClone();
            var result = new A2ScheduleCalculationEngine().Calculate(q, registry);
            var b = result.Result["scopeResults"]![0]!["tasks"]!.AsArray().Single(x => x!["taskId"]!.GetValue<string>() == rel["successorTaskId"]!.GetValue<string>());
            if (b!["es"]!["localDateTime"]!.GetValue<string>() != "2027-01-09T10:00:00+08:00") throw new InvalidOperationException("Lag did not advance on C7 independently from C24.");
        });
        check("A2 C24 Lag landing outside successor work moves to the next legal C7 start", () =>
        {
            var fixture = JsonNode.Parse(File.ReadAllText(Path.Combine(Golden("GD-016b"), "fixture.json")))!.AsObject();
            var result = new A2ScheduleCalculationEngine().Calculate(fixture["request"]!.AsObject(), registry);
            var b = result.Result["scopeResults"]![0]!["tasks"]!.AsArray()[1]!;
            if (b["es"]!["localDateTime"]!.GetValue<string>() != "2027-01-09T08:00:00+08:00") throw new InvalidOperationException("Friday 19:00 Lag bound was not snapped to Saturday 08:00.");
        });
        check("A2 FS zero Lag is an exact endpoint identity before successor calendar snap", () =>
        {
            var fixture = JsonNode.Parse(File.ReadAllText(Path.Combine(Golden("GD-016b"), "fixture.json")))!.AsObject(); var q = fixture["request"]!.AsObject();
            var rel = q["relationships"]![0]!.AsObject(); var c5 = q["calendars"]!.AsArray().Single(x => x!["calendarKey"]!.GetValue<string>() == "C5")!;
            rel["lagCalendarId"] = c5["calendarId"]!.DeepClone(); rel["lagSeconds"] = 0;
            var r = new A2ScheduleCalculationEngine().Calculate(q, registry); var id = rel["relationId"]!.GetValue<string>();
            var e = r.Result["evidenceRecords"]!.AsArray().Single(x => x!["kind"]!.GetValue<string>() == "FSStartLowerBound" && x["relationId"]!.GetValue<string>() == id)!;
            if (e["boundInstant"]!["utcEpochSeconds"]!.GetValue<long>() != DateTimeOffset.Parse("2027-01-08T17:00:00+08:00").ToUnixTimeSeconds()) throw new InvalidOperationException("FS+0 endpoint identity was lost at the C5 session boundary.");
            if (r.Result["scopeResults"]![0]!["tasks"]![1]!["es"]!["localDateTime"]!.GetValue<string>() != "2027-01-09T08:00:00+08:00") throw new InvalidOperationException("Successor C7 start did not apply its own calendar.");
        });
        check("A2 multiple Scope order is stable and negative TF remains Computed Advisory", () =>
        {
            var fixture = JsonNode.Parse(File.ReadAllText(Path.Combine(Golden("GD-026-2"), "fixture.json")))!.AsObject(); var q = fixture["request"]!.AsObject();
            var first = new A2ScheduleCalculationEngine().Calculate(q, registry); var targets = q["analysisTargets"]!.AsArray(); var temp = targets[0]!.DeepClone(); targets[0] = targets[1]!.DeepClone(); targets[1] = temp;
            var reordered = new A2ScheduleCalculationEngine().Calculate(q, registry);
            if (!JsonNode.DeepEquals(first.Result, reordered.Result) || first.InputHash != reordered.InputHash || first.CoreOutputHash != reordered.CoreOutputHash) throw new InvalidOperationException("Target reordering changed deterministic outputs.");
            var scopeC = first.Result["scopeResults"]!.AsArray().Single(s => s!["scopeId"]!.GetValue<string>().EndsWith("0002", StringComparison.Ordinal));
            if (first.Result["calculationStatus"]!.GetValue<string>() != "Computed" || scopeC!["diagnostics"]!.AsArray().Single()!["code"]!.GetValue<string>() != "A2_TARGET_SHORTFALL") throw new InvalidOperationException("Negative TF status/Advisory mismatch.");
        });
        check("A2 out-of-scope direct successor still constrains Free Float", () =>
        {
            var fixture = JsonNode.Parse(File.ReadAllText(Path.Combine(Golden("GD-026-2"), "fixture.json")))!.AsObject(); var r = new A2ScheduleCalculationEngine().Calculate(fixture["request"]!.AsObject(), registry);
            var scopeC = r.Result["scopeResults"]!.AsArray().Single(s => s!["scopeId"]!.GetValue<string>().EndsWith("0002", StringComparison.Ordinal));
            var c = scopeC!["tasks"]!.AsArray().Single(t => t!["taskId"]!.GetValue<string>().EndsWith("0003", StringComparison.Ordinal));
            if (c!["freeFloatSeconds"]!.GetValue<long>() != 0 || scopeC["tasks"]!.AsArray().Single(t => t!["taskId"]!.GetValue<string>().EndsWith("0004", StringComparison.Ordinal))!["freeFloatSeconds"] is not null)
                throw new InvalidOperationException("Scope-out successor was not included only in Free Float evaluation.");
        });
        check("A2 negative Lag and unsupported relationship types are rejected", () =>
        {
            foreach (var kind in new[] { "SS", "FF", "SF" })
            {
                var fixture = JsonNode.Parse(File.ReadAllText(Path.Combine(Golden("GD-016b"), "fixture.json")))!.AsObject(); fixture["request"]!["relationships"]![0]!["kind"] = kind;
                Reject(() => new A2ScheduleCalculationEngine().Calculate(fixture["request"]!.AsObject(), registry), kind);
            }
            var negative = JsonNode.Parse(File.ReadAllText(Path.Combine(Golden("GD-016b"), "fixture.json")))!.AsObject(); negative["request"]!["relationships"]![0]!["lagSeconds"] = JsonValue.Create(-1L);
            var blocked = new A2ScheduleCalculationEngine().Calculate(negative["request"]!.AsObject(), registry);
            if (blocked.Result["calculationStatus"]!.GetValue<string>() != "Blocked" || blocked.Result["scopeResults"]!.AsArray().Count != 0)
                throw new InvalidOperationException("Negative Lag must be a Blocked Result, not InputRejected.");
        });
        check("A2 exact Decimal seconds and finite calendar coverage guard", () =>
        {
            var fixture = JsonNode.Parse(File.ReadAllText(Path.Combine(Golden("GD-016b"), "fixture.json")))!.AsObject();
            fixture["request"]!["activities"]![0]!["originalDuration"]!["value"] = "0.01"; fixture["request"]!["activities"]![0]!["calculationDurationSeconds"] = JsonValue.Create(288L);
            var r = new A2ScheduleCalculationEngine().Calculate(fixture["request"]!.AsObject(), registry);
            if (r.Result["scopeResults"]![0]!["tasks"]![0]!["durationSeconds"]!.GetValue<long>() != 288) throw new InvalidOperationException("0.01 working day did not convert exactly to 288 seconds.");
            var bad = JsonNode.Parse(File.ReadAllText(Path.Combine(Golden("GD-016b"), "fixture.json")))!.AsObject(); bad["request"]!["activities"]![0]!["originalDuration"]!["value"] = "0.001"; bad["request"]!["activities"]![0]!["calculationDurationSeconds"] = JsonValue.Create(29L);
            var blocked = new A2ScheduleCalculationEngine().Calculate(bad["request"]!.AsObject(), registry);
            if (blocked.Result["calculationStatus"]!.GetValue<string>() != "Blocked" || blocked.Result["scopeResults"]!.AsArray().Count != 0 || blocked.Result["diagnostics"]![0]!["code"]!.GetValue<string>() != "A2_PRECISION_UNSUPPORTED")
                throw new InvalidOperationException("28.8-second duration must be Blocked by the precision diagnostic.");
        });
    }
    private static void Reject(Action action, string name)
    {
        try { action(); } catch (CalculationInputException) { return; }
        throw new InvalidOperationException($"Expected controlled input rejection: {name}");
    }
}
