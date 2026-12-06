using System.Text.Json;
using System.Text.Json.Nodes;
using ScheduleDesk.Scheduling;

internal static class QualityChecks
{
    internal static void Run(Action<string, Action> check, Func<string, string> fixture, string? output)
    {
        JsonObject Request(string golden = "GD-001") => JsonNode.Parse(fixture(golden))!["request"]!.DeepClone().AsObject();
        ScheduleCalculationResult Calculate(JsonObject request) =>
            new ScheduleCalculationEngine().Calculate(ScheduleCalculationRequest.FromRequestJson(request.ToJsonString()));
        void Reject(JsonObject request)
        {
            var before = request.ToJsonString();
            try
            {
                var actual = Calculate(request);
                Require(actual.Result["calculationStatus"]!.GetValue<string>() == "Blocked", "Contradictory/unsupported input was Computed.");
            }
            catch (CalculationInputException) { /* No valid hash can be fabricated for unmappable structural input. */ }
            Require(before == request.ToJsonString(), "Rejection changed the source input.");
        }
        void Counterexample(string name, string seed, Action<JsonObject> mutate) => check(name, () =>
        {
            var request = Request(seed); mutate(request); Reject(request);
        });
        Counterexample("QUALITY C5 declaration changes sessions without resolving new intervals", "GD-044-v1",
            r => r["calendars"]![0]!["ruleDefinitionFromExistingCaseSpec"]!["sessions"]![0] = "09:00-12:00");
        Counterexample("QUALITY C5 declaration changes working days", "GD-044-v1",
            r => r["calendars"]![0]!["ruleDefinitionFromExistingCaseSpec"]!["workingDays"] = "Monday-Sunday");
        Counterexample("QUALITY C24 declares weekly work but still has continuous intervals", "GD-001",
            r => r["calendars"]![0]!["ruleDefinitionFromExistingCaseSpec"]!["kind"] = "weekly");
        Counterexample("QUALITY C24 changes declared continuous weekly pattern", "GD-001",
            r => r["calendars"]![0]!["ruleDefinitionFromExistingCaseSpec"]!["weeklyPattern"] = "weekdays, 08:00-17:00");
        Counterexample("QUALITY Request coverage start disagrees with Calendar", "GD-001",
            r => r["calendarCoverageStart"] = "2027-01-04T00:00:00+08:00");
        Counterexample("QUALITY Request coverage end disagrees with Calendar", "GD-001",
            r => r["calendarCoverageEndExclusive"] = "2027-01-16T00:00:00+08:00");
        Counterexample("QUALITY reversed Request coverage is rejected", "GD-001",
            r => r["calendarCoverageStart"] = r["calendarCoverageEndExclusive"]!.DeepClone());
        Counterexample("QUALITY requested zone disagrees with project zone", "GD-001",
            r => r["timeZoneResolution"]!["requestedZoneId"] = "UTC");
        Counterexample("QUALITY timezone resolution claims a regional rules version", "GD-001",
            r => r["timeZoneResolution"]!["timeZoneRulesVersion"] = "unapproved-TZDB");
        Counterexample("QUALITY timezone resolution contradicts fixed-offset arithmetic", "GD-001",
            r => r["timeZoneResolution"]!["resolutionBasis"] = "Use host runtime timezone and daylight saving rules.");
        Counterexample("QUALITY timezone boundary text cannot claim general production support", "GD-001",
            r => r["timeZoneResolution"]!["zoneRuleBlocker"] = "General historical TZDB rules are verified.");
        Counterexample("QUALITY calendar holiday semantics cannot be silently ignored", "GD-044-v1",
            r => r["calendars"]![0]!["ruleDefinitionFromExistingCaseSpec"]!["holidayRule"] = "apply statutory holidays");
        Counterexample("QUALITY calendar exception arrays cannot be silently ignored", "GD-044-v1",
            r => r["calendars"]![0]!["ruleDefinitionFromExistingCaseSpec"]!["exceptions"] = new JsonArray("2027-01-04"));
        Counterexample("QUALITY unknown timezone offset declaration cannot be ignored", "GD-001",
            r => r["timeZoneResolution"]!["fixedOffsetSeconds"] = 3600);
        check("QUALITY equivalent C5 session set ordering remains Computed and hash-stable", () =>
        {
            var request = Request("GD-044-v1"); var first = Calculate(request);
            request["calendars"]![0]!["ruleDefinitionFromExistingCaseSpec"]!["sessions"] = new JsonArray("13:00-17:00", "08:00-12:00");
            var second = Calculate(request);
            Require(second.Result["calculationStatus"]!.GetValue<string>() == "Computed", "Equivalent declaration was rejected.");
            Require(first.InputHash == second.InputHash && first.CoreOutputHash == second.CoreOutputHash, "Equivalent semantic sets changed hash.");
        });

        var multiple = MultiSubminute(Request());
        if (output is not null)
            File.WriteAllText(Path.Combine(output, "quality-two-subminute.request.json"), multiple.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        check("QUALITY two independent exact subminute activities explicitly await evidence-contract review", () =>
        {
            var snapshot = ScheduleCalculationRequest.FromRequestJson(multiple.ToJsonString());
            var before = snapshot.Snapshot;
            var actual = new ScheduleCalculationEngine().Calculate(snapshot);
            Require(actual.Result["calculationStatus"]!.GetValue<string>() == "Blocked", "Multiple conversion evidence must not disappear in a Computed result.");
            var diagnostic = actual.Result["diagnostics"]![0]!;
            Require(diagnostic["detail"]!.GetValue<string>().Contains("durationConversionEvidence", StringComparison.Ordinal), "Missing precise contract-gap explanation.");
            var expectedIds = before["activities"]!.AsArray().Take(2).Select(t => t!["taskId"]!.GetValue<string>()).Order().ToArray();
            var affected = diagnostic["affectedIds"]!.AsArray().Select(t => t!.GetValue<string>()).Order().ToArray();
            Require(expectedIds.SequenceEqual(affected), "Both raw conversion sources must be identified.");
            Require(JsonNode.DeepEquals(before, snapshot.Snapshot), "Blocked request lost original conversion/source evidence.");
            if (output is not null)
                File.WriteAllText(Path.Combine(output, "quality-two-subminute.blocked.json"), actual.Result.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        });
        foreach (var (index, seconds, raw) in new[] { (0, 36L, "0.00125"), (1, 54L, "0.001875") })
            check($"QUALITY exact standalone {seconds}-second conversion has complete task provenance and witness", () =>
            {
                var r = multiple.DeepClone().AsObject();
                var task = r["activities"]![index]!.DeepClone();
                var join = r["activities"]![2]!.DeepClone();
                var relation = r["relationships"]![index]!.DeepClone();
                r["activities"] = new JsonArray(task, join); r["relationships"] = new JsonArray(relation);
                var calculated = Calculate(r); var result = calculated.Result;
                Require(result["calculationStatus"]!.GetValue<string>() == "Computed", "Single conversion must remain supported.");
                var actual = result["scopeResults"]![0]!["tasks"]!.AsArray().Single(t => t!["taskId"]!.GetValue<string>() == task["taskId"]!.GetValue<string>())!;
                Require(actual["durationSeconds"]!.GetValue<long>() == seconds, "DurationSeconds mismatch.");
                Require(JsonNode.DeepEquals(actual["originalDuration"], task["originalDuration"]), "Original Decimal/unit/source mapping changed.");
                Require(actual["sourceRecordId"]!.GetValue<string>() == task["sourceRecordId"]!.GetValue<string>() &&
                    actual["sourceRevisionId"]!.GetValue<string>() == task["sourceRevisionId"]!.GetValue<string>(), "Task source identity mismatch.");
                Require(result["durationConversionEvidence"]!["originalValue"]!.GetValue<string>() == raw &&
                    result["durationConversionEvidence"]!["exactSeconds"]!.GetValue<string>() == seconds.ToString() &&
                    result["durationConversionEvidence"]!["sourceRecordId"]!.GetValue<string>() == task["sourceRecordId"]!.GetValue<string>(), "Singleton witness does not match its task.");
                if (output is not null)
                {
                    File.WriteAllText(Path.Combine(output, $"quality-single-{seconds}.request.json"), r.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
                    File.WriteAllText(Path.Combine(output, $"quality-single-{seconds}.actual.json"), new JsonObject
                    {
                        ["engineVersion"] = calculated.EngineVersion, ["inputHash"] = calculated.InputHash,
                        ["coreOutputHash"] = calculated.CoreOutputHash, ["result"] = result
                    }.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
                }
            });
        check("QUALITY multiple-conversion Blocked result remains deterministic after activity-set reordering", () =>
        {
            var one = Calculate(multiple);
            var reversed = multiple.DeepClone().AsObject();
            reversed["activities"] = new JsonArray(reversed["activities"]!.AsArray().Reverse().Select(n => n!.DeepClone()).ToArray());
            var two = Calculate(reversed);
            Require(one.Result["calculationStatus"]!.GetValue<string>() == "Blocked", "Expected controlled Blocked.");
            Require(one.InputHash == two.InputHash && one.CoreOutputHash == two.CoreOutputHash && JsonNode.DeepEquals(one.Result, two.Result), "Reordering changed deterministic rejection.");
        });
        check("QUALITY fractional-second error is identified before the multi-witness contract guard", () =>
        {
            var r = multiple.DeepClone().AsObject(); r["activities"]![0]!["originalDuration"]!["value"] = "0.001";
            var actual = Calculate(r).Result;
            Require(actual["calculationStatus"]!.GetValue<string>() == "Blocked", "28.8 seconds cannot be rounded.");
            Require(actual["diagnostics"]![0]!["detail"]!.GetValue<string>().Contains("losslessly", StringComparison.Ordinal), "Precision error must not be disguised as evidence-cardinality issue.");
        });
        foreach (var fault in new Exception[]
        {
            new InvalidOperationException("internal sentinel"),
            new KeyNotFoundException("internal sentinel"),
            new ArgumentException("internal sentinel"),
            new OverflowException("internal sentinel"),
            new NotSupportedException("internal sentinel")
        })
            check("QUALITY internal " + fault.GetType().Name + " escapes without a business Blocked Result", () =>
            {
                Exception? observed = null;
                try { _ = new ScheduleCalculationEngine(() => throw fault).Calculate(ScheduleCalculationRequest.FromRequestJson(Request().ToJsonString())); }
                catch (Exception failure) { observed = failure; }
                Require(ReferenceEquals(observed, fault), "Internal fault was swallowed or relabeled as input rejection.");
            });
        foreach (var (name, mutate) in new (string Name, Action<JsonObject> Mutate)[]
        {
            ("non-object calendar rule", r => r["calendars"]![0]!["ruleDefinitionFromExistingCaseSpec"] = true),
            ("non-integer duration", r => r["activities"]![0]!["calculationDurationSeconds"] = "28800"),
            ("missing timezone shape", r => r.Remove("timeZoneResolution"))
        })
            check("QUALITY malformed " + name + " produces a dedicated input exception", () =>
            {
                var request = Request(); mutate(request); Exception? observed = null;
                try { _ = Calculate(request); }
                catch (Exception failure) { observed = failure; }
                Require(observed is CalculationInputException, "Malformed input escaped as a generic internal failure.");
            });
        check("QUALITY genuine finite calendar exhaustion still returns controlled Blocked", () =>
        {
            var request = Request("GD-044-v1"); var calendar = request["calendars"]![0]!;
            request["calendarCoverageStart"] = "2027-01-04T08:00:00+08:00"; calendar["coverageStart"] = "2027-01-04T08:00:00+08:00";
            request["calendarCoverageEndExclusive"] = "2027-01-04T12:00:00+08:00"; calendar["coverageEndExclusive"] = "2027-01-04T12:00:00+08:00";
            calendar["coverageStartUtcEpochSeconds"] = 1799020800; calendar["coverageEndExclusiveUtcEpochSeconds"] = 1799035200;
            calendar["resolvedWorkIntervals"] = new JsonArray(calendar["resolvedWorkIntervals"]![0]!.DeepClone());
            request["activities"]![0]!["calculationDurationSeconds"] = 28800;
            request["activities"]![0]!["originalDuration"]!["value"] = "1.0";
            var actual = Calculate(request).Result;
            Require(actual["calculationStatus"]!.GetValue<string>() == "Blocked" &&
                actual["diagnostics"]![0]!["detail"]!.GetValue<string>().Contains("coverage", StringComparison.OrdinalIgnoreCase),
                "Real calendar exhaustion must remain an explicit input rejection.");
        });
        check("QUALITY internally invalid Result hash projection is a program failure", () =>
        {
            Exception? observed = null;
            try { _ = ScheduleCalculationEngine.ResultHash("unused", new JsonObject { ["unexpectedInternalField"] = true }); }
            catch (Exception failure) { observed = failure; }
            Require(observed is InvalidOperationException && observed.InnerException is CalculationInputException,
                "A faulty internally generated Result must not become a user-input Blocked Result.");
        });
    }

    private static JsonObject MultiSubminute(JsonObject request)
    {
        var protoTask = request["activities"]![0]!.DeepClone();
        var protoRelation = request["relationships"]![0]!.DeepClone();
        var protoSource = request["syntheticSourceRecords"]![0]!.DeepClone();
        var tasks = new JsonArray(); var relations = new JsonArray();
        string[] ids = ["a4000000-0000-4000-8000-000000000001", "a4000000-0000-4000-8000-000000000002", "a4000000-0000-4000-8000-000000000003"];
        string[] raw = ["0.00125", "0.001875", "60"];
        long[] seconds = [36, 54, 60];
        for (int i = 0; i < ids.Length; i++)
        {
            var task = protoTask.DeepClone(); task["taskId"] = ids[i]; task["activityRevisionId"] = ids[i];
            var sourceId = $"d4000000-0000-4000-8000-{i + 1:000000000000}";
            var revisionId = $"e4000000-0000-4000-8000-{i + 1:000000000000}";
            var source = protoSource.DeepClone(); source["recordId"] = sourceId; source["revisionId"] = revisionId;
            source["sourceDocument"] = "tests/ScheduleDesk.Scheduling.Tests/QualityChecks.cs";
            source["meaning"] = "Independent A1.1 quality test only; not Frozen or engineering evidence.";
            request["syntheticSourceRecords"]!.AsArray().Add(source);
            task["sourceRecordId"] = sourceId; task["sourceRevisionId"] = revisionId;
            task["calculationDurationSeconds"] = seconds[i];
            task["originalDuration"]!["value"] = raw[i]; task["originalDuration"]!["unit"] = i < 2 ? "WorkingDay" : "Second";
            task["originalDuration"]!["sourceRecordId"] = sourceId; task["originalDuration"]!["sourceRevisionId"] = revisionId;
            task["originalDuration"]!["sourceFieldPath"] = "quality/two-independent-subminute/tasks/" + ids[i] + "/duration";
            tasks.Add(task);
            if (i < 2)
            {
                var relation = protoRelation.DeepClone(); relation["relationId"] = $"b4000000-0000-4000-8000-{i + 1:000000000000}";
                relation["predecessorTaskId"] = ids[i]; relation["successorTaskId"] = ids[2]; relations.Add(relation);
            }
        }
        request["activities"] = tasks; request["relationships"] = relations; request["constraints"] = new JsonArray();
        request["analysisTargets"]![0]!["targetTaskId"] = ids[2];
        request["scheduleVersionId"] = "f4000000-0000-4000-8000-000000000001";
        return request;
    }
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
