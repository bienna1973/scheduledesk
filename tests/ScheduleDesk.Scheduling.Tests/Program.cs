using System.Text.Json;
using System.Text.Json.Nodes;
using System.Diagnostics;
using ScheduleDesk.Scheduling;

var passed = 0;
var failed = 0;
string? evidenceDir = args.Length == 2 && args[0] == "--output" ? Path.GetFullPath(args[1]) : null;
if (evidenceDir is not null) Directory.CreateDirectory(evidenceDir);
void Check(string name, Action action)
{
    try { action(); passed++; Console.WriteLine($"PASS {name}"); }
    catch (Exception ex) { failed++; Console.WriteLine($"FAIL {name}: {ex.GetType().Name}: {ex.Message}\n{ex.StackTrace}"); }
}
string Golden(string caseId) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "goldens", caseId, "fixture.json"));
JsonObject Expected(string caseId) => JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "goldens", caseId, "expected.json")))!.AsObject();
ScheduleCalculationResult Run(string caseId) => new ScheduleCalculationEngine().Calculate(ScheduleCalculationRequest.FromFixtureJson(Golden(caseId)));
void CompareNode(JsonNode? actual, JsonNode? expected, string path, List<string> errors)
{
    if (actual is JsonObject ao && expected is JsonObject eo)
    {
        var ak = ao.Select(p => p.Key).ToHashSet(StringComparer.Ordinal);
        var ek = eo.Select(p => p.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var key in ak.Except(ek)) errors.Add($"{path}.{key}: unexpected");
        foreach (var key in ek.Except(ak)) errors.Add($"{path}.{key}: missing");
        foreach (var key in ak.Intersect(ek)) CompareNode(ao[key], eo[key], $"{path}.{key}", errors);
        return;
    }
    if (actual is JsonArray aa && expected is JsonArray ea)
    {
        if (aa.Count != ea.Count) errors.Add($"{path}: array length {aa.Count} != {ea.Count}");
        for (var i = 0; i < Math.Min(aa.Count, ea.Count); i++) CompareNode(aa[i], ea[i], $"{path}[{i}]", errors);
        return;
    }
    if (!JsonNode.DeepEquals(actual, expected)) errors.Add($"{path}: {actual?.ToJsonString() ?? "null"} != {expected?.ToJsonString() ?? "null"}");
}

if (args.SequenceEqual(new[] { "--p2c" }))
{
    MilestoneReportChecks.Run(Check);
    Console.WriteLine($"P2C_REPORT: {passed} passed, {failed} failed.");
    return failed == 0 ? 0 : 1;
}

if (args.Length > 0 && args[0] == "--stage-a")
{
    A2Checks.RunStageA(Check, CompareNode, Path.Combine(AppContext.BaseDirectory, "goldens-a2", "GD-016b"));
    Console.WriteLine($"STAGE_A_GATE: {passed} passed, {failed} failed.");
    return failed == 0 ? 0 : 1;
}
if (args.Length > 0 && args[0] == "--stage-b")
{
    A2Checks.RunStageB(Check, CompareNode);
    Console.WriteLine($"STAGE_B_GATE: {passed} passed, {failed} failed.");
    return failed == 0 ? 0 : 1;
}
if (args.Length > 0 && args[0] == "--semantic-gate")
{
    A2SemanticGateChecks.Run(Check);
    Console.WriteLine($"SEMANTIC_GATE: {passed} passed, {failed} failed.");
    return failed == 0 ? 0 : 1;
}

