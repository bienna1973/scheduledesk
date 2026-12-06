using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Numerics;

namespace ScheduleDesk.Scheduling;

/// <summary>Immutable JSON snapshot for ScheduleCalculationRequest 1.0.0.</summary>
public sealed class ScheduleCalculationRequest
{
    private readonly string _json;
    public JsonObject Snapshot => (JsonObject)JsonNode.Parse(_json)!;
    private ScheduleCalculationRequest(JsonObject request) => _json = request.ToJsonString();
    public static ScheduleCalculationRequest FromRequestJson(string requestJson) =>
        new(CanonicalHash.ParseStrict(requestJson) as JsonObject ?? throw new CalculationInputException("Request root must be an object."));
    public static ScheduleCalculationRequest FromFixtureJson(string fixtureJson)
    {
        var root = CanonicalHash.ParseStrict(fixtureJson) as JsonObject ?? throw new CalculationInputException("Fixture root must be an object.");
        var request = root["request"] as JsonObject ?? throw new CalculationInputException("Fixture.request is required.");
        return new ScheduleCalculationRequest((JsonObject)request.DeepClone());
    }
}

public sealed class ScheduleCalculationResult
{
    private readonly string _json;
    public JsonObject Result => JsonNode.Parse(_json)!.AsObject();
    public string InputHash { get; }
    public string CoreOutputHash { get; }
    public string EngineVersion => "ScheduleDesk.Scheduling@0.1.1-QUALITY-01";
    internal ScheduleCalculationResult(JsonObject result, string inputHash, string coreOutputHash)
    {
        _json = result.ToJsonString();
        InputHash = inputHash; CoreOutputHash = coreOutputHash;
    }
}
public sealed class CalculationInputException : Exception
{
    public IReadOnlyList<string> AffectedIds { get; }
    public CalculationInputException(string message, IEnumerable<string>? affectedIds = null) : base(message) =>
        AffectedIds = Array.AsReadOnly((affectedIds ?? []).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray());
}

public sealed class ScheduleCalculationEngine
{
    private readonly Action? _calculationCheckpoint;
    public ScheduleCalculationEngine() { }
    // Internal-only seam to prove that unexpected faults escape as failures, never business Blocked.
    internal ScheduleCalculationEngine(Action calculationCheckpoint) => _calculationCheckpoint = calculationCheckpoint;
    private const string ResultSchema = "ScheduleCalculationResult-1.0.1";
    private const string Rules = "CORE-M0-01-BASELINE-P0-1.0.0";
    private const string SupportId = "BASELINE-CORE-A";
    private const string SupportVersion = "1.0.0";
    private const string HashId = "CORE-CANONICAL";
    private const string HashVersion = "1.0.1";
    private const int OffsetSeconds = 28_800;
    private const string ComputedPrecision = "computed-to-second-from-integer-second-duration";

