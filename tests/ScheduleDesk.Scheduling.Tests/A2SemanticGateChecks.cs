using System.Globalization;
using System.Text.Json.Nodes;
using ScheduleDesk.Scheduling;

internal static class A2SemanticGateChecks
{
    public static void Run(Action<string, Action> check)
    {
        string Golden(string id) => Path.Combine(AppContext.BaseDirectory, id == "GD-044-v1" ? "goldens" : "goldens-a2", id, "fixture.json");
        var registry = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "contracts", "CORE-CANONICAL-1.1.0-REGISTRY.json")))!.AsObject();
        JsonObject Fixture(string id) => JsonNode.Parse(File.ReadAllText(Golden(id)))!.AsObject();
        static long Epoch(string value) => DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind).ToUnixTimeSeconds();
        static JsonObject Instant(long seconds)
        {
            var value = DateTimeOffset.FromUnixTimeSeconds(seconds).ToOffset(TimeSpan.FromHours(8));
            return new JsonObject { ["localDateTime"] = value.ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture), ["utcEpochSeconds"] = seconds,
                ["sourcePrecision"] = "semantic-gate-test-second", ["originalOffset"] = "+08:00", ["sourceRecordId"] = "d7000000-0000-4000-8000-000000000001", ["sourceRevisionId"] = "d8000000-0000-4000-8000-000000000001" };
        }
        static void SetExplicitTarget(JsonObject target, long seconds)
        {
            target["anchorBasis"] = "ExplicitTargetDate";
            target["targetSource"] = "Internal";
            target["targetDate"] = Instant(seconds);
        }
        static JsonObject Scope(JsonObject result, string scopeId) => result["scopeResults"]!.AsArray().Single(x => x!["scopeId"]!.GetValue<string>() == scopeId)!.AsObject();
        static JsonObject Task(JsonObject scope, string taskId) => scope["tasks"]!.AsArray().Single(x => x!["taskId"]!.GetValue<string>() == taskId)!.AsObject();

        check("SEMANTIC-GATE terminal C24 explicit target +2h has FF=0 and TF=+7200", () =>
        {
            var f = Fixture("GD-026-2"); var q = f["request"]!.AsObject();
            var target = q["analysisTargets"]!.AsArray().Single(x => x!["scopeId"]!.GetValue<string>().EndsWith("0001", StringComparison.Ordinal))!.AsObject();
            string taskId = target["targetTaskId"]!.GetValue<string>();
            var original = new A2ScheduleCalculationEngine().Calculate(q, registry);
            var originalTask = Task(Scope(original.Result, target["scopeId"]!.GetValue<string>()), taskId);
            SetExplicitTarget(target, originalTask["ef"]!["utcEpochSeconds"]!.GetValue<long>() + 7200);
            var actual = new A2ScheduleCalculationEngine().Calculate(q, registry);
            var scope = Scope(actual.Result, target["scopeId"]!.GetValue<string>()); var row = Task(scope, taskId);
            if (row["freeFloatSeconds"]!.GetValue<long>() != 0 || row["totalFloatSeconds"]!.GetValue<long>() != 7200)
                throw new InvalidOperationException("Terminal FF must remain zero; the later target belongs in Total Float.");
            var ev = scope["tasks"]!.AsArray().Single(x => x!["taskId"]!.GetValue<string>() == taskId)!["floatChecks"]!.AsArray()
                .Select(id => actual.Result["evidenceRecords"]!.AsArray().Single(e => e!["evidenceId"]!.GetValue<string>() == id!.GetValue<string>()))
                .Single(e => e!["kind"]!.GetValue<string>() == "TerminalEarliestFinishBound")!;
            if (ev["inputInstant"]!["utcEpochSeconds"]!.GetValue<long>() != row["ef"]!["utcEpochSeconds"]!.GetValue<long>() ||
                ev["boundInstant"]!["utcEpochSeconds"]!.GetValue<long>() != row["ef"]!["utcEpochSeconds"]!.GetValue<long>() ||
                ev["resolvedInstant"]!["utcEpochSeconds"]!.GetValue<long>() != row["ef"]!["utcEpochSeconds"]!.GetValue<long>() || ev["seconds"]!.GetValue<long>() != 0)
                throw new InvalidOperationException("Terminal FF evidence must cite the earliest finish boundary, not the target date.");
        });

        check("SEMANTIC-GATE terminal C24 explicit target -2h is Computed Advisory with FF=0", () =>
        {
            var f = Fixture("GD-026-2"); var q = f["request"]!.AsObject();
            var target = q["analysisTargets"]!.AsArray().Single(x => x!["scopeId"]!.GetValue<string>().EndsWith("0001", StringComparison.Ordinal))!.AsObject();
            var baseResult = new A2ScheduleCalculationEngine().Calculate(q, registry);
            var baseTask = Task(Scope(baseResult.Result, target["scopeId"]!.GetValue<string>()), target["targetTaskId"]!.GetValue<string>());
            SetExplicitTarget(target, baseTask["ef"]!["utcEpochSeconds"]!.GetValue<long>() - 7200);
            var actual = new A2ScheduleCalculationEngine().Calculate(q, registry); var scope = Scope(actual.Result, target["scopeId"]!.GetValue<string>());
            var row = Task(scope, target["targetTaskId"]!.GetValue<string>());
            if (actual.Result["calculationStatus"]!.GetValue<string>() != "Computed" || !scope["diagnostics"]!.AsArray().Any(d => d!["code"]!.GetValue<string>() == "A2_TARGET_SHORTFALL" && d["severity"]!.GetValue<string>() == "Advisory") || row["totalFloatSeconds"]!.GetValue<long>() != -7200 || row["freeFloatSeconds"]!.GetValue<long>() != 0)
                throw new InvalidOperationException("Early target should retain negative TF as Computed Advisory while terminal FF stays zero.");
        });

        check("SEMANTIC-GATE C5 target during lunch yields legal LF/LS and target-bound evidence", () =>
        {
            var f = Fixture("GD-016b"); var q = f["request"]!.AsObject(); var target = q["analysisTargets"]![0]!.AsObject();
            string taskId = q["activities"]![0]!["taskId"]!.GetValue<string>(); target["targetTaskId"] = taskId;
            SetExplicitTarget(target, Epoch("2027-01-11T12:30:00+08:00"));
            var actual = new A2ScheduleCalculationEngine().Calculate(q, registry); var scope = Scope(actual.Result, target["scopeId"]!.GetValue<string>()); var row = Task(scope, taskId);
            if (row["lf"]!["localDateTime"]!.GetValue<string>() != "2027-01-11T12:00:00+08:00" || row["ls"]!["localDateTime"]!.GetValue<string>() != "2027-01-08T13:00:00+08:00")
                throw new InvalidOperationException("C5 latest endpoints must be legal work-session boundaries at or before the target.");
            var ev = scope["tasks"]!.AsArray().Single(x => x!["taskId"]!.GetValue<string>() == taskId)!["backwardEvidence"]!.AsArray()
                .Select(id => actual.Result["evidenceRecords"]!.AsArray().Single(e => e!["evidenceId"]!.GetValue<string>() == id!.GetValue<string>()))
                .Single(e => e!["kind"]!.GetValue<string>() == "TargetDrivenLatestEndpoint")!;
            if (ev["inputInstant"]!["utcEpochSeconds"]!.GetValue<long>() != Epoch("2027-01-11T12:30:00+08:00") || ev["resolvedInstant"]!["utcEpochSeconds"]!.GetValue<long>() != Epoch("2027-01-11T12:00:00+08:00"))
                throw new InvalidOperationException("Target evidence must preserve requested time and actual legal endpoint separately.");
        });

        check("SEMANTIC-GATE unrelated Scope target changes cannot change terminal FF", () =>
        {
            var f = Fixture("GD-026-2"); var q = f["request"]!.AsObject();
            var targetD = q["analysisTargets"]!.AsArray().Single(x => x!["scopeId"]!.GetValue<string>().EndsWith("0001", StringComparison.Ordinal))!.AsObject();
            var targetC = q["analysisTargets"]!.AsArray().Single(x => x!["scopeId"]!.GetValue<string>().EndsWith("0002", StringComparison.Ordinal))!.AsObject();
            var initial = new A2ScheduleCalculationEngine().Calculate(q, registry); var rowD0 = Task(Scope(initial.Result, targetD["scopeId"]!.GetValue<string>()), targetD["targetTaskId"]!.GetValue<string>());
            SetExplicitTarget(targetD, rowD0["ef"]!["utcEpochSeconds"]!.GetValue<long>() + 7200);
            var baseRun = new A2ScheduleCalculationEngine().Calculate(q, registry); var baseD = Task(Scope(baseRun.Result, targetD["scopeId"]!.GetValue<string>()), targetD["targetTaskId"]!.GetValue<string>());
            long before = baseD["freeFloatSeconds"]!.GetValue<long>();
            SetExplicitTarget(targetC, Epoch("2027-01-04T18:00:00+08:00") - 3600);
            var changed = new A2ScheduleCalculationEngine().Calculate(q, registry); var changedD = Task(Scope(changed.Result, targetD["scopeId"]!.GetValue<string>()), targetD["targetTaskId"]!.GetValue<string>());
            if (before != 0 || changedD["freeFloatSeconds"]!.GetValue<long>() != before)
                throw new InvalidOperationException("Terminal FF must be zero and independent of the other Scope target date.");
        });

        check("SEMANTIC-GATE canonical negative Lag returns Blocked Error without Scope results", () =>
        {
            var f = Fixture("GD-016b"); var q = f["request"]!.AsObject(); q["relationships"]![0]!["lagSeconds"] = -1;
            var actual = new A2ScheduleCalculationEngine().Calculate(q, registry);
            var d = actual.Result["diagnostics"]!.AsArray().Single()!;
            if (actual.Result["calculationStatus"]!.GetValue<string>() != "Blocked" || actual.Result["scopeResults"]!.AsArray().Count != 0 || d["severity"]!.GetValue<string>() != "Error" || d["code"]!.GetValue<string>() != "A2_UNSUPPORTED_SEMANTIC" || string.IsNullOrWhiteSpace(actual.InputHash) || string.IsNullOrWhiteSpace(actual.CoreOutputHash))
                throw new InvalidOperationException("Canonical unsupported Lag must yield a deterministic Blocked Result and Hash, with no Scope results.");
        });

        check("SEMANTIC-GATE 0.001 WorkingDay yields Blocked precision Error without Scope results", () =>
        {
            var f = Fixture("GD-016b"); var q = f["request"]!.AsObject();
            q["activities"]![0]!["originalDuration"]!["value"] = "0.001"; q["activities"]![0]!["calculationDurationSeconds"] = 29;
            var actual = new A2ScheduleCalculationEngine().Calculate(q, registry); var d = actual.Result["diagnostics"]!.AsArray().Single()!;
            if (actual.Result["calculationStatus"]!.GetValue<string>() != "Blocked" || actual.Result["scopeResults"]!.AsArray().Count != 0 || d["severity"]!.GetValue<string>() != "Error" || d["code"]!.GetValue<string>() != "A2_PRECISION_UNSUPPORTED")
                throw new InvalidOperationException("28.8 seconds must not be rounded or published as partial schedule output.");
        });

        check("SEMANTIC-GATE 0.01 WorkingDay remains Computed at exactly 288 seconds", () =>
        {
            var f = Fixture("GD-016b"); var q = f["request"]!.AsObject();
            q["activities"]![0]!["originalDuration"]!["value"] = "0.01"; q["activities"]![0]!["calculationDurationSeconds"] = 288;
            var actual = new A2ScheduleCalculationEngine().Calculate(q, registry);
            if (actual.Result["calculationStatus"]!.GetValue<string>() != "Computed" || actual.Result["scopeResults"]![0]!["tasks"]![0]!["durationSeconds"]!.GetValue<long>() != 288)
                throw new InvalidOperationException("0.01 WorkingDay should remain exact at 288 seconds.");
        });

        check("SEMANTIC-GATE missing required field is rejected without a Result", () =>
        {
            var f = Fixture("GD-016b"); f["request"]!.AsObject().Remove("purpose");
            try { _ = new A2ScheduleCalculationEngine().Calculate(f["request"]!.AsObject(), registry); }
            catch (CalculationInputException) { return; }
            throw new InvalidOperationException("Missing required input field must be InputRejected.");
        });

        check("SEMANTIC-GATE malformed source instant is InputRejected without a Result", () =>
        {
            var f = Fixture("GD-016b"); f["request"]!["projectEarliestStart"]!["localDateTime"] = "not-a-date";
            try { _ = new A2ScheduleCalculationEngine().Calculate(f["request"]!.AsObject(), registry); }
            catch (CalculationInputException) { return; }
            throw new InvalidOperationException("Malformed instant must not produce a Result or Hash.");
        });

        check("SEMANTIC-GATE unexpected hash configuration fault is not converted to Blocked", () =>
        {
            var f = Fixture("GD-016b");
            try { _ = new A2ScheduleCalculationEngine().Calculate(f["request"]!.AsObject(), new JsonObject()); }
            catch (NullReferenceException) { return; }
            throw new InvalidOperationException("Unexpected configuration fault was hidden as a business result.");
        });

        check("SEMANTIC-GATE SS/FF/SF conflict with published canonical Hash enum", () =>
        {
            foreach (string relationKind in new[] { "SS", "FF", "SF" })
            {
                var f = Fixture("GD-016b"); f["request"]!["relationships"]![0]!["kind"] = relationKind;
                var q = f["request"]!.AsObject();
                try { _ = A2CanonicalHash.InputHash(q, registry); }
                catch (CalculationInputException ex) when (ex.Message.Contains("enum mismatch", StringComparison.Ordinal)) { continue; }
                throw new InvalidOperationException($"Published canonical input whitelist unexpectedly accepted {relationKind}; this is the identified contract blocker.");
            }
        });
    }
}