foreach (var caseId in new[] { "GD-001", "GD-044-v1" })
{
    Check($"{caseId} Frozen Manifest identity", () =>
    {
        var manifest = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "goldens", caseId, "manifest.json")))!;
        var expected = Expected(caseId);
        if (manifest["caseId"]?.GetValue<string>() != caseId || manifest["state"]?.GetValue<string>() != "Frozen" || manifest["frozen"]?.GetValue<bool>() != true)
            throw new InvalidOperationException("Manifest does not declare this authorized Frozen case.");
        if (manifest["inputHash"]?.GetValue<string>() != expected["integrity"]!["inputHash"]!.GetValue<string>() ||
            manifest["coreOutputHash"]?.GetValue<string>() != expected["integrity"]!["coreOutputHash"]!.GetValue<string>())
            throw new InvalidOperationException("Manifest and Expected hashes differ.");
    });
    Check($"{caseId} Frozen Result all-field match", () =>
    {
        var calculated = Run(caseId);
        var expected = Expected(caseId);
        Console.WriteLine($"HASH {caseId} InputHash={calculated.InputHash}");
        Console.WriteLine($"HASH {caseId} CoreOutputHash={calculated.CoreOutputHash}");
        var errors = new List<string>();
        CompareNode(calculated.Result, expected["result"], "$.result", errors);
        if (evidenceDir is not null)
        {
            File.WriteAllText(Path.Combine(evidenceDir, caseId + ".actual.json"), new JsonObject
            {
                ["engineVersion"] = calculated.EngineVersion, ["inputHash"] = calculated.InputHash,
                ["coreOutputHash"] = calculated.CoreOutputHash, ["result"] = calculated.Result
            }.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            File.WriteAllText(Path.Combine(evidenceDir, caseId + ".diff.json"), JsonSerializer.Serialize(errors));
        }
        if (errors.Count > 0) throw new InvalidOperationException(string.Join(Environment.NewLine, errors));
        if (calculated.InputHash != expected["integrity"]!["inputHash"]!.GetValue<string>()) throw new InvalidOperationException($"InputHash {calculated.InputHash}");
        if (calculated.CoreOutputHash != expected["integrity"]!["coreOutputHash"]!.GetValue<string>()) throw new InvalidOperationException($"CoreOutputHash {calculated.CoreOutputHash}");
    });
    Check($"{caseId} deterministic result and hashes", () =>
    {
        var first = Run(caseId); var second = Run(caseId);
        if (!JsonNode.DeepEquals(first.Result, second.Result) || first.InputHash != second.InputHash || first.CoreOutputHash != second.CoreOutputHash) throw new InvalidOperationException("Repeat calculation differs.");
    });
}
Check("100-run repeatability/performance sample (2 Golden activities)", () =>
{
    var fixture = Golden("GD-001");
    var request = ScheduleCalculationRequest.FromFixtureJson(fixture);
    var engine = new ScheduleCalculationEngine();
    var timer = Stopwatch.StartNew();
    ScheduleCalculationResult? first = null;
    for (var i = 0; i < 100; i++)
    {
        var current = engine.Calculate(request);
        if (first is not null && (current.InputHash != first.InputHash || current.CoreOutputHash != first.CoreOutputHash || !JsonNode.DeepEquals(current.Result, first.Result)))
            throw new InvalidOperationException($"Result changed at repetition {i}.");
        first ??= current;
    }
    timer.Stop();
    Console.WriteLine($"PERF repetitions=100 tasks=2 totalMs={timer.Elapsed.TotalMilliseconds:F3} avgMs={timer.Elapsed.TotalMilliseconds / 100:F4}");
});