    public ScheduleCalculationResult Calculate(ScheduleCalculationRequest immutableRequest)
    {
        ArgumentNullException.ThrowIfNull(immutableRequest);
        var req = immutableRequest.Snapshot;
        CalculationInputShape.Validate(req);
        var inputHash = CanonicalHash.DigestRequest(req);
        try { ValidateRequest(req); }
        catch (CalculationInputException rejection) { return Blocked(req, inputHash, rejection); }
        try
        {
        _calculationCheckpoint?.Invoke();
        var calendars = req["calendars"]!.AsArray().Select(n => new Calendar(n!.AsObject())).ToDictionary(c => c.Id, StringComparer.Ordinal);
        var tasks = req["activities"]!.AsArray().Select(n => new Activity(n!.AsObject(), calendars)).ToDictionary(a => a.Id, StringComparer.Ordinal);
        var relationships = req["relationships"]!.AsArray().Select(n => n!.AsObject()).OrderBy(r => S(r["relationId"]), StringComparer.Ordinal).ToArray();
        var constraints = req["constraints"]!.AsArray().Select(n => n!.AsObject()).OrderBy(c => S(c["constraintId"]), StringComparer.Ordinal).ToArray();
        var order = TopologicalOrder(tasks, relationships);
        var projectStart = Epoch(req["projectEarliestStart"]!.AsObject());
        var es = new Dictionary<string, long>(StringComparer.Ordinal);
        var ef = new Dictionary<string, long>(StringComparer.Ordinal);
        var forwardEvidence = tasks.Keys.ToDictionary(id => id, _ => new JsonArray(), StringComparer.Ordinal);

        foreach (var id in order)
        {
            var task = tasks[id];
            long lower = projectStart;
            bool hasIncoming = relationships.Any(r => S(r["successorTaskId"]) == id);
            JsonObject? projectEvidence = null;
            if (!hasIncoming)
            {
                projectEvidence = new JsonObject { ["kind"] = "ProjectEarliestStartLowerBound", ["source"] = "request.projectEarliestStart", ["limit"] = ResultInstant(projectStart) };
                forwardEvidence[id].Add(projectEvidence);
            }
            foreach (var c in constraints.Where(c => S(c["appliesToTaskId"]) == id))
            {
                long limit = Epoch(c["instant"]!.AsObject());
                bool effective = limit >= lower;
                if (effective) lower = limit;
                forwardEvidence[id].Add(new JsonObject
                {
                    ["kind"] = "SNETLowerBound", ["constraintId"] = S(c["constraintId"]), ["constraintRevisionId"] = S(c["revisionId"]),
                    ["appliesToTaskId"] = id, ["limit"] = ResultInstant(limit), ["effective"] = effective,
                    ["sourceRecordId"] = S(c["sourceRecordId"]), ["sourceRevisionId"] = S(c["sourceRevisionId"])
                });
            }
            foreach (var r in relationships.Where(r => S(r["successorTaskId"]) == id))
            {
                var pred = S(r["predecessorTaskId"]);
                var relationBound = ef[pred];
                bool effective = relationBound >= lower;
                lower = Math.Max(lower, relationBound);
                forwardEvidence[id].Add(new JsonObject
                {
                    ["kind"] = "FSZeroLag", ["relationId"] = S(r["relationId"]), ["relationRevisionId"] = S(r["revisionId"]),
                    ["predecessorTaskId"] = pred, ["predecessorEndpoint"] = "Finish", ["predecessorInstant"] = ResultInstant(ef[pred]),
                    ["successorEndpoint"] = "Start", ["successorInstant"] = ResultInstant(relationBound), ["lagSeconds"] = 0L,
                    ["lagCalendarId"] = S(r["lagCalendarId"]), ["effective"] = effective,
                    ["sourceArtifactRef"] = S(r["sourceArtifactRef"]), ["sourceRevisionId"] = S(r["sourceRevisionId"])
                });
            }
            es[id] = task.Calendar.NextStart(lower, task.Duration);
            ef[id] = task.Calendar.Advance(es[id], task.Duration);
            if (projectEvidence is not null && es[id] == projectStart) projectEvidence["effective"] = true;
            foreach (var entry in forwardEvidence[id].OfType<JsonObject>())
            {
                if (S(entry["kind"]) == "FSZeroLag")
                {
                    entry["effective"] = Epoch(entry["predecessorInstant"]!.AsObject()) == lower;
                    entry["successorInstant"] = ResultInstant(es[id]);
                }
                if (S(entry["kind"]) == "SNETLowerBound") entry["effective"] = Epoch(entry["limit"]!.AsObject()) == lower;
            }
        }

        var target = req["analysisTargets"]!.AsArray()[0]!.AsObject();
        var targetTask = S(target["targetTaskId"]);
        var closure = new HashSet<string>(StringComparer.Ordinal) { targetTask };
        for (var index = order.Count - 1; index >= 0; index--)
            if (closure.Contains(order[index]))
                foreach (var r in relationships.Where(r => S(r["successorTaskId"]) == order[index])) closure.Add(S(r["predecessorTaskId"]));
        if (closure.Count != tasks.Count)
            throw new CalculationInputException("This A1 result projection requires all activities in the single Finish target predecessor closure; OutOfScope results are unsupported.");
        var targetInstant = ef[targetTask];
        var ls = new Dictionary<string, long>(StringComparer.Ordinal);
        var lf = new Dictionary<string, long>(StringComparer.Ordinal);
        var backwardEvidence = tasks.Keys.ToDictionary(id => id, _ => new JsonArray(), StringComparer.Ordinal);
        var outgoing = relationships.GroupBy(r => S(r["predecessorTaskId"])).ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.Ordinal);
        foreach (var id in order.AsEnumerable().Reverse())
        {
            var task = tasks[id];
            long finishLimit;
            if (id == targetTask)
            {
                finishLimit = targetInstant;
                var targetEvidence = new JsonObject
                {
                    ["kind"] = tasks.Count == 1 ? "TerminalFinishTargetVirtualBoundary" : "SingleFinishEarliestTarget",
                    ["scopeId"] = S(target["scopeId"]), ["targetInstant"] = ResultInstant(targetInstant)
                };
                if (tasks.Count == 1) targetEvidence["basis"] = "current earliest achievable endpoint";
                else
                {
                    targetEvidence["targetEndpoint"] = "Finish";
                    targetEvidence["derivedLatestStart"] = ResultInstant(task.Calendar.Retreat(finishLimit, task.Duration));
                }
                backwardEvidence[id].Add(targetEvidence);
            }
            else
            {
                var successors = outgoing.GetValueOrDefault(id) ?? [];
                if (successors.Length == 0) throw new CalculationInputException($"Task {id} is outside the selected Finish target's predecessor closure.");
                finishLimit = long.MaxValue;
                foreach (var r in successors)
                {
                    var successor = S(r["successorTaskId"]);
                    var successorLs = ls[successor];
                    finishLimit = Math.Min(finishLimit, successorLs);
                    var legalFinish = task.Calendar.LatestFinishAtOrBefore(successorLs);
                    backwardEvidence[id].Add(new JsonObject
                    {
                        ["kind"] = "FSZeroLagSuccessorStartUpperBound", ["relationId"] = S(r["relationId"]),
                        ["successorLatestStart"] = ResultInstant(successorLs), ["predecessorLatestFinish"] = ResultInstant(legalFinish),
                        ["activityCalendarId"] = task.Calendar.Id, ["durationSeconds"] = task.Duration,
                        ["derivedLatestStart"] = ResultInstant(task.Calendar.Retreat(legalFinish, task.Duration))
                    });
                }
            }
            lf[id] = task.Calendar.LatestFinishAtOrBefore(finishLimit);
            ls[id] = task.Calendar.Retreat(lf[id], task.Duration);
        }

        var scopeId = S(target["scopeId"]);
        var pathArray = DrivingPaths(targetTask, relationships, tasks, ef, es);
        var taskResults = new JsonArray();
        foreach (var id in tasks.Keys.OrderBy(x => x, StringComparer.Ordinal))
        {
            var t = tasks[id];
            var resultTask = new JsonObject
            {
                ["taskId"] = id, ["activityRevisionId"] = S(t.Json["activityRevisionId"]), ["nodeKind"] = "CpmActivity",
                ["scopeMembership"] = "InScope", ["calendarId"] = t.Calendar.Id, ["calendarRevisionId"] = t.Calendar.RevisionId,
                ["durationSeconds"] = t.Duration, ["es"] = ResultInstant(es[id]), ["ef"] = ResultInstant(ef[id]),
                ["ls"] = ResultInstant(ls[id]), ["lf"] = ResultInstant(lf[id]),
                ["startFloatSeconds"] = t.Calendar.WorkingSecondsBetween(es[id], ls[id]),
                ["finishFloatSeconds"] = t.Calendar.WorkingSecondsBetween(ef[id], lf[id]),
                ["totalFloatSeconds"] = t.Calendar.WorkingSecondsBetween(es[id], ls[id]),
                ["freeFloatSeconds"] = FreeFloat(id, t, tasks, relationships, ef, es, targetTask, targetInstant),
                ["forwardEvidence"] = forwardEvidence[id].DeepClone(), ["backwardEvidence"] = backwardEvidence[id].DeepClone()
            };
            if (t.Duration % 60 != 0 && t.Json["sourceRecordId"] is not null && t.Json["sourceRevisionId"] is not null)
            {
                resultTask["sourceRecordId"] = S(t.Json["sourceRecordId"]);
                resultTask["sourceRevisionId"] = S(t.Json["sourceRevisionId"]);
            }
            if (t.Json["originalDuration"] is JsonObject od && t.Duration % 60 != 0) resultTask["originalDuration"] = od.DeepClone();
            taskResults.Add(resultTask);
        }
        var scope = new JsonObject
        {
            ["scopeId"] = scopeId, ["targetTaskId"] = targetTask, ["targetEndpoint"] = "Finish", ["anchorBasis"] = "EarliestAchievableEndpoint",
            ["targetInstant"] = ResultInstant(targetInstant),
            ["scopeMembershipTaskIds"] = new JsonArray(tasks.Keys.OrderBy(x => x, StringComparer.Ordinal).Select(x => (JsonNode?)JsonValue.Create(x)).ToArray()),
            ["tasks"] = taskResults, ["drivingPaths"] = pathArray, ["milestones"] = new JsonArray(), ["diagnostics"] = new JsonArray()
        };
        var result = new JsonObject
        {
            ["resultSchemaVersion"] = ResultSchema, ["projectId"] = S(req["projectId"]), ["scheduleVersionId"] = S(req["scheduleVersionId"]),
            ["timeBasis"] = "BaselineNetwork", ["rulesVersion"] = Rules, ["supportProfileId"] = SupportId,
            ["supportProfileVersion"] = SupportVersion, ["dataDate"] = req["dataDate"]?.DeepClone(),
            ["scopeResults"] = new JsonArray(scope), ["effectiveRelationships"] = EffectiveRelationships(relationships, ef, es, scopeId, pathArray),
            ["effectiveConstraints"] = EffectiveConstraints(constraints, es),
            ["calendarEvidence"] = CalendarEvidence(req, calendars, es, ef, tasks), ["excludedSemantics"] = new JsonArray(),
            ["unsupportedSemantics"] = new JsonArray(), ["diagnostics"] = new JsonArray(), ["calculationStatus"] = "Computed"
        };
        var conversions = tasks.Values.Where(t => t.Duration % 60 != 0).Select(t => t.Json).OrderBy(a => S(a["taskId"]), StringComparer.Ordinal).ToArray();
        // Validation blocks unsupported multi-activity witness cardinality; never silently drop it.
        var conversion = conversions.SingleOrDefault();
        if (conversion is not null)
        {
            var original = conversion["originalDuration"]!.AsObject();
            result["durationConversionEvidence"] = new JsonObject
            {
                ["originalValue"] = S(original["value"]), ["originalUnit"] = S(original["unit"]),
                ["projectMinutesPerWorkingDay"] = original["projectMinutesPerWorkingDay"]?.DeepClone(),
                ["exactSeconds"] = Long(conversion["calculationDurationSeconds"]).ToString(CultureInfo.InvariantCulture),
                ["calculationDurationSeconds"] = Long(conversion["calculationDurationSeconds"]), ["roundingApplied"] = false,
                ["sourceFieldPath"] = S(original["sourceFieldPath"]), ["sourceRecordId"] = S(original["sourceRecordId"]),
                ["sourceRevisionId"] = S(original["sourceRevisionId"])
            };
        }
        var outputHash = ResultHash(inputHash, result);
        return new ScheduleCalculationResult(result, inputHash, outputHash);
        }
        catch (CalculationInputException rejection)
        {
            return Blocked(req, inputHash, rejection);
        }
    }
    internal static string ResultHash(string inputHash, JsonObject result)
    {
        try { return CanonicalHash.DigestOutput(HashId, HashVersion, inputHash, result); }
        catch (CalculationInputException failure)
        {
            throw new InvalidOperationException("Internal Result construction violates the published hash projection.", failure);
        }
    }

    private static ScheduleCalculationResult Blocked(JsonObject req, string inputHash, CalculationInputException rejection)
    {
        var result = new JsonObject
        {
            ["resultSchemaVersion"] = ResultSchema, ["projectId"] = S(req["projectId"]),
            ["scheduleVersionId"] = S(req["scheduleVersionId"]), ["timeBasis"] = S(req["timeBasis"]),
            ["rulesVersion"] = S(req["rulesVersion"]), ["supportProfileId"] = S(req["supportProfileId"]),
            ["supportProfileVersion"] = S(req["supportProfileVersion"]), ["dataDate"] = req["dataDate"]?.DeepClone(),
            ["scopeResults"] = new JsonArray(), ["effectiveRelationships"] = new JsonArray(),
            ["effectiveConstraints"] = new JsonArray(), ["calendarEvidence"] = new JsonArray(),
            ["excludedSemantics"] = new JsonArray(), ["unsupportedSemantics"] = new JsonArray(),
            ["diagnostics"] = new JsonArray(new JsonObject
            {
                ["code"] = "A1-PROFILE-REJECTION-DRAFT", ["severity"] = "Error",
                ["affectedIds"] = new JsonArray(rejection.AffectedIds.Select(id => (JsonNode?)JsonValue.Create(id)).ToArray()), ["detail"] = rejection.Message,
                ["approvalStatus"] = "Diagnostic contract approval pending"
            }),
            ["calculationStatus"] = "Blocked"
        };
        return new ScheduleCalculationResult(result, inputHash, ResultHash(inputHash, result));
    }

    private static long FreeFloat(string id, Activity task, IReadOnlyDictionary<string, Activity> tasks, JsonObject[] relations, IReadOnlyDictionary<string, long> ef, IReadOnlyDictionary<string, long> es, string targetId, long target)
    {
        var successors = relations.Where(r => S(r["predecessorTaskId"]) == id).Select(r => S(r["successorTaskId"])).ToArray();
        if (successors.Length == 0) return id == targetId ? task.Calendar.WorkingSecondsBetween(ef[id], target) : 0;
        var latestStart = successors.Select(s => task.Calendar.Retreat(task.Calendar.LatestFinishAtOrBefore(es[s]), task.Duration)).Min();
        var earliestStart = task.Calendar.Retreat(ef[id], task.Duration);
        return task.Calendar.WorkingSecondsBetween(earliestStart, latestStart);
    }

    private static JsonArray DrivingPaths(string target, JsonObject[] relations, IReadOnlyDictionary<string, Activity> tasks, IReadOnlyDictionary<string, long> ef, IReadOnlyDictionary<string, long> es)
    {
        var paths = new List<(List<string> Tasks, List<string> Relations)>();
        void Walk(string id, List<string> taskChain, List<string> relationChain)
        {
            taskChain.Insert(0, id);
            var incoming = relations.Where(r =>
            {
                if (S(r["successorTaskId"]) != id) return false;
                var predecessor = S(r["predecessorTaskId"]);
                return tasks[id].Calendar.NextStart(ef[predecessor], tasks[id].Duration) == es[id];
            }).ToArray();
            if (incoming.Length == 0) paths.Add((taskChain, relationChain));
            else foreach (var r in incoming) Walk(S(r["predecessorTaskId"]), new(taskChain), new(relationChain.Prepend(S(r["relationId"]))));
        }
        Walk(target, [], []);
        var output = new JsonArray();
        foreach (var path in paths.OrderBy(p => string.Join("|", p.Tasks), StringComparer.Ordinal))
            output.Add(new JsonObject
            {
                ["taskIds"] = new JsonArray(path.Tasks.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray()),
                ["relationIds"] = new JsonArray(path.Relations.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray())
            });
        return output;
    }

    private static JsonArray EffectiveRelationships(JsonObject[] relations, IReadOnlyDictionary<string, long> ef, IReadOnlyDictionary<string, long> es, string scopeId, JsonArray paths)
    {
        var driving = paths.SelectMany(p => p!["relationIds"]!.AsArray().Select(S)).ToHashSet(StringComparer.Ordinal);
        var result = new JsonArray();
        foreach (var relation in relations.OrderBy(r => S(r["relationId"]), StringComparer.Ordinal))
        {
            var item = (JsonObject)relation.DeepClone();
            item.Remove("scope");
            item["effectiveEndpoints"] = new JsonObject { ["predecessorFinish"] = ResultInstant(ef[S(relation["predecessorTaskId"])]), ["successorStart"] = ResultInstant(es[S(relation["successorTaskId"])]) };
            item["drivingForScopeIds"] = driving.Contains(S(relation["relationId"])) ? new JsonArray(JsonValue.Create(scopeId)) : new JsonArray();
            result.Add(item);
        }
        return result;
    }

    private static JsonArray EffectiveConstraints(JsonObject[] constraints, IReadOnlyDictionary<string, long> es)
    {
        var result = new JsonArray();
        foreach (var c in constraints.OrderBy(c => S(c["constraintId"]), StringComparer.Ordinal))
        {
            var item = (JsonObject)c.DeepClone();
            item["instant"] = ResultInstant(Epoch(c["instant"]!.AsObject()));
            item["bindingAtEarliestStart"] = Epoch(c["instant"]!.AsObject()) == es[S(c["appliesToTaskId"])];
            result.Add(item);
        }
        return result;
    }

    private static JsonArray CalendarEvidence(JsonObject request, IReadOnlyDictionary<string, Calendar> calendars, IReadOnlyDictionary<string, long> es, IReadOnlyDictionary<string, long> ef, IReadOnlyDictionary<string, Activity> tasks)
    {
        var result = new JsonArray();
        foreach (var c in calendars.Values.OrderBy(c => c.Id, StringComparer.Ordinal))
        {
            if (!tasks.Values.Any(t => t.Calendar.Id == c.Id)) continue;
            var intervals = new JsonArray();
            long earliest = tasks.Values.Where(t => t.Calendar.Id == c.Id).Min(t => es[t.Id]);
            long latest = tasks.Values.Where(t => t.Calendar.Id == c.Id).Max(t => ef[t.Id]);
            foreach (var i in c.Intervals.Where(i => i.Start < latest && i.End > earliest))
                intervals.Add(new JsonObject { ["start"] = ResultInstant(i.Start), ["endExclusive"] = ResultInstant(i.End), ["intervalSemantics"] = "[start,end)" });
            result.Add(new JsonObject
            {
                ["calendarId"] = c.Id, ["revisionId"] = c.RevisionId, ["calendarKey"] = c.Key, ["resolvedIntervalsUsed"] = intervals,
                ["sourceRecordId"] = c.SourceRecordId, ["calendarSourceRevisionId"] = S(c.Json["syntheticSourceRecord"]!["recordRevisionId"]),
                ["fixedOffsetSeconds"] = 28800, ["tzdbVersion"] = null
            });
        }
        return result;
    }

    private static void ValidateRequest(JsonObject req)
    {
        string[] required = ["requestSchemaVersion", "projectId", "scheduleVersionId", "rulesVersion", "supportProfileId", "supportProfileVersion", "hashProfileId", "hashProfileVersion", "projectEarliestStart", "calendars", "activities", "relationships", "constraints", "analysisTargets", "actuals", "remainingWorkRecords", "timeBasis"];
        foreach (var key in required) if (!req.ContainsKey(key)) throw new CalculationInputException($"Missing Request field: {key}.");
        if (S(req["requestSchemaVersion"]) != "ScheduleCalculationRequest-1.0.0" || S(req["rulesVersion"]) != Rules ||
            S(req["supportProfileId"]) != SupportId || S(req["supportProfileVersion"]) != SupportVersion ||
            S(req["hashProfileId"]) != HashId || S(req["hashProfileVersion"]) != HashVersion || S(req["timeBasis"]) != "BaselineNetwork")
            throw new CalculationInputException("Request profile versions or TimeBasis are outside BASELINE-CORE-A@1.0.0.");
        foreach (var name in new[] { "instantQuantum", "durationQuantum", "lagQuantum" })
            if (S(req[name]) != "Int64Seconds") throw new CalculationInputException("Only Int64Seconds is supported.");
        CheckUuid(req, "projectId"); CheckUuid(req, "scheduleVersionId");
        if (S(req["purpose"]) != "Baseline" || S(req["sourceVersionKind"]) != "SyntheticV0" ||
            req["timeZoneRulesVersion"] is not null || req["dataDate"] is not null)
            throw new CalculationInputException("Only the declared synthetic Baseline profile without Actual/DataDate or regional timezone processing is supported.");
        if (req["excludedInputs"]!.AsArray().Count != 0) throw new CalculationInputException("Excluded input semantics cannot be silently omitted.");
        ValidateTimeDeclarations(req);
        if (req["actuals"]!.AsArray().Count != 0 || req["remainingWorkRecords"]!.AsArray().Count != 0) throw new CalculationInputException("Actuals and RemainingWorkRecords are unsupported.");
        EnsureUnique(req["syntheticSourceRecords"]!.AsArray(), "recordId", "SourceRecordId");
        var sourceRevisions = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var sourceNode in req["syntheticSourceRecords"]!.AsArray())
        {
            var source = sourceNode!.AsObject(); CheckUuid(source, "recordId"); CheckUuid(source, "revisionId");
            if (source["synthetic"]?.GetValue<bool>() != true || source["notExternalEvidence"]?.GetValue<bool>() != true)
                throw new CalculationInputException("Only explicitly synthetic fixture sources are supported.");
            sourceRevisions.Add(S(source["recordId"]), S(source["revisionId"]));
        }
        if (req["analysisTargets"]!.AsArray().Count != 1) throw new CalculationInputException("Exactly one AnalysisTarget is supported.");
        var target = req["analysisTargets"]!.AsArray()[0]!.AsObject();
        EnsureFields(target, "scopeId targetTaskId endpoint targetDate targetSourceRef anchorBasis targetSource");
        CheckUuid(target, "scopeId");
        if (S(target["endpoint"]) != "Finish" || S(target["anchorBasis"]) != "EarliestAchievableEndpoint" || target["targetDate"] is not null) throw new CalculationInputException("Only a single earliest-achievable Finish target is supported.");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var n in req["activities"]!.AsArray())
        {
            var a = n!.AsObject(); var id = S(a["taskId"]);
            EnsureFields(a, "taskId activityRevisionId nodeKind originalDuration calculationDurationSeconds calendarId sourceRecordId sourceRevisionId");
            CheckUuid(a, "taskId"); CheckUuid(a, "activityRevisionId");
            CheckSource(a, sourceRevisions);
            if (!ids.Add(id)) throw new CalculationInputException($"Duplicate TaskId {id}.");
            if (S(a["nodeKind"]) != "CpmActivity") throw new CalculationInputException("Only positive-duration CpmActivity is supported.");
            long duration = Long(a["calculationDurationSeconds"]);
            if (duration <= 0) throw new CalculationInputException("Activity duration must be positive.");
            var od = a["originalDuration"]!.AsObject();
            CheckSource(od, sourceRevisions);
            if (ExactSeconds(od) != duration) throw new CalculationInputException($"Duration conversion disagrees with calculationDurationSeconds for {id}.");
        }
        if (ids.Count == 0) throw new CalculationInputException("At least one positive-duration activity is required.");
        var subminuteTaskIds = req["activities"]!.AsArray()
            .Where(a => Long(a!["calculationDurationSeconds"]) % 60 != 0)
            .Select(a => S(a!["taskId"])).Order(StringComparer.Ordinal).ToArray();
        if (subminuteTaskIds.Length > 1)
            throw new CalculationInputException(
                "Multiple exact subminute activities require a task-keyed durationConversionEvidence collection. " +
                "Result 1.0.1 has no approved collection shape; pending contract review. Original values, seconds and source identities remain in the immutable Request.",
                subminuteTaskIds);
        EnsureUnique(req["calendars"]!.AsArray(), "calendarId", "CalendarId");
        EnsureUnique(req["relationships"]!.AsArray(), "relationId", "RelationId");
        EnsureUnique(req["constraints"]!.AsArray(), "constraintId", "ConstraintId");
        var calendars = req["calendars"]!.AsArray().Select(n => new Calendar(n!.AsObject())).ToDictionary(c => c.Id, StringComparer.Ordinal);
        foreach (var a in req["activities"]!.AsArray()) if (!calendars.ContainsKey(S(a!["calendarId"]))) throw new CalculationInputException("Unknown activity CalendarId.");
        foreach (var rNode in req["relationships"]!.AsArray())
        {
            var r = rNode!.AsObject();
            EnsureFields(r, "relationId revisionId predecessorTaskId successorTaskId kind lagSeconds lagCalendarId scope sourceArtifactRef originalLag sourceRevisionId");
            CheckUuid(r, "relationId"); CheckUuid(r, "revisionId");
            if (S(r["kind"]) != "FS" || Long(r["lagSeconds"]) != 0) throw new CalculationInputException("Only FS+0 relationships are supported.");
            if (S(r["scope"]) != "CpmLogic" || ExactSeconds(r["originalLag"]!.AsObject()) != 0)
                throw new CalculationInputException("Only CPM FS relations with exactly converted zero original Lag are supported.");
            CheckSource(r["originalLag"]!.AsObject(), sourceRevisions);
            if (!sourceRevisions.TryGetValue(S(r["sourceArtifactRef"]), out var revision) || revision != S(r["sourceRevisionId"]))
                throw new CalculationInputException("Relationship provenance is unresolved.");
            if (!ids.Contains(S(r["predecessorTaskId"])) || !ids.Contains(S(r["successorTaskId"]))) throw new CalculationInputException("Relationship references an unknown task.");
            if (!calendars.ContainsKey(S(r["lagCalendarId"]))) throw new CalculationInputException("Relationship references an unknown Lag calendar.");
        }
        foreach (var cNode in req["constraints"]!.AsArray())
        {
            var c = cNode!.AsObject();
            EnsureFields(c, "constraintId revisionId kind appliesToTaskId instant strength sourceRecordId sourceArtifactRef sourceRevisionId");
            CheckUuid(c, "constraintId"); CheckUuid(c, "revisionId"); CheckSource(c, sourceRevisions);
            if (S(c["kind"]) != "SNET" || S(c["strength"]) != "HardLowerBound" || !ids.Contains(S(c["appliesToTaskId"]))) throw new CalculationInputException("Only valid SNET HardLowerBound constraints are supported.");
            _ = Epoch(c["instant"]!.AsObject());
        }
        if (!ids.Contains(S(target["targetTaskId"]))) throw new CalculationInputException("Target references an unknown activity.");
        _ = Epoch(req["projectEarliestStart"]!.AsObject());
        CheckSource(req["projectEarliestStart"]!.AsObject(), sourceRevisions);
        if (S(req["projectTimeZoneId"]) != "Asia/Shanghai") throw new CalculationInputException("Only the synthetic fixed +08:00 fixture offset is supported.");
        _ = CanonicalHash.DigestRequest(req);
    }
    private static void ValidateTimeDeclarations(JsonObject req)
    {
        long start = FixedOffsetEpoch(S(req["calendarCoverageStart"]));
        long end = FixedOffsetEpoch(S(req["calendarCoverageEndExclusive"]));
        if (end <= start) throw new CalculationInputException("Request calendar coverage must be a positive half-open range.");
        var resolution = req["timeZoneResolution"]!.AsObject();
        EnsureFields(resolution, "requestedZoneId timeZoneRulesVersion resolutionBasis zoneRuleBlocker");
        const string approvedBasis = "All case instants and resolved intervals use the explicit +08:00 offset in the existing synthetic case definition; UTC epoch seconds are computed by fixed-offset arithmetic; no runtime TZDB lookup is used.";
        const string approvedBoundary = "Asia/Shanghai IANA/TZDB rules version is not pinned; this fixed-offset fixture does not claim general timezone-rule reproducibility.";
        if (S(resolution["requestedZoneId"]) != S(req["projectTimeZoneId"]) ||
            resolution["timeZoneRulesVersion"] is not null ||
            S(resolution["resolutionBasis"]) != approvedBasis || S(resolution["zoneRuleBlocker"]) != approvedBoundary)
            throw new CalculationInputException("timeZoneResolution contradicts or does not declare the approved finite synthetic fixed +08:00 basis; regional timezone inference is unsupported.");
        foreach (var node in req["calendars"]!.AsArray())
        {
            var calendar = node!.AsObject();
            if (S(calendar["timeZoneId"]) != S(req["projectTimeZoneId"]) ||
                FixedOffsetEpoch(S(calendar["coverageStart"])) != start || FixedOffsetEpoch(S(calendar["coverageEndExclusive"])) != end ||
                Long(calendar["coverageStartUtcEpochSeconds"]) != start || Long(calendar["coverageEndExclusiveUtcEpochSeconds"]) != end)
                throw new CalculationInputException("Request coverage/timezone and Calendar declaration disagree.");
        }
    }
    private static void ValidateCalendarRule(JsonObject calendar)
    {
        var definition = calendar["ruleDefinitionFromExistingCaseSpec"]!.AsObject();
        if (S(calendar["calendarKey"]) == "C24")
        {
            EnsureFields(definition, "kind weeklyPattern");
            if (S(definition["kind"]) != "continuous" || S(definition["weeklyPattern"]) != "all days, 00:00-24:00")
                throw new CalculationInputException("C24 must declare the approved continuous all-days 00:00-24:00 rule.");
        }
        else if (S(calendar["calendarKey"]) == "C5")
        {
            EnsureFields(definition, "kind workingDays sessions");
            if (S(definition["kind"]) != "weekly" || S(definition["workingDays"]) != "Monday-Friday" ||
                !definition["sessions"]!.AsArray().Select(S).Order(StringComparer.Ordinal).SequenceEqual(["08:00-12:00", "13:00-17:00"]))
                throw new CalculationInputException("C5 rule declaration must match Monday-Friday 08:00-12:00/13:00-17:00; no calendar exceptions/holidays are supported.");
        }
    }
    private static long ExactSeconds(JsonObject original)
    {
        EnsureFields(original, "value unit projectMinutesPerWorkingDay sourceFieldPath sourceRecordId sourceRevisionId conversionBasis sourcePrecision");
        var raw = S(original["value"]);
        if (!Regex.IsMatch(raw, @"\A-?(?:0|[1-9][0-9]*)(?:\.[0-9]+)?\z", RegexOptions.CultureInvariant))
            throw new CalculationInputException("Invalid canonical Decimal text.");
        int scale = raw.IndexOf('.') is var dot && dot >= 0 ? raw.Length - dot - 1 : 0;
        var numerator = BigInteger.Parse(raw.Replace(".", ""), CultureInfo.InvariantCulture);
        var denominator = BigInteger.Pow(10, scale);
        BigInteger secondsPerUnit = S(original["unit"]) switch
        {
            "WorkingDay" when Long(original["projectMinutesPerWorkingDay"]) > 0 => new BigInteger(Long(original["projectMinutesPerWorkingDay"])) * 60,
            "Minute" => 60,
            "Second" => 1,
            _ => throw new CalculationInputException("Unsupported unit or missing/invalid explicit working-day conversion basis.")
        };
        if (original["conversionBasis"] is JsonObject basis)
        {
            long num = Long(basis["secondsPerUnitNumerator"]); long den = Long(basis["secondsPerUnitDenominator"]);
            if (num <= 0 || den <= 0 || new BigInteger(num) != secondsPerUnit * den)
                throw new CalculationInputException("Original unit and explicit conversion basis disagree.");
        }
        var value = BigInteger.DivRem(numerator * secondsPerUnit, denominator, out var remainder);
        if (remainder != 0 || value < long.MinValue || value > long.MaxValue)
            throw new CalculationInputException("Original Decimal cannot be losslessly converted to Int64 seconds; rounding is forbidden.");
        return (long)value;
    }
    private static void CheckUuid(JsonObject value, string field)
    {
        if (!Guid.TryParseExact(S(value[field]), "D", out var id) || id == Guid.Empty)
            throw new CalculationInputException($"A stable nonempty UUID is required for {field}.");
    }
    private static void CheckSource(JsonObject value, IReadOnlyDictionary<string, string> sources)
    {
        if (!sources.TryGetValue(S(value["sourceRecordId"]), out var revision) || revision != S(value["sourceRevisionId"]))
            throw new CalculationInputException("Source identity/revision does not resolve to the immutable synthetic source records.");
    }
    private static void EnsureFields(JsonObject value, string allowed)
    {
        var fields = allowed.Split(' ').ToHashSet(StringComparer.Ordinal);
        if (value.Any(p => !fields.Contains(p.Key))) throw new CalculationInputException("Input contains fields outside the supported semantic object.");
    }

    private static List<string> TopologicalOrder(IReadOnlyDictionary<string, Activity> tasks, JsonObject[] relationships)
    {
        var indegree = tasks.Keys.ToDictionary(k => k, _ => 0, StringComparer.Ordinal);
        var outgoing = tasks.Keys.ToDictionary(k => k, _ => new List<string>(), StringComparer.Ordinal);
        foreach (var r in relationships) { var p = S(r["predecessorTaskId"]); var s = S(r["successorTaskId"]); indegree[s]++; outgoing[p].Add(s); }
        var queue = new SortedSet<string>(indegree.Where(x => x.Value == 0).Select(x => x.Key), StringComparer.Ordinal);
        var order = new List<string>();
        while (queue.Count > 0) { var id = queue.Min!; queue.Remove(id); order.Add(id); foreach (var s in outgoing[id]) if (--indegree[s] == 0) queue.Add(s); }
        if (order.Count != tasks.Count) throw new CalculationInputException("Relationship network contains a cycle.");
        return order;
    }
    private static void EnsureUnique(JsonArray values, string field, string label)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var value in values)
            if (!ids.Add(S(value![field]))) throw new CalculationInputException($"Duplicate {label}.");
    }

    private static JsonObject ResultInstant(long utc) => new()
    {
        ["utcEpochSeconds"] = utc,
        ["localDateTime"] = DateTimeOffset.FromUnixTimeSeconds(utc).ToOffset(TimeSpan.FromSeconds(OffsetSeconds)).ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture),
        ["originalOffset"] = "+08:00", ["sourcePrecision"] = ComputedPrecision
    };
    private static long Epoch(JsonObject instant)
    {
        long seconds = Long(instant["utcEpochSeconds"]);
        var local = S(instant["localDateTime"]);
        if (FixedOffsetEpoch(local) != seconds) throw new CalculationInputException("Instant local text and UTC epoch seconds disagree.");
        if (instant["originalOffset"] is not null && S(instant["originalOffset"]) != "+08:00")
            throw new CalculationInputException("Instant originalOffset disagrees with the synthetic fixed offset.");
        return seconds;
    }
    private static long FixedOffsetEpoch(string local)
    {
        if (!Regex.IsMatch(local, @"\A[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}\+08:00\z", RegexOptions.CultureInvariant) ||
            !DateTimeOffset.TryParse(local, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time) ||
            time.Offset != TimeSpan.FromHours(8) || time.Ticks % TimeSpan.TicksPerSecond != 0)
            throw new CalculationInputException("Instant must be consistent whole-second explicit +08:00.");
        return time.ToUnixTimeSeconds();
    }
    private static string S(JsonNode? node) => node?.GetValue<string>() ?? throw new CalculationInputException("Required string is missing or null.");
    private static long Long(JsonNode? node) => node?.GetValue<long>() ?? throw new CalculationInputException("Required Int64 is missing or null.");

    private sealed record Interval(long Start, long End);
    private sealed class Calendar
    {
        public JsonObject Json { get; }
        public string Id { get; }
        public string Key { get; }
        public string RevisionId { get; }
        public string SourceRecordId { get; }
        public IReadOnlyList<Interval> Intervals { get; }
        private readonly long _coverageStart;
        private readonly long _coverageEnd;
        public Calendar(JsonObject json)
        {
            EnsureFields(json, "calendarId calendarKey revisionId revisionIdentityKind timeZoneId ruleDefinitionFromExistingCaseSpec coverageStart coverageEndExclusive resolvedWorkIntervals contentHash sourceArtifactRef resolutionStatus calendarRuleVersion coverageStartUtcEpochSeconds coverageEndExclusiveUtcEpochSeconds utcOffsetProcessingBasis sourceRecordId syntheticSourceRecord contentHashProfile contentHashCanonicalization");
            Json = json; Id = S(json["calendarId"]); Key = S(json["calendarKey"]); RevisionId = S(json["revisionId"]); SourceRecordId = S(json["sourceRecordId"]);
            CheckUuid(json, "calendarId"); CheckUuid(json, "revisionId");
            if (Key is not ("C24" or "C5")) throw new CalculationInputException($"Unsupported calendar {Key}.");
            ValidateCalendarRule(json);
            Intervals = json["resolvedWorkIntervals"]!.AsArray().Select(n => new Interval(Long(n!["startUtcEpochSeconds"]), Long(n["endUtcEpochSeconds"]))).OrderBy(i => i.Start).ToArray();
            if (Intervals.Count == 0 || Intervals.Any(i => i.End <= i.Start) || Intervals.Zip(Intervals.Skip(1), (a, b) => a.End > b.Start).Any(x => x)) throw new CalculationInputException($"Invalid/overlapping calendar intervals: {Id}.");
            var coverageStart = Long(json["coverageStartUtcEpochSeconds"]); var coverageEnd = Long(json["coverageEndExclusiveUtcEpochSeconds"]);
            _coverageStart = coverageStart; _coverageEnd = coverageEnd;
            _ = Epoch(new JsonObject { ["utcEpochSeconds"] = coverageStart, ["localDateTime"] = S(json["coverageStart"]) });
            _ = Epoch(new JsonObject { ["utcEpochSeconds"] = coverageEnd, ["localDateTime"] = S(json["coverageEndExclusive"]) });
            foreach (var raw in json["resolvedWorkIntervals"]!.AsArray())
            {
                if (raw!["startLocalInclusive"] is not null)
                    _ = Epoch(new JsonObject { ["utcEpochSeconds"] = Long(raw["startUtcEpochSeconds"]), ["localDateTime"] = S(raw["startLocalInclusive"]) });
                if (raw["endLocalExclusive"] is not null)
                    _ = Epoch(new JsonObject { ["utcEpochSeconds"] = Long(raw["endUtcEpochSeconds"]), ["localDateTime"] = S(raw["endLocalExclusive"]) });
                if (raw["utcOffsetSeconds"] is not null && Long(raw["utcOffsetSeconds"]) != OffsetSeconds)
                    throw new CalculationInputException("Resolved calendar interval has an unsupported UTC offset.");
            }
            if (coverageEnd <= coverageStart || Intervals.Any(i => i.Start < coverageStart || i.End > coverageEnd)) throw new CalculationInputException($"Calendar intervals exceed declared coverage: {Id}.");
            if (S(json["timeZoneId"]) != "Asia/Shanghai") throw new CalculationInputException($"Calendar {Id} is outside the fixed +08:00 synthetic profile.");
            if (Key == "C24" && (Intervals.Count != 1 || Intervals[0].Start != coverageStart || Intervals[0].End != coverageEnd))
                throw new CalculationInputException($"C24 calendar {Id} must resolve as one continuous interval over its declared coverage.");
            if (Key == "C5")
            {
                var expected = new List<Interval>();
                var firstDay = DateTimeOffset.FromUnixTimeSeconds(coverageStart).ToOffset(TimeSpan.FromHours(8)).Date;
                var lastDay = DateTimeOffset.FromUnixTimeSeconds(coverageEnd).ToOffset(TimeSpan.FromHours(8)).Date;
                for (var day = firstDay; ; day = day.AddDays(1))
                {
                    if (day.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday))
                        foreach (var (begin, end) in new[] { (8, 12), (13, 17) })
                        {
                            long a = Math.Max(coverageStart, new DateTimeOffset(day.AddHours(begin), TimeSpan.FromHours(8)).ToUnixTimeSeconds());
                            long b = Math.Min(coverageEnd, new DateTimeOffset(day.AddHours(end), TimeSpan.FromHours(8)).ToUnixTimeSeconds());
                            if (a < b) expected.Add(new Interval(a, b));
                        }
                    if (day == lastDay) break;
                }
                if (!Intervals.SequenceEqual(expected))
                    throw new CalculationInputException($"C5 calendar {Id} has missing or altered sessions inside declared coverage; no exception/holiday inference is supported.");
            }
        }
        public long NextStart(long lower, long duration)
        {
            CheckCoverage(lower);
            if (duration <= 0) throw new CalculationInputException("Only positive work duration is supported.");
            foreach (var i in Intervals)
            {
                if (i.End <= lower) continue;
                long candidate = Math.Max(lower, i.Start);
                try { _ = Advance(candidate, duration); return candidate; } catch (CalculationInputException) { }
            }
            throw new CalculationInputException($"Insufficient forward calendar coverage: {Id}.");
        }
        public long Advance(long start, long workSeconds)
        {
            CheckCoverage(start);
            if (workSeconds <= 0 || !Intervals.Any(i => i.Start <= start && start < i.End))
                throw new CalculationInputException("Activity Start is not a legal work-interval point.");
            long remaining = workSeconds;
            foreach (var i in Intervals)
            {
                if (i.End <= start) continue;
                long cursor = Math.Max(start, i.Start); if (cursor >= i.End) continue;
                long available = checked(i.End - cursor);
                if (remaining <= available) return checked(cursor + remaining);
                remaining -= available;
            }
            throw new CalculationInputException($"Insufficient calendar coverage for duration: {Id}.");
        }
        public long Retreat(long finish, long workSeconds)
        {
            CheckCoverage(finish);
            if (workSeconds <= 0) throw new CalculationInputException("Only positive work duration is supported.");
            long remaining = workSeconds;
            for (int index = Intervals.Count - 1; index >= 0; index--)
            {
                var i = Intervals[index]; if (i.Start >= finish) continue;
                long cursor = Math.Min(finish, i.End); if (cursor <= i.Start) continue;
                long available = checked(cursor - i.Start);
                if (remaining <= available) return checked(cursor - remaining);
                remaining -= available;
            }
            throw new CalculationInputException($"Insufficient backward calendar coverage: {Id}.");
        }
        public long WorkingSecondsBetween(long from, long to)
        {
            CheckCoverage(from); CheckCoverage(to);
            if (from == to) return 0;
            if (from > to) return checked(-WorkingSecondsBetween(to, from));
            long total = 0;
            foreach (var interval in Intervals)
            {
                long start = Math.Max(from, interval.Start); long end = Math.Min(to, interval.End);
                if (end > start) total = checked(total + end - start);
            }
            return total;
        }
        public long LatestFinishAtOrBefore(long upper)
        {
            CheckCoverage(upper);
            for (int i = Intervals.Count - 1; i >= 0; i--)
                if (Intervals[i].Start < upper) return Math.Min(upper, Intervals[i].End);
            throw new CalculationInputException("No legal positive-duration Finish exists at/before the bound in resolved coverage.");
        }
        private void CheckCoverage(long instant)
        {
            if (instant < _coverageStart || instant > _coverageEnd)
                throw new CalculationInputException($"Required instant is outside finite resolved calendar coverage: {Id}.");
        }
    }
    private sealed record Activity(JsonObject Json, string Id, long Duration, Calendar Calendar)
    {
        public Activity(JsonObject json, IReadOnlyDictionary<string, Calendar> calendars)
            : this(json, S(json["taskId"]), Long(json["calculationDurationSeconds"]), calendars.GetValueOrDefault(S(json["calendarId"])) ?? throw new CalculationInputException("Unknown activity calendar.")) { }
    }
}

