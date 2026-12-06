using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using ScheduleDesk.Scheduling;

internal static class BoundaryChecks
{
    private const string A = "f2000000-0000-4000-8000-000000000001";
    private const string B = "a2000000-0000-4000-8000-000000000022";
    private const string C = "b2000000-0000-4000-8000-000000000033";
    private const string D = "c2000000-0000-4000-8000-000000000044";

    internal static void Run(Action<string, Action> check, Func<string, string> fixture)
    {
        JsonObject Seed() => JsonNode.Parse(fixture("GD-001"))!["request"]!.DeepClone().AsObject();
        JsonObject Network((string Id, long Seconds)[] tasks, (string From, string To)[] links, string target, string start = "2027-01-06T08:00:00+08:00")
        {
            var r = Seed();
            r["scheduleVersionId"] = "e7000000-0000-4000-8000-000000000011";
            r["projectEarliestStart"]!["localDateTime"] = start;
            r["projectEarliestStart"]!["utcEpochSeconds"] = Utc(start);
            var prototypeTask = r["activities"]![0]!.DeepClone();
            var prototypeRelation = r["relationships"]![0]!.DeepClone();
            var array = new JsonArray();
            foreach (var (id, seconds) in tasks)
            {
                var t = prototypeTask!.DeepClone();
                t["taskId"] = id; t["activityRevisionId"] = id;
                t["calculationDurationSeconds"] = seconds;
                t["originalDuration"]!["value"] = seconds.ToString(CultureInfo.InvariantCulture);
                t["originalDuration"]!["unit"] = "Second";
                t["originalDuration"]!["sourceFieldPath"] = "independent-test/tasks/" + id;
                array.Add(t);
            }
            r["activities"] = array;
            array = new JsonArray();
            int i = 0;
            foreach (var (from, to) in links)
            {
                var relation = prototypeRelation!.DeepClone();
                relation["relationId"] = $"b3000000-0000-4000-8000-{++i:000000000000}";
                relation["predecessorTaskId"] = from; relation["successorTaskId"] = to;
                array.Add(relation);
            }
            r["relationships"] = array;
            r["constraints"] = new JsonArray();
            r["analysisTargets"]![0]!["targetTaskId"] = target;
            // Separate, stable synthetic source identity for these independently specified tests.
            const string source = "d9000000-0000-4000-8000-000000000001";
            const string revision = "d9000000-0000-4000-8000-000000000002";
            var sourceRecord = r["syntheticSourceRecords"]![0]!.DeepClone();
            sourceRecord["recordId"] = source; sourceRecord["revisionId"] = revision;
            sourceRecord["sourceDocument"] = "tests/ScheduleDesk.Scheduling.Tests/BoundaryChecks.cs";
            sourceRecord["sourceSection"] = "Run";
            sourceRecord["meaning"] = "Independent synthetic test definition; not Frozen or actual engineering evidence.";
            r["syntheticSourceRecords"] = new JsonArray(sourceRecord);
            r["projectEarliestStart"]!["sourceRecordId"] = source; r["projectEarliestStart"]!["sourceRevisionId"] = revision;
            foreach (var task in r["activities"]!.AsArray())
            {
                task!["sourceRecordId"] = source; task["sourceRevisionId"] = revision;
                task["originalDuration"]!["sourceRecordId"] = source; task["originalDuration"]!["sourceRevisionId"] = revision;
            }
            foreach (var relation in r["relationships"]!.AsArray())
            {
                relation!["sourceArtifactRef"] = source; relation["sourceRevisionId"] = revision;
                relation["originalLag"]!["sourceRecordId"] = source; relation["originalLag"]!["sourceRevisionId"] = revision;
            }
            return r;
        }
        ScheduleCalculationResult Calculate(JsonObject r) => new ScheduleCalculationEngine().Calculate(ScheduleCalculationRequest.FromRequestJson(r.ToJsonString()));
        JsonObject Task(ScheduleCalculationResult result, string id) => result.Result["scopeResults"]![0]!["tasks"]!.AsArray().Single(t => t!["taskId"]!.GetValue<string>() == id)!.AsObject();
        void Reject(JsonObject r)
        {
            var before = r.ToJsonString();
            var result = Calculate(r);
            Require(result.Result["calculationStatus"]!.GetValue<string>() == "Blocked", "Expected Blocked.");
            Require(result.Result["diagnostics"]!.AsArray().Count > 0, "Rejection requires a disclosed diagnostic.");
            Require(r.ToJsonString() == before, "Rejection mutated the input.");
        }
        check("Independent diamond: calendar arithmetic, reverse pass and nonzero Float", () =>
        {
            var r = Network([(A, 7200), (B, 14400), (C, 3600), (D, 3600)], [(A, B), (A, C), (B, D), (C, D)], D);
            var result = Calculate(r);
            var t = Task(result, C);
            Require(t["es"]!["localDateTime"]!.GetValue<string>() == "2027-01-06T10:00:00+08:00", "C ES must be 10:00.");
            Require(t["ef"]!["localDateTime"]!.GetValue<string>() == "2027-01-06T11:00:00+08:00", "C EF must be 11:00.");
            Require(t["ls"]!["localDateTime"]!.GetValue<string>() == "2027-01-06T13:00:00+08:00", "C LS must be 13:00.");
            foreach (var field in new[] { "startFloatSeconds", "finishFloatSeconds", "totalFloatSeconds", "freeFloatSeconds" })
                Require(t[field]!.GetValue<long>() == 10800, field + " must be 3 work hours.");
            var path = result.Result["scopeResults"]![0]!["drivingPaths"]![0]!;
            Require(path["taskIds"]!.AsArray().Select(v => v!.GetValue<string>()).SequenceEqual([A, B, D]), "Nonascending task identities must retain causal path order.");
        });
        check("Independent tied critical branches preserve both paths", () =>
        {
            var result = Calculate(Network([(A, 7200), (B, 7200), (D, 3600)], [(A, D), (B, D)], D));
            Require(result.Result["scopeResults"]![0]!["drivingPaths"]!.AsArray().Count == 2, "Two equal driving paths were expected.");
        });
        check("Semantic set permutation preserves InputHash, CoreOutputHash and Result", () =>
        {
            var r = Network([(A, 7200), (B, 3600), (D, 3600)], [(A, D), (B, D)], D);
            var one = Calculate(r);
            r["activities"] = new JsonArray(r["activities"]!.AsArray().Reverse().Select(n => n!.DeepClone()).ToArray());
            r["relationships"] = new JsonArray(r["relationships"]!.AsArray().Reverse().Select(n => n!.DeepClone()).ToArray());
            var two = Calculate(r);
            Require(one.InputHash == two.InputHash && one.CoreOutputHash == two.CoreOutputHash && JsonNode.DeepEquals(one.Result, two.Result), "Input ordering changed semantic output.");
        });
        check("Result snapshot cannot be mutated through the public API", () =>
        {
            var result = Calculate(Network([(A, 3600)], [], A));
            var changed = result.Result; changed["calculationStatus"] = "Blocked";
            Require(result.Result["calculationStatus"]!.GetValue<string>() == "Computed", "Result was not deeply immutable.");
        });
        check("C5 backward Finish upper bound in overnight gap snaps to a legal Finish", () =>
        {
            var r = Network([(A, 28800), (B, 3600)], [(A, B)], B, "2027-01-04T08:00:00+08:00");
            var c5 = JsonNode.Parse(fixture("GD-044-v1"))!["request"]!["calendars"]![0]!.DeepClone();
            r["calendars"]!.AsArray().Add(c5);
            r["activities"]![0]!["calendarId"] = c5["calendarId"]!.DeepClone();
            var snet = Seed()["constraints"]![0]!.DeepClone(); snet["appliesToTaskId"] = B;
            snet["instant"]!["localDateTime"] = "2027-01-05T08:00:00+08:00"; snet["instant"]!["utcEpochSeconds"] = Utc("2027-01-05T08:00:00+08:00");
            snet["sourceRecordId"] = r["syntheticSourceRecords"]![0]!["recordId"]!.DeepClone();
            snet["sourceRevisionId"] = r["syntheticSourceRecords"]![0]!["revisionId"]!.DeepClone();
            r["constraints"] = new JsonArray(snet);
            var result = Calculate(r); var a = Task(result, A);
            Require(a["lf"]!["localDateTime"]!.GetValue<string>() == "2027-01-04T17:00:00+08:00", "LF must be Monday 17:00, not Tuesday 08:00.");
            Require(a["finishFloatSeconds"]!.GetValue<long>() == 0 && a["freeFloatSeconds"]!.GetValue<long>() == 0, "Overnight nonwork must not create Float.");
        });
        check("C5 FS+0 at lunch endpoint starts successor at 13:00", () =>
        {
            var r = Network([(A, 14400), (B, 3600)], [(A, B)], B, "2027-01-04T08:00:00+08:00");
            var c5 = JsonNode.Parse(fixture("GD-044-v1"))!["request"]!["calendars"]![0]!.DeepClone();
            r["calendars"]!.AsArray().Add(c5);
            foreach (var t in r["activities"]!.AsArray()) t!["calendarId"] = c5["calendarId"]!.DeepClone();
            var result = Calculate(r);
            Require(Task(result, A)["ef"]!["localDateTime"]!.GetValue<string>() == "2027-01-04T12:00:00+08:00", "Expected lunch boundary Finish.");
            Require(Task(result, B)["es"]!["localDateTime"]!.GetValue<string>() == "2027-01-04T13:00:00+08:00", "Ordinary activity cannot start in the lunch gap.");
        });
        check("Arbitrarily long Decimal fraction is rejected without Decimal rounding", () =>
        {
            var r = Network([(A, 288)], [], A);
            r["activities"]![0]!["originalDuration"]!["value"] = "0.010000000000000000000000000000000000001";
            r["activities"]![0]!["originalDuration"]!["unit"] = "WorkingDay"; Reject(r);
        });
        check("Exact conversion Int64 overflow is Blocked", () =>
        {
            var r = Network([(A, 1)], [], A);
            r["activities"]![0]!["originalDuration"]!["value"] = "9223372036854775808"; Reject(r);
        });
        check("Original Lag disagrees with stored zero Lag and is Blocked", () =>
        {
            var r = Network([(A, 3600), (B, 3600)], [(A, B)], B);
            r["relationships"]![0]!["originalLag"]!["value"] = "1"; Reject(r);
        });
        check("Unapproved embedded task semantics cannot be ignored", () =>
        {
            var r = Network([(A, 3600)], [], A); r["activities"]![0]!["embeddedConstraintType"] = "SNET"; Reject(r);
        });
        foreach (var kind in new[] { "SS", "FF", "SF" })
            check("Unsupported " + kind + " is Blocked", () =>
            {
                var r = Network([(A, 3600), (B, 3600)], [(A, B)], B);
                r["relationships"]![0]!["kind"] = kind; Reject(r);
            });
        check("Nonzero Lag is Blocked", () =>
        {
            var r = Network([(A, 3600), (B, 3600)], [(A, B)], B); r["relationships"]![0]!["lagSeconds"] = -60; Reject(r);
        });
        check("Invalid task reference is Blocked", () =>
        {
            var r = Network([(A, 3600), (B, 3600)], [(A, B)], B); r["relationships"]![0]!["predecessorTaskId"] = C; Reject(r);
        });
        check("Missing C5 session inside declared coverage is Blocked", () =>
        {
            var r = JsonNode.Parse(fixture("GD-044-v1"))!["request"]!.DeepClone().AsObject();
            r["calendars"]![0]!["resolvedWorkIntervals"]!.AsArray().RemoveAt(0); Reject(r);
        });
        check("Fractional-second actual instant is Blocked", () =>
        {
            var r = Network([(A, 3600)], [], A); r["projectEarliestStart"]!["localDateTime"] = "2027-01-06T08:00:00.1+08:00"; Reject(r);
        });
        check("Changing calculation quantum is Blocked", () =>
        {
            var r = Network([(A, 3600)], [], A); r["durationQuantum"] = "Ticks"; Reject(r);
        });
        check("Unknown target and explicit target date are Blocked", () =>
        {
            var r = Network([(A, 3600)], [], C); Reject(r);
            r["analysisTargets"]![0]!["targetTaskId"] = A; r["analysisTargets"]![0]!["anchorBasis"] = "ExplicitTargetDate"; Reject(r);
        });
        check("Non-positive duration is Blocked", () =>
        {
            var r = Network([(A, 0)], [], A); Reject(r);
        });
        check("Canonical fixed byte vector matches published SHA-256", () =>
        {
            var vector = JsonNode.Parse("""{"activities":[{"durationSeconds":288,"taskId":"A"}],"projectId":"P","timeBasis":"BaselineNetwork"}""")!;
            Require(CanonicalHash.Hash(vector) == "sha256:d38cfb2875e7127c9ac69c5e40b3677db0fc0c804fe17ba9a4367d355831b6ab", "Fixed vector differs.");
        });
        check("Canonical Unicode scalar order, raw UTF-8 and NFC", () =>
        {
            var node = JsonNode.Parse("""{"𐀀":"工程😀","\uE000":"e\u0301"}""")!;
            Require(Encoding.UTF8.GetString(CanonicalHash.Bytes(node)) == "{\"\":\"é\",\"𐀀\":\"工程😀\"}", "Canonical Unicode bytes differ.");
        });
        check("Canonical path arrays preserve causal order", () =>
        {
            var node = JsonNode.Parse("""{"drivingPaths":[{"taskIds":["Z","A"],"relationIds":["R2","R1"]}]}""")!;
            Require(Encoding.UTF8.GetString(CanonicalHash.Bytes(node)).Contains("\"taskIds\":[\"Z\",\"A\"]"), "Task chain was sorted.");
            Require(Encoding.UTF8.GetString(CanonicalHash.Bytes(node)).Contains("\"relationIds\":[\"R2\",\"R1\"]"), "Relation chain was sorted.");
        });
        check("Structural Int64 overflow and NFC duplicate JSON keys are rejected", () =>
        {
            foreach (var invalid in new[] { """{"n":9223372036854775808}""", """{"é":1,"e\u0301":2}""", """{"n":1.5}""" })
            {
                bool rejected = false;
                try { _ = ScheduleCalculationRequest.FromRequestJson(invalid); }
                catch (CalculationInputException) { rejected = true; }
                Require(rejected, "Invalid canonical JSON was accepted.");
            }
        });
    }
    private static long Utc(string text) => DateTimeOffset.Parse(text, CultureInfo.InvariantCulture).ToUnixTimeSeconds();
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
}