Check("Immutable request snapshot", () =>
{
    var request = ScheduleCalculationRequest.FromFixtureJson(Golden("GD-001"));
    var edited = request.Snapshot;
    edited["activities"]![0]!["calculationDurationSeconds"] = 1;
    var result = new ScheduleCalculationEngine().Calculate(request);
    if (result.Result["scopeResults"]![0]!["tasks"]![0]!["durationSeconds"]!.GetValue<long>() != 28800) throw new InvalidOperationException("Caller mutation changed stored request.");
});
Check("SNET creates a real lower bound", () =>
{
    var result = Run("GD-001");
    var request = ScheduleCalculationRequest.FromFixtureJson(Golden("GD-001")).Snapshot;
    var a = request["activities"]![0]!["taskId"]!.GetValue<string>();
    var task = result.Result["scopeResults"]![0]!["tasks"]!.AsArray().Single(x => x!["taskId"]!.GetValue<string>() == a);
    if (task!["es"]!["utcEpochSeconds"]!.GetValue<long>() != 1799107200) throw new InvalidOperationException("SNET was not applied.");
});
Check("C5 lunch break consumes no work time", () =>
{
    var root = JsonNode.Parse(Golden("GD-044-v1"))!.AsObject();
    var req = root["request"]!.AsObject(); var cal = req["calendars"]![0]!.AsObject(); var activity = req["activities"]![0]!.AsObject();
    req["projectEarliestStart"]!["localDateTime"] = "2027-01-04T11:00:00+08:00";
    req["projectEarliestStart"]!["utcEpochSeconds"] = 1799031600;
    cal["calendarKey"] = "C5";
    cal["coverageStartUtcEpochSeconds"] = 1799020800; cal["coverageEndExclusiveUtcEpochSeconds"] = 1799053200;
    cal["coverageStart"] = "2027-01-04T08:00:00+08:00"; cal["coverageEndExclusive"] = "2027-01-04T17:00:00+08:00";
    req["calendarCoverageStart"] = cal["coverageStart"]!.DeepClone(); req["calendarCoverageEndExclusive"] = cal["coverageEndExclusive"]!.DeepClone();
    cal["resolvedWorkIntervals"] = new JsonArray(
        new JsonObject { ["startUtcEpochSeconds"] = 1799020800, ["endUtcEpochSeconds"] = 1799035200 },
        new JsonObject { ["startUtcEpochSeconds"] = 1799038800, ["endUtcEpochSeconds"] = 1799053200 });
    activity["calculationDurationSeconds"] = 14400;
    activity["originalDuration"]!["value"] = "0.5";
    var fixture = root.ToJsonString();
    var result = new ScheduleCalculationEngine().Calculate(ScheduleCalculationRequest.FromFixtureJson(fixture));
    if (result.Result["scopeResults"]![0]!["targetInstant"]!["localDateTime"]!.GetValue<string>() != "2027-01-04T16:00:00+08:00") throw new InvalidOperationException("Expected 11:00 + four work hours = 16:00 across lunch.");
});
Check("C5 weekend is excluded from Float and FS+0 driving evidence", () =>
{
    var root = JsonNode.Parse(Golden("GD-001"))!.AsObject();
    var req = root["request"]!.AsObject(); var cal = req["calendars"]![0]!.AsObject();
    var start = DateTimeOffset.Parse("2027-01-03T00:00:00+08:00"); var end = DateTimeOffset.Parse("2027-01-15T00:00:00+08:00");
    req["projectEarliestStart"]!["localDateTime"] = "2027-01-08T08:00:00+08:00";
    req["projectEarliestStart"]!["utcEpochSeconds"] = DateTimeOffset.Parse("2027-01-08T08:00:00+08:00").ToUnixTimeSeconds();
    cal["calendarKey"] = "C5";
    cal["ruleDefinitionFromExistingCaseSpec"] = JsonNode.Parse(Golden("GD-044-v1"))!["request"]!["calendars"]![0]!["ruleDefinitionFromExistingCaseSpec"]!.DeepClone();
    cal["coverageStartUtcEpochSeconds"] = start.ToUnixTimeSeconds(); cal["coverageEndExclusiveUtcEpochSeconds"] = end.ToUnixTimeSeconds();
    var intervals = new JsonArray();
    for (var day = start.Date; day < end.Date; day = day.AddDays(1))
    {
        if (day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) continue;
        foreach (var (hour, endHour) in new[] { (8, 12), (13, 17) })
        {
            var left = new DateTimeOffset(day.AddHours(hour), TimeSpan.FromHours(8));
            var right = new DateTimeOffset(day.AddHours(endHour), TimeSpan.FromHours(8));
            intervals.Add(new JsonObject { ["startUtcEpochSeconds"] = left.ToUnixTimeSeconds(), ["endUtcEpochSeconds"] = right.ToUnixTimeSeconds() });
        }
    }
    cal["resolvedWorkIntervals"] = intervals;
    var result = new ScheduleCalculationEngine().Calculate(ScheduleCalculationRequest.FromFixtureJson(root.ToJsonString()));
    var scope = result.Result["scopeResults"]![0]!;
    var tasks = scope["tasks"]!.AsArray();
    var a = tasks.Single(t => t!["taskId"]!.GetValue<string>() == req["activities"]![0]!["taskId"]!.GetValue<string>())!;
    var b = tasks.Single(t => t!["taskId"]!.GetValue<string>() == req["activities"]![1]!["taskId"]!.GetValue<string>())!;
    if (a["ef"]!["localDateTime"]!.GetValue<string>() != "2027-01-08T17:00:00+08:00" || b["es"]!["localDateTime"]!.GetValue<string>() != "2027-01-11T08:00:00+08:00") throw new InvalidOperationException("Expected Friday finish and Monday successor start.");
    if (a["freeFloatSeconds"]!.GetValue<long>() != 0) throw new InvalidOperationException("Weekend nonwork time was counted as free float.");
    if (scope["drivingPaths"]!.AsArray().Count != 1) throw new InvalidOperationException("Calendar transition broke the FS+0 driving relation.");
});
Check("Fractional-second duration conversion rejected", () =>
{
    var root = JsonNode.Parse(Golden("GD-044-v1"))!.AsObject();
    root["request"]!["activities"]![0]!["originalDuration"]!["value"] = "0.001";
    root["request"]!["activities"]![0]!["calculationDurationSeconds"] = 29;
    Reject(root.ToJsonString());
});
Check("Non-canonical Decimal text rejected", () =>
{
    var root = JsonNode.Parse(Golden("GD-044-v1"))!.AsObject();
    root["request"]!["activities"]![0]!["originalDuration"]!["value"] = "1e-2";
    Reject(root.ToJsonString());
});
Check("Calendar coverage exhaustion rejected", () =>
{
    var root = JsonNode.Parse(Golden("GD-044-v1"))!.AsObject(); var cal = root["request"]!["calendars"]![0]!.AsObject();
    cal["coverageStartUtcEpochSeconds"] = 1799020800; cal["coverageEndExclusiveUtcEpochSeconds"] = 1799020920;
    cal["resolvedWorkIntervals"] = new JsonArray(new JsonObject { ["startUtcEpochSeconds"] = 1799020800, ["endUtcEpochSeconds"] = 1799020920 });
    Reject(root.ToJsonString());
});
Check("Unsupported relationship rejected", () =>
{
    var root = JsonNode.Parse(Golden("GD-001"))!.AsObject(); root["request"]!["relationships"]![0]!["kind"] = "SS"; Reject(root.ToJsonString());
});
Check("Unsupported constraint rejected", () =>
{
    var root = JsonNode.Parse(Golden("GD-001"))!.AsObject(); root["request"]!["constraints"]![0]!["kind"] = "FNET"; Reject(root.ToJsonString());
});
Check("Network cycle rejected", () =>
{
    var root = JsonNode.Parse(Golden("GD-001"))!.AsObject(); var r = root["request"]!["relationships"]![0]!.DeepClone().AsObject();
    r["relationId"] = "b3000000-0000-4000-8000-000000000099"; r["predecessorTaskId"] = root["request"]!["activities"]![1]!["taskId"]!.DeepClone(); r["successorTaskId"] = root["request"]!["activities"]![0]!["taskId"]!.DeepClone();
    root["request"]!["relationships"]!.AsArray().Add(r); Reject(root.ToJsonString());
});
Check("Duplicate JSON property rejected", () =>
{
    try { _ = ScheduleCalculationRequest.FromFixtureJson("{\"request\":{\"x\":1,\"x\":2}}"); }
    catch (CalculationInputException) { return; }
    throw new InvalidOperationException("Duplicate JSON property accepted.");
});