internal static class CanonicalHash
{
    private static readonly HashSet<string> RequestFields = "requestSchemaVersion projectId scheduleVersionId sourceVersionKind sourceContentHash purpose rulesVersion supportProfileId supportProfileVersion hashProfileId hashProfileVersion projectTimeZoneId timeZoneRulesVersion instantQuantum durationQuantum lagQuantum projectEarliestStart calendarCoverageStart calendarCoverageEndExclusive dataDate calendars activities relationships constraints analysisTargets actuals remainingWorkRecords excludedInputs scheduleVersionIdentityKind timeBasis timeZoneResolution constraintAuthority syntheticSourceRecords".Split(' ').ToHashSet(StringComparer.Ordinal);
    private static readonly HashSet<string> ResultFields = "resultSchemaVersion projectId scheduleVersionId timeBasis rulesVersion supportProfileId supportProfileVersion calculationStatus dataDate scopeResults effectiveRelationships effectiveConstraints calendarEvidence durationConversionEvidence excludedSemantics unsupportedSemantics diagnostics".Split(' ').ToHashSet(StringComparer.Ordinal);

    public static JsonNode ParseStrict(string text)
    {
        using var doc = JsonDocument.Parse(text, new JsonDocumentOptions { AllowTrailingCommas = false, CommentHandling = JsonCommentHandling.Disallow, MaxDepth = 128 });
        RejectDuplicateProperties(doc.RootElement);
        RejectFloatNumbers(doc.RootElement);
        return JsonNode.Parse(text)!;
    }
    private static void RejectDuplicateProperties(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in element.EnumerateObject())
            {
                if (!seen.Add(property.Name.Normalize(NormalizationForm.FormC))) throw new CalculationInputException($"Duplicate/NFC-colliding JSON property: {property.Name}.");
                RejectDuplicateProperties(property.Value);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array) foreach (var item in element.EnumerateArray()) RejectDuplicateProperties(item);
    }
    private static void RejectFloatNumbers(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Number && !element.TryGetInt64(out _)) throw new CalculationInputException("Only signed Int64 JSON numbers are supported; no floating-point numbers.");
        if (element.ValueKind == JsonValueKind.Object) foreach (var p in element.EnumerateObject()) RejectFloatNumbers(p.Value);
        if (element.ValueKind == JsonValueKind.Array) foreach (var x in element.EnumerateArray()) RejectFloatNumbers(x);
    }
    public static string DigestRequest(JsonObject request)
    {
        if (request.Any(p => !RequestFields.Contains(p.Key)) || request.Count != RequestFields.Count) throw new CalculationInputException("Request root differs from CORE-CANONICAL@1.0.1 whitelist.");
        return Hash(request);
    }
    public static string DigestOutput(string id, string version, string inputHash, JsonObject result)
    {
        if (result.Any(p => !ResultFields.Contains(p.Key))) throw new CalculationInputException("Result root has fields outside CORE-CANONICAL@1.0.1 whitelist.");
        var scopeFields = "scopeId targetTaskId targetEndpoint anchorBasis targetInstant scopeMembershipTaskIds tasks drivingPaths milestones diagnostics".Split(' ').ToHashSet(StringComparer.Ordinal);
        var taskFields = "taskId activityRevisionId sourceRecordId sourceRevisionId nodeKind scopeMembership calendarId calendarRevisionId originalDuration durationSeconds es ef ls lf startFloatSeconds finishFloatSeconds totalFloatSeconds freeFloatSeconds forwardEvidence backwardEvidence".Split(' ').ToHashSet(StringComparer.Ordinal);
        foreach (var scopeNode in result["scopeResults"]!.AsArray())
        {
            var scope = scopeNode!.AsObject();
            if (scope.Any(p => !scopeFields.Contains(p.Key))) throw new CalculationInputException("Unknown Scope Result field.");
            foreach (var taskNode in scope["tasks"]!.AsArray())
            {
                var task = taskNode!.AsObject();
                if (task.Any(p => !taskFields.Contains(p.Key)) || task.ContainsKey("sourceRecordId") != task.ContainsKey("sourceRevisionId"))
                    throw new CalculationInputException("Unknown Task Result field or incomplete provenance pair.");
            }
            foreach (var path in scope["drivingPaths"]!.AsArray())
                if (path!.AsObject().Any(p => p.Key is not ("taskIds" or "relationIds"))) throw new CalculationInputException("Unknown DrivingPath Result field.");
        }
        return Hash(new JsonObject { ["hashProfileId"] = id, ["hashProfileVersion"] = version, ["inputHash"] = inputHash, ["result"] = result.DeepClone() });
    }
    internal static byte[] Bytes(JsonNode node) => Encoding.UTF8.GetBytes(Serialize(Canonical(node, null)));
    internal static string Hash(JsonNode node) => "sha256:" + Convert.ToHexString(SHA256.HashData(Bytes(node))).ToLowerInvariant();
    private static string Serialize(JsonNode? node)
    {
        if (node is null) return "null";
        if (node is JsonObject o) return "{" + string.Join(",", o.Select(p => Quote(p.Key) + ":" + Serialize(p.Value))) + "}";
        if (node is JsonArray a) return "[" + string.Join(",", a.Select(Serialize)) + "]";
        var value = node.AsValue();
        if (value.TryGetValue<string>(out var text)) return Quote(text);
        if (value.TryGetValue<bool>(out var flag)) return flag ? "true" : "false";
        if (value.TryGetValue<long>(out var integer)) return integer.ToString(CultureInfo.InvariantCulture);
        // Values constructed directly by the engine can have System.Int32 storage.
        if (value.TryGetValue<int>(out var small)) return small.ToString(CultureInfo.InvariantCulture);
        throw new CalculationInputException("Canonical JSON permits only Int64 integers, strings, booleans and null.");
    }
    private static string Quote(string? text)
    {
        var builder = new StringBuilder("\"");
        foreach (var scalar in (text ?? "").EnumerateRunes())
        {
            int c = scalar.Value;
            builder.Append(c switch
            {
                34 => "\\\"", 92 => "\\\\", 8 => "\\b", 9 => "\\t", 10 => "\\n", 12 => "\\f", 13 => "\\r",
                < 32 => "\\u" + c.ToString("x4", CultureInfo.InvariantCulture),
                _ => scalar.ToString()
            });
        }
        return builder.Append('"').ToString();
    }
    private sealed class ScalarComparer : IComparer<string>
    {
        public static readonly ScalarComparer Instance = new();
        public int Compare(string? x, string? y)
        {
            var a = (x ?? "").EnumerateRunes().GetEnumerator(); var b = (y ?? "").EnumerateRunes().GetEnumerator();
            while (true)
            {
                bool hasA = a.MoveNext(), hasB = b.MoveNext();
                if (!hasA || !hasB) return hasA.CompareTo(hasB);
                int comparison = a.Current.Value.CompareTo(b.Current.Value);
                if (comparison != 0) return comparison;
            }
        }
    }
    private static JsonNode Canonical(JsonNode node, string? propertyName)
    {
        if (node is JsonObject obj)
        {
            var entries = obj.Select(p => (Key: p.Key.Normalize(NormalizationForm.FormC), p.Value)).ToArray();
            if (entries.Select(x => x.Key).Distinct(StringComparer.Ordinal).Count() != entries.Length) throw new CalculationInputException("Unicode NFC creates duplicate property key.");
            var result = new JsonObject();
            foreach (var entry in entries.OrderBy(x => x.Key, ScalarComparer.Instance)) result[entry.Key] = entry.Value is null ? null : Canonical(entry.Value, entry.Key);
            return result;
        }
        if (node is JsonArray array)
        {
            var items = array.Select(x => x is null ? null : Canonical(x, null)).ToArray();
            if (propertyName is "forwardEvidence" or "backwardEvidence" or "diagnostics")
                Array.Sort(items, (a, b) => ScalarComparer.Instance.Compare(Serialize(a), Serialize(b)));
            else if (propertyName is "scopeMembershipTaskIds" or "excludedSemantics" or "unsupportedSemantics" or "drivingForScopeIds" or "affectedIds" or "sessions")
                Array.Sort(items, (a, b) => ScalarComparer.Instance.Compare(a?.GetValue<string>(), b?.GetValue<string>()));
            else if (propertyName is "taskIds" or "relationIds") { /* Ordered path chain: never sort. */ }
            else if (propertyName is "calendars" or "activities" or "relationships" or "constraints" or "analysisTargets" or "actuals" or "remainingWorkRecords" or "excludedInputs" or "syntheticSourceRecords" or "scopeResults" or "tasks" or "drivingPaths" or "milestones" or "effectiveRelationships" or "effectiveConstraints" or "calendarEvidence")
            {
                string Key(JsonNode? n) => propertyName switch
                {
                    "calendars" or "calendarEvidence" => n?["calendarId"]?.ToJsonString() ?? "",
                    "activities" or "tasks" => n?["taskId"]?.ToJsonString() ?? "",
                    "relationships" or "effectiveRelationships" => n?["relationId"]?.ToJsonString() ?? "",
                    "constraints" or "effectiveConstraints" => n?["constraintId"]?.ToJsonString() ?? "",
                    "analysisTargets" or "scopeResults" => n?["scopeId"]?.ToJsonString() ?? "",
                    "actuals" => n?["actualId"]?.ToJsonString() ?? "",
                    "remainingWorkRecords" => n?["recordId"]?.ToJsonString() ?? "",
                    "excludedInputs" => n?["inputId"]?.ToJsonString() ?? "",
                    "syntheticSourceRecords" => n?["recordId"]?.ToJsonString() ?? "",
                    "drivingPaths" => string.Join("|", n?["taskIds"]?.AsArray().Select(x => x?.ToJsonString()) ?? []),
                    "milestones" => n?["milestoneId"]?.ToJsonString() ?? "",
                    _ => ""
                };
                Array.Sort(items, (a, b) => ScalarComparer.Instance.Compare(Key(a), Key(b)));
                if (items.Select(Key).Distinct(StringComparer.Ordinal).Count() != items.Length)
                    throw new CalculationInputException($"Duplicate stable key in canonical array {propertyName}.");
            }
            else if (propertyName is "resolvedWorkIntervals") Array.Sort(items, (a, b) =>
            {
                var cmp = (a?["startUtcEpochSeconds"]?.GetValue<long>() ?? 0).CompareTo(b?["startUtcEpochSeconds"]?.GetValue<long>() ?? 0);
                return cmp != 0 ? cmp : (a?["endUtcEpochSeconds"]?.GetValue<long>() ?? 0).CompareTo(b?["endUtcEpochSeconds"]?.GetValue<long>() ?? 0);
            });
            else if (propertyName is "resolvedIntervalsUsed") Array.Sort(items, (a, b) => (a?["start"]?["utcEpochSeconds"]?.GetValue<long>() ?? 0).CompareTo(b?["start"]?["utcEpochSeconds"]?.GetValue<long>() ?? 0));
            else if (propertyName is not ("forwardEvidence" or "backwardEvidence" or "diagnostics" or "scopeMembershipTaskIds" or "taskIds" or "relationIds" or "excludedSemantics" or "unsupportedSemantics" or "drivingForScopeIds" or "affectedIds" or "sessions" or "calendars" or "activities" or "relationships" or "constraints" or "analysisTargets" or "actuals" or "remainingWorkRecords" or "excludedInputs" or "syntheticSourceRecords" or "scopeResults" or "tasks" or "drivingPaths" or "milestones" or "effectiveRelationships" or "effectiveConstraints" or "calendarEvidence"))
                throw new CalculationInputException($"Array {propertyName ?? "<root>"} has no declared canonical ordering.");
            return new JsonArray(items);
        }
        if (node is JsonValue value && value.TryGetValue<string>(out var text) && text is not null) return JsonValue.Create(text.Normalize(NormalizationForm.FormC))!;
        return node.DeepClone();
    }
}