void Reject(string fixture)
{
    var blocked = new ScheduleCalculationEngine().Calculate(ScheduleCalculationRequest.FromFixtureJson(fixture));
    if (blocked.Result["calculationStatus"]?.GetValue<string>() != "Blocked" || blocked.Result["diagnostics"]?.AsArray().Count != 1)
        throw new InvalidOperationException("Out-of-profile input was not explicitly returned as Blocked.");
    if (blocked.Result["diagnostics"]![0]!["approvalStatus"]?.GetValue<string>() != "Diagnostic contract approval pending")
        throw new InvalidOperationException("Draft diagnostic boundary was not disclosed.");
}

BoundaryChecks.Run(Check, Golden);
Console.WriteLine($"A1_BASELINE: {passed} passed, {failed} failed.");
int baselinePassed = passed, baselineFailed = failed;
QualityChecks.Run(Check, Golden, evidenceDir);
Console.WriteLine($"QUALITY_ADDED: {passed - baselinePassed} passed, {failed - baselineFailed} failed.");
Console.WriteLine($"A1_1_REGRESSION: {passed} passed, {failed} failed.");
int prepPassed = passed, prepFailed = failed;
PrepChecks.Run(Check, Golden, evidenceDir);
Console.WriteLine($"PREP_ADDED: {passed - prepPassed} passed, {failed - prepFailed} failed.");
A2Checks.Run(Check, CompareNode, evidenceDir);
A2SemanticGateChecks.Run(Check);
Console.WriteLine($"RESULT: {passed} passed, {failed} failed.");
return failed == 0 ? 0 : 1;
