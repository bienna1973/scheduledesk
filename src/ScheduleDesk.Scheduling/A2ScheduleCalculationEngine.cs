using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ScheduleDesk.Scheduling;

/// <summary>Published A2 1.1.0 baseline calculation. This engine is deliberately separate from the A1 implementation.</summary>
public sealed class A2ScheduleCalculationEngine
{
    private static readonly TimeSpan FixedOffset = TimeSpan.FromHours(8);
    private static readonly Guid EvidenceNamespace = Guid.Parse("e6431425-12c1-5354-89d6-3a76a807305b");
    private static readonly Guid DiagnosticNamespace = Guid.Parse("7880ab7b-5744-58a6-a681-76a0bbc7c487");
    private const string Rules = "CORE-M0-01-A2-RULES@1.0.0";
    private const string Support = "BASELINE-CORE-A2";
    private const string SupportVersion = "1.0.0";
    private const string ResultSchema = "ScheduleCalculationResult@1.1.0";

    public A2CalculationResult Calculate(JsonObject request, JsonObject hashRegistry) => Calculate(A2ScheduleCalculationRequest.FromRequest(request), hashRegistry);

    public A2CalculationResult Calculate(A2ScheduleCalculationRequest immutableRequest, JsonObject hashRegistry)
    {
        ArgumentNullException.ThrowIfNull(immutableRequest);
        ArgumentNullException.ThrowIfNull(hashRegistry);
        var request = immutableRequest.Snapshot;
        // Canonicalization is the InputRejected boundary. A request that cannot be
        // normalized by the published HashProfile must not receive a Result/Hash.
        var inputHash = A2CanonicalHash.InputHash(request, hashRegistry);
        ValidateInputInstants(request);
        ValidateDecimalLexemes(request);
        try
        {
        ValidateRequest(request);
        var calendars = request["calendars"]!.AsArray().Select(n => new WorkCalendar(n!.AsObject())).ToDictionary(x => x.Id, StringComparer.Ordinal);
        var activities = request["activities"]!.AsArray().Select(n => new Activity(n!.AsObject(), calendars)).ToDictionary(x => x.Id, StringComparer.Ordinal);
        var relationships = request["relationships"]!.AsArray().Select(n => n!.AsObject()).OrderBy(x => Str(x["relationId"]), StringComparer.Ordinal).ToArray();
        var constraints = request["constraints"]!.AsArray().Select(n => n!.AsObject()).OrderBy(x => Str(x["constraintId"]), StringComparer.Ordinal).ToArray();
        var targets = request["analysisTargets"]!.AsArray().Select(n => n!.AsObject()).OrderBy(x => Str(x["scopeId"]), StringComparer.Ordinal).ToArray();
        var order = TopologicalOrder(activities.Keys, relationships);
        var es = new Dictionary<string, long>(StringComparer.Ordinal);
        var ef = new Dictionary<string, long>(StringComparer.Ordinal);
        var forwardByTask = activities.Keys.ToDictionary(x => x, _ => new List<JsonObject>(), StringComparer.Ordinal);
        long projectStart = Epoch(request["projectEarliestStart"]!.AsObject());

        // Shared forward pass across the activity network.
        foreach (string id in order)
        {
            var activity = activities[id];
            long lower = projectStart;
            var incoming = relationships.Where(r => Str(r["successorTaskId"]) == id).ToArray();
            var relationBounds = new List<(JsonObject relation, long input, long bound)>();
            if (incoming.Length == 0)
                forwardByTask[id].Add(Evidence(request, null, id, "ProjectStartLowerBound", "es", null, null,
                    activity.Calendar, projectStart, projectStart, projectStart, null, null, [], ProjectStartSource(request)));

            foreach (var constraint in constraints.Where(x => Str(x["appliesToTaskId"]) == id))
            {
                var bound = Epoch(constraint["instant"]!.AsObject());
                var resolved = Math.Max(lower, bound);
                forwardByTask[id].Add(Evidence(request, null, id, "SNETLowerBound", "es", null, Str(constraint["constraintId"]),
                    activity.Calendar, bound, bound, resolved, null, null, [], Str(constraint["sourceRecordId"]), Str(constraint["sourceRevisionId"])));
                lower = resolved;
            }
            foreach (var relation in incoming)
            {
                var predId = Str(relation["predecessorTaskId"]);
                var lagCalendar = calendars[Str(relation["lagCalendarId"] )];
                long relationBound = lagCalendar.Advance(ef[predId], Long(relation["lagSeconds"]));
                long nextLower = Math.Max(lower, relationBound);
                relationBounds.Add((relation, ef[predId], relationBound));
                lower = nextLower;
            }
            long start = activity.Calendar.NextStart(lower);
            long finish = activity.Calendar.Advance(start, activity.Duration);
            es[id] = start; ef[id] = finish;
            foreach (var item in relationBounds)
            {
                var relation = item.relation; string predId = Str(relation["predecessorTaskId"]);
                forwardByTask[id].Add(Evidence(request, null, id, "FSStartLowerBound", "es", Str(relation["relationId"]), null,
                    calendars[Str(relation["lagCalendarId"])], item.input, item.bound, start, null, Long(relation["lagSeconds"]), [predId], Str(relation["sourceRecordId"]), Str(relation["sourceRevisionId"])));
            }
            if (start > lower)
            {
                string? relId = incoming.FirstOrDefault(r => calendars[Str(r["lagCalendarId"])].Advance(ef[Str(r["predecessorTaskId"])], Long(r["lagSeconds"])) == lower)?["relationId"]?.GetValue<string>();
                var rel = relationships.FirstOrDefault(x => Str(x["relationId"]) == relId);
                var source = rel is null ? ProjectStartSource(request) : Str(rel["sourceRecordId"]);
                var rev = rel is null ? SourceRevision(request, source) : Str(rel["sourceRevisionId"]);
                forwardByTask[id].Add(Evidence(request, null, id, "CalendarStartAdjustment", "es", relId, null,
                    activity.Calendar, lower, lower, start, null, null, rel is null ? [] : [Str(rel["predecessorTaskId"])], source, rev));
            }
        }

        var result = BuildResult(request, calendars, activities, relationships, constraints, targets, order, es, ef, forwardByTask);
        string coreHash = A2CanonicalHash.CoreOutputHash(request, result, inputHash, hashRegistry);
        return new A2CalculationResult(result, inputHash, coreHash);
        }
        catch (A2BlockedCalculationException blocked)
        {
            return BuildBlockedResult(request, inputHash, hashRegistry, blocked.Code, blocked.Message,
                blocked.TaskIds, blocked.RelationIds, blocked.CalendarIds, blocked.SourceRecordIds);
        }
        catch (CalculationInputException inconsistent)
        {
            string code = inconsistent.Message.Contains("Calendar coverage exhausted", StringComparison.Ordinal)
                ? "A2_CALENDAR_COVERAGE" : "A2_INCONSISTENT_INPUT";
            return BuildBlockedResult(request, inputHash, hashRegistry, code, inconsistent.Message);
        }
    }

    private static A2CalculationResult BuildBlockedResult(JsonObject req, string inputHash, JsonObject registry,
        string code, string detail, IEnumerable<string>? taskIds = null, IEnumerable<string>? relationIds = null,
        IEnumerable<string>? calendarIds = null, IEnumerable<string>? sourceIds = null)
    {
        var diagnostic = Diagnostic(req, code, "Error", null, taskIds ?? [], relationIds ?? [], calendarIds ?? [], sourceIds ?? []);
        var result = new JsonObject
        {
            ["resultSchemaVersion"] = ResultSchema, ["projectId"] = Str(req["projectId"]),
            ["scheduleVersionId"] = Str(req["scheduleVersionId"]), ["timeBasis"] = Str(req["timeBasis"]),
            ["rulesVersion"] = Str(req["rulesVersion"]), ["supportProfileId"] = Str(req["supportProfileId"]),
            ["supportProfileVersion"] = Str(req["supportProfileVersion"]), ["calculationStatus"] = "Blocked",
            ["dataDate"] = req["dataDate"]?.DeepClone(), ["scopeResults"] = new JsonArray(),
            ["effectiveRelationships"] = new JsonArray(), ["effectiveConstraints"] = new JsonArray(),
            ["calendarEvidence"] = new JsonArray(), ["evidenceRecords"] = new JsonArray(),
            ["excludedSemantics"] = new JsonArray(), ["unsupportedSemantics"] = new JsonArray(),
            ["diagnostics"] = new JsonArray(diagnostic)
        };
        // Detail is intentionally not a Result field; the approved schema has no free-form diagnostic text.
        _ = detail;
        var coreHash = A2CanonicalHash.CoreOutputHash(req, result, inputHash, registry);
        return new A2CalculationResult(result, inputHash, coreHash);
    }

    private static JsonObject BuildResult(JsonObject req, Dictionary<string, WorkCalendar> calendars,
        Dictionary<string, Activity> activities, JsonObject[] rels, JsonObject[] constraints, JsonObject[] targets,
        string[] order, Dictionary<string, long> es, Dictionary<string, long> ef,
        Dictionary<string, List<JsonObject>> forwardByTask)
    {
        var evidence = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        var scopes = new JsonArray();
        var rootDiags = new JsonArray();
        foreach (var target in targets)
        {
            string scopeId = Str(target["scopeId"]), targetId = Str(target["targetTaskId"]);
            var members = Ancestors(targetId, rels);
            var scopeRels = rels.Where(r => members.Contains(Str(r["successorTaskId"])) && members.Contains(Str(r["predecessorTaskId"]))).ToArray();
            var scopeSet = members.ToHashSet(StringComparer.Ordinal);
            var ls = new Dictionary<string, long>(); var lf = new Dictionary<string, long>();
            var backwardByTask = activities.Keys.ToDictionary(x => x, _ => new List<JsonObject>(), StringComparer.Ordinal);
            long targetInstant = target["anchorBasis"]!.GetValue<string>() == "ExplicitTargetDate"
                ? Epoch(target["targetDate"]!.AsObject()) : ef[targetId];
            long targetFinishBound = target["anchorBasis"]!.GetValue<string>() == "ExplicitTargetDate"
                ? activities[targetId].Calendar.LatestFinishAtOrBefore(targetInstant) : targetInstant;
            Add(backwardByTask[targetId], evidence, Evidence(req, scopeId, targetId, "TargetDrivenLatestEndpoint", "lf", null, null,
                activities[targetId].Calendar, targetInstant, targetInstant, targetFinishBound, null, null, [],
                Str(target["targetSourceRef"]!["recordId"]), Str(target["targetSourceRef"]!["revisionId"])));
            lf[targetId] = targetFinishBound;
            ls[targetId] = activities[targetId].Calendar.Retreat(targetFinishBound, activities[targetId].Duration);
            Add(backwardByTask[targetId], evidence, Evidence(req, scopeId, targetId, "ActivityDurationRetreat", "ls", null, null,
                activities[targetId].Calendar, targetFinishBound, ls[targetId], ls[targetId], activities[targetId].Duration, null, [],
                activities[targetId].SourceId, activities[targetId].SourceRevision));

            foreach (string id in order.Reverse().Where(x => scopeSet.Contains(x) && x != targetId))
            {
                var outgoing = rels.Where(r => Str(r["predecessorTaskId"]) == id && scopeSet.Contains(Str(r["successorTaskId"])) && lf.ContainsKey(Str(r["successorTaskId"]))).ToArray();
                if (outgoing.Length == 0) throw new InvalidOperationException("Scope closure contains a non-target terminal without a target bound.");
                long latestFinish = long.MaxValue;
                foreach (var relation in outgoing)
                {
                    string successor = Str(relation["successorTaskId"]);
                    var lagCal = calendars[Str(relation["lagCalendarId"] )];
                    long bound = lagCal.Retreat(ls[successor], Long(relation["lagSeconds"]));
                    var adjusted = activities[id].Calendar.LatestFinishAtOrBefore(bound);
                    long newBound = Math.Min(latestFinish, adjusted);
                    Add(backwardByTask[id], evidence, Evidence(req, scopeId, id, "FSLatestFinishUpperBound", "lf", Str(relation["relationId"]), null,
                        lagCal, ls[successor], bound, adjusted, null, Long(relation["lagSeconds"]), [successor], Str(relation["sourceRecordId"]), Str(relation["sourceRevisionId"])));
                    if (adjusted < bound)
                        Add(backwardByTask[id], evidence, Evidence(req, scopeId, id, "CalendarFinishAdjustment", "lf", Str(relation["relationId"]), null,
                            activities[id].Calendar, bound, bound, adjusted, null, null, [], Str(relation["sourceRecordId"]), Str(relation["sourceRevisionId"])));
                    latestFinish = newBound;
                }
                lf[id] = latestFinish;
                ls[id] = activities[id].Calendar.Retreat(latestFinish, activities[id].Duration);
                Add(backwardByTask[id], evidence, Evidence(req, scopeId, id, "ActivityDurationRetreat", "ls", null, null,
                    activities[id].Calendar, latestFinish, ls[id], ls[id], activities[id].Duration, null, [], activities[id].SourceId, activities[id].SourceRevision));
            }

            var taskRows = new JsonArray();
            foreach (string id in order)
            {
                var a = activities[id];
                bool inScope = scopeSet.Contains(id);
                var fwdRefs = new JsonArray(); foreach (var ev in forwardByTask[id]) Add(ev, evidence, null, false); // ensure the shared record exists
                fwdRefs = RefArray(forwardByTask[id]);
                var backRefs = new JsonArray(); var floatRefs = new JsonArray();
                long? sf = null, ff = null, tf = null, free = null;
                JsonNode? lsNode = null, lfNode = null;
                var nullReasons = new JsonArray();
                if (inScope)
                {
                    sf = a.Calendar.SignedWorkSeconds(es[id], ls[id]);
                    ff = a.Calendar.SignedWorkSeconds(ef[id], lf[id]);
                    tf = Math.Min(sf.Value, ff.Value);
                    lsNode = Instant(ls[id]); lfNode = Instant(lf[id]);
                    foreach (var ev in backwardByTask[id]) Add(ev, evidence, null, false);
                    backRefs = RefArray(backwardByTask[id]);
                    var startEv = Evidence(req, scopeId, id, "SignedCalendarDifference", "startFloatSeconds", null, null, a.Calendar,
                        es[id], ls[id], ls[id], sf, null, [], a.SourceId, a.SourceRevision);
                    var finishEv = Evidence(req, scopeId, id, "SignedCalendarDifference", "finishFloatSeconds", null, null, a.Calendar,
                        ef[id], lf[id], lf[id], ff, null, [], a.SourceId, a.SourceRevision);
                    Add(startEv, evidence); Add(finishEv, evidence); floatRefs.Add(Str(startEv["evidenceId"])); floatRefs.Add(Str(finishEv["evidenceId"]));
                    var successors = rels.Where(r => Str(r["predecessorTaskId"]) == id).ToArray();
                    if (successors.Length == 0)
                    {
                        long bound = ef[id];
                        free = 0;
                        var endEv = Evidence(req, scopeId, id, "TerminalEarliestFinishBound", "freeFloatSeconds", null, null, a.Calendar,
                            bound, bound, ef[id], free, null, [], a.SourceId, a.SourceRevision);
                        Add(endEv, evidence); floatRefs.Add(Str(endEv["evidenceId"]));
                    }
                    else
                    {
                        var ffValues = new List<long>();
                        foreach (var relation in successors)
                        {
                            string succ = Str(relation["successorTaskId"]); var lagCal = calendars[Str(relation["lagCalendarId"] )];
                            long bound = lagCal.Retreat(es[succ], Long(relation["lagSeconds"]));
                            long maxFinish = a.Calendar.LatestFinishAtOrBefore(bound);
                            long candidate = a.Calendar.SignedWorkSeconds(ef[id], maxFinish);
                            ffValues.Add(candidate);
                            var ffEv = Evidence(req, scopeId, id, "DirectSuccessorFreeFloatBound", "freeFloatSeconds", Str(relation["relationId"]), null,
                                lagCal, ef[id], bound, maxFinish, candidate, Long(relation["lagSeconds"]), [succ], Str(relation["sourceRecordId"]), Str(relation["sourceRevisionId"]));
                            Add(ffEv, evidence); floatRefs.Add(Str(ffEv["evidenceId"]));
                        }
                        free = ffValues.Min();
                    }
                }
                else
                {
                    foreach (string field in new[] { "ls", "lf", "startFloatSeconds", "finishFloatSeconds", "totalFloatSeconds", "freeFloatSeconds" })
                        nullReasons.Add(new JsonObject { ["field"] = field, ["code"] = "OutOfScope" });
                }
                taskRows.Add(new JsonObject
                {
                    ["taskId"] = id, ["activityRevisionId"] = a.RevisionId, ["sourceRecordId"] = a.SourceId, ["sourceRevisionId"] = a.SourceRevision,
                    ["nodeKind"] = "CpmActivity", ["scopeMembership"] = inScope ? "InScope" : "OutOfScope",
                    ["calendarId"] = a.Calendar.Id, ["calendarRevisionId"] = a.Calendar.RevisionId,
                    ["originalDuration"] = a.OriginalDuration.DeepClone(), ["durationSeconds"] = a.Duration,
                    ["es"] = Instant(es[id]), ["ef"] = Instant(ef[id]), ["ls"] = lsNode, ["lf"] = lfNode,
                    ["startFloatSeconds"] = sf, ["finishFloatSeconds"] = ff, ["totalFloatSeconds"] = tf, ["freeFloatSeconds"] = free,
                    ["nullReasons"] = nullReasons, ["forwardEvidence"] = fwdRefs, ["backwardEvidence"] = backRefs, ["floatChecks"] = floatRefs
                });
            }
            var paths = DrivingPaths(targetId, members, relationships: rels, activities, calendars, es, ef);
            var scopeDiagnostics = new JsonArray();
            var negativeTasks = taskRows.OfType<JsonObject>().Where(t => t["totalFloatSeconds"] is JsonValue v && v.TryGetValue<long>(out var n) && n < 0).Select(t => Str(t["taskId"])).Order(StringComparer.Ordinal).ToArray();
            if (negativeTasks.Length > 0)
            {
                var d = Diagnostic(req, "A2_TARGET_SHORTFALL", "Advisory", scopeId, negativeTasks);
                rootDiags.Add(d.DeepClone()); scopeDiagnostics.Add(d);
            }
            var scope = new JsonObject
            {
                ["scopeId"] = scopeId, ["targetTaskId"] = targetId, ["targetEndpoint"] = Str(target["endpoint"]),
                ["anchorBasis"] = Str(target["anchorBasis"]), ["targetSource"] = Str(target["targetSource"]),
                ["targetInstant"] = Instant(targetInstant), ["earliestAchievableInstant"] = Instant(ef[targetId]),
                ["scopeMembershipTaskIds"] = StringArray(members.Order(StringComparer.Ordinal)),
                ["outOfScopeTaskIds"] = StringArray(activities.Keys.Except(scopeSet).Order(StringComparer.Ordinal)),
                ["scopeClosureRelationIds"] = StringArray(scopeRels.Select(r => Str(r["relationId"])).Order(StringComparer.Ordinal)),
                ["tasks"] = taskRows, ["drivingPaths"] = paths, ["milestones"] = new JsonArray(), ["diagnostics"] = scopeDiagnostics
            };
            scopes.Add(scope);
        }

        var orderedEvidenceIds = new List<string>(); var seenEvidenceIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var scopeNode in scopes)
            foreach (var taskNode in scopeNode!["tasks"]!.AsArray())
                foreach (string bucket in new[] { "forwardEvidence", "backwardEvidence", "floatChecks" })
                    foreach (var refNode in taskNode![bucket]!.AsArray())
                    {
                        string evidenceId = Str(refNode);
                        if (seenEvidenceIds.Add(evidenceId)) orderedEvidenceIds.Add(evidenceId);
                    }
        var evidenceArray = new JsonArray(orderedEvidenceIds.Select(id => (JsonNode)evidence[id].DeepClone()).ToArray());
        var effectiveRels = new JsonArray(rels.Select(r => new JsonObject
        {
            ["relationId"] = Str(r["relationId"]), ["revisionId"] = Str(r["revisionId"]), ["predecessorTaskId"] = Str(r["predecessorTaskId"]),
            ["successorTaskId"] = Str(r["successorTaskId"]), ["kind"] = Str(r["kind"]), ["lagSeconds"] = Long(r["lagSeconds"]),
            ["lagCalendarId"] = Str(r["lagCalendarId"]), ["sourceRecordId"] = Str(r["sourceRecordId"]), ["sourceRevisionId"] = Str(r["sourceRevisionId"])
        }).ToArray());
        var effectiveConstraints = new JsonArray(constraints.Select(c => new JsonObject
        {
            ["constraintId"] = Str(c["constraintId"]), ["revisionId"] = Str(c["revisionId"]), ["appliesToTaskId"] = Str(c["appliesToTaskId"]),
            ["kind"] = Str(c["kind"]), ["strength"] = Str(c["strength"]), ["instant"] = c["instant"]!.DeepClone(),
            ["bindingAtEarliestStart"] = Epoch(c["instant"]!.AsObject()) == es[Str(c["appliesToTaskId"])],
            ["sourceRecordId"] = Str(c["sourceRecordId"]), ["sourceRevisionId"] = Str(c["sourceRevisionId"]), ["sourceArtifactRef"] = Str(c["sourceArtifactRef"])
        }).ToArray());
        var calendarEvidence = new JsonArray(calendars.Values.Select(c => (JsonNode)new JsonObject
        {
            ["calendarId"] = c.Id, ["calendarRevisionId"] = c.RevisionId, ["contentHash"] = c.ContentHash,
            ["sourceRecordId"] = c.SourceId, ["sourceRevisionId"] = c.SourceRevision
        }).ToArray());
        return new JsonObject
        {
            ["resultSchemaVersion"] = ResultSchema, ["projectId"] = Str(req["projectId"]), ["scheduleVersionId"] = Str(req["scheduleVersionId"]),
            ["timeBasis"] = "BaselineNetwork", ["rulesVersion"] = Rules, ["supportProfileId"] = Support, ["supportProfileVersion"] = SupportVersion,
            ["calculationStatus"] = "Computed", ["dataDate"] = req["dataDate"]?.DeepClone(), ["scopeResults"] = scopes,
            ["effectiveRelationships"] = effectiveRels, ["effectiveConstraints"] = effectiveConstraints, ["calendarEvidence"] = calendarEvidence,
            ["evidenceRecords"] = evidenceArray, ["excludedSemantics"] = new JsonArray(), ["unsupportedSemantics"] = new JsonArray(), ["diagnostics"] = rootDiags
        };
    }

    private static JsonArray DrivingPaths(string targetId, string[] members, JsonObject[] relationships,
        Dictionary<string, Activity> activities, Dictionary<string, WorkCalendar> calendars, Dictionary<string, long> es, Dictionary<string, long> ef)
    {
        var paths = new List<(List<string> tasks, List<string> rels)>();
        void Walk(string task, List<string> reverseTasks, List<string> reverseRels)
        {
            var incoming = relationships.Where(r => Str(r["successorTaskId"]) == task && members.Contains(Str(r["predecessorTaskId"]), StringComparer.Ordinal)).ToArray();
            var drivers = incoming.Where(r => calendars[Str(r["lagCalendarId"])].Advance(ef[Str(r["predecessorTaskId"])], Long(r["lagSeconds"])) <= es[task]
                && activities[task].Calendar.NextStart(calendars[Str(r["lagCalendarId"])].Advance(ef[Str(r["predecessorTaskId"])], Long(r["lagSeconds"]))) == es[task]).ToArray();
            if (drivers.Length == 0) { paths.Add((reverseTasks.AsEnumerable().Reverse().ToList(), reverseRels.AsEnumerable().Reverse().ToList())); return; }
            foreach (var r in drivers)
            {
                var pred = Str(r["predecessorTaskId"]); Walk(pred, [.. reverseTasks, pred], [.. reverseRels, Str(r["relationId"])]);
            }
        }
        Walk(targetId, [targetId], []);
        var result = new JsonArray();
        foreach (var p in paths.DistinctBy(x => string.Join("|", x.tasks) + "/" + string.Join("|", x.rels)).OrderBy(x => string.Join("|", x.tasks), StringComparer.Ordinal))
            result.Add(new JsonObject { ["taskIds"] = StringArray(p.tasks), ["relationIds"] = StringArray(p.rels) });
        return result;
    }

    private static JsonObject Evidence(JsonObject request, string? scopeId, string taskId, string kind, string field,
        string? relationId, string? constraintId, WorkCalendar calendar, long? input, long? bound, long? resolved,
        long? seconds, long? lag, IEnumerable<string> related, string sourceId, string? sourceRevision = null)
    {
        sourceRevision ??= SourceRevision(request, sourceId);
        var e = new JsonObject
        {
            ["evidenceId"] = "", ["scopeId"] = scopeId, ["taskId"] = taskId, ["kind"] = kind, ["field"] = field,
            ["relationId"] = relationId, ["constraintId"] = constraintId, ["calendarId"] = calendar.Id, ["calendarRevisionId"] = calendar.RevisionId,
            ["inputInstant"] = input.HasValue ? Instant(input.Value) : null, ["boundInstant"] = bound.HasValue ? Instant(bound.Value) : null,
            ["resolvedInstant"] = resolved.HasValue ? Instant(resolved.Value) : null, ["seconds"] = seconds, ["lagSeconds"] = lag,
            ["relatedTaskIds"] = StringArray(related.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)), ["sourceRecordId"] = sourceId, ["sourceRevisionId"] = sourceRevision
        };
        e["evidenceId"] = Uuid5(EvidenceNamespace, EvidenceIdentity(request, e));
        return e;
    }
    private static JsonObject Diagnostic(JsonObject request, string code, string severity, string? scope, IEnumerable<string> tasks,
        IEnumerable<string>? relations = null, IEnumerable<string>? calendars = null, IEnumerable<string>? sources = null)
    {
        var taskSet = StringArray(tasks.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));
        var relationSet = StringArray((relations ?? []).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));
        var calendarSet = StringArray((calendars ?? []).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));
        var sourceSet = StringArray((sources ?? []).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));
        var d = new JsonObject { ["diagnosticId"] = "", ["code"] = code, ["severity"] = severity, ["scopeId"] = scope,
            ["affectedTaskIds"] = taskSet.DeepClone(), ["affectedRelationIds"] = relationSet.DeepClone(), ["affectedCalendarIds"] = calendarSet.DeepClone(), ["sourceRecordIds"] = sourceSet.DeepClone() };
        var id = new JsonObject { ["identityVersion"] = "A2-DIAGNOSTIC-ID-v1", ["projectId"] = Str(request["projectId"]), ["scheduleVersionId"] = Str(request["scheduleVersionId"]),
            ["code"] = code, ["severity"] = severity, ["scopeId"] = scope, ["affectedTaskIds"] = taskSet.DeepClone(), ["affectedRelationIds"] = relationSet.DeepClone(), ["affectedCalendarIds"] = calendarSet.DeepClone(), ["sourceRecordIds"] = sourceSet.DeepClone() };
        d["diagnosticId"] = Uuid5(DiagnosticNamespace, CanonicalJson(id)); return d;
    }

    private static string EvidenceIdentity(JsonObject request, JsonObject e)
    {
        var x = new JsonObject();
        foreach (string k in new[] { "scopeId", "taskId", "kind", "field", "relationId", "constraintId", "calendarId", "calendarRevisionId", "sourceRecordId", "sourceRevisionId", "seconds", "lagSeconds" }) x[k] = e[k]?.DeepClone();
        x["identityVersion"] = "A2-EVIDENCE-ID-v1"; x["projectId"] = Str(request["projectId"]); x["scheduleVersionId"] = Str(request["scheduleVersionId"]);
        x["relatedTaskIds"] = e["relatedTaskIds"]!.DeepClone(); x["inputInstant"] = e["inputInstant"] is null ? null : Epoch(e["inputInstant"]!.AsObject());
        x["boundInstant"] = e["boundInstant"] is null ? null : Epoch(e["boundInstant"]!.AsObject()); x["resolvedInstant"] = e["resolvedInstant"] is null ? null : Epoch(e["resolvedInstant"]!.AsObject());
        return CanonicalJson(x);
    }
    private static string CanonicalJson(JsonNode node) => JsonSerializer.Serialize(SortNode(node), new JsonSerializerOptions { WriteIndented = false });
    private static object? SortNode(JsonNode? n) => n switch
    {
        null => null,
        JsonObject o => o.OrderBy(p => p.Key, StringComparer.Ordinal).ToDictionary(p => p.Key, p => SortNode(p.Value), StringComparer.Ordinal),
        JsonArray a => a.Select(SortNode).ToArray(),
        JsonValue v when v.TryGetValue<string>(out var s) => s,
        JsonValue v when v.TryGetValue<long>(out var l) => l,
        JsonValue v when v.TryGetValue<bool>(out var b) => b,
        _ => throw new InvalidOperationException("Unsupported identity JSON value.")
    };
    private static string Uuid5(Guid ns, string name)
    {
        byte[] nsBytes = ns.ToByteArray(); SwapGuid(nsBytes);
        byte[] nameBytes = Encoding.UTF8.GetBytes(name); byte[] all = [.. nsBytes, .. nameBytes];
        byte[] hash = SHA1.HashData(all); byte[] g = hash[..16]; g[6] = (byte)((g[6] & 0x0f) | 0x50); g[8] = (byte)((g[8] & 0x3f) | 0x80); SwapGuid(g);
        return new Guid(g).ToString("D");
    }
    private static void SwapGuid(byte[] b) { (b[0],b[3])=(b[3],b[0]); (b[1],b[2])=(b[2],b[1]); (b[4],b[5])=(b[5],b[4]); (b[6],b[7])=(b[7],b[6]); }
    private static void Add(List<JsonObject> list, Dictionary<string, JsonObject> all, JsonObject item) { all[Str(item["evidenceId"])] = item; list.Add(item); }
    private static void Add(JsonObject item, Dictionary<string, JsonObject> all, JsonObject? unused = null, bool noOp = false) { all[Str(item["evidenceId"])] = item; }
    private static JsonArray RefArray(IEnumerable<JsonObject> items) => new(items.Select(x => (JsonNode?)JsonValue.Create(Str(x["evidenceId"]))).ToArray());
    private static JsonArray StringArray(IEnumerable<string> strings) => new(strings.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray());
    private static long Epoch(JsonObject i) => i["utcEpochSeconds"]!.GetValue<long>();
    private static JsonObject Instant(long seconds)
    {
        var dt = DateTimeOffset.FromUnixTimeSeconds(seconds).ToOffset(FixedOffset);
        return new JsonObject { ["utcEpochSeconds"] = seconds, ["localDateTime"] = dt.ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture), ["originalOffset"] = "+08:00", ["calculationPrecision"] = "second" };
    }
    private static string Str(JsonNode? n) => n?.GetValue<string>() ?? throw new CalculationInputException("Required string missing.");
    private static long Long(JsonNode? n) => n?.GetValue<long>() ?? throw new CalculationInputException("Required integer missing.");
    private static string ProjectStartSource(JsonObject request)
    {
        string projectId = Str(request["projectId"]);
        var rec = request["syntheticSourceRecords"]!.AsArray().Select(n => n!.AsObject()).FirstOrDefault(r => r["recordKind"]!.GetValue<string>() == "SyntheticFixtureMapping" && Str(r["basis"]!["sourceEntityId"]) == projectId);
        return rec is null ? throw new InvalidOperationException("Synthetic ProjectStart source mapping missing.") : Str(rec["recordId"]);
    }
    private static string SourceRevision(JsonObject request, string sourceId) => request["syntheticSourceRecords"]!.AsArray().Select(n => n!.AsObject()).FirstOrDefault(x => Str(x["recordId"]) == sourceId)?["recordRevisionId"]?.GetValue<string>() ?? throw new InvalidOperationException("Source revision missing: " + sourceId);
    private static string[] Ancestors(string target, JsonObject[] rels)
    {
        var set = new HashSet<string>(StringComparer.Ordinal) { target }; var todo = new Stack<string>(); todo.Push(target);
        while (todo.Count > 0)
        {
            string current = todo.Pop();
            foreach (var r in rels.Where(r => Str(r["successorTaskId"]) == current))
            {
                var p = Str(r["predecessorTaskId"]); if (set.Add(p)) todo.Push(p);
            }
        }
        return set.Order(StringComparer.Ordinal).ToArray();
    }
    private static string[] TopologicalOrder(IEnumerable<string> ids, JsonObject[] rels)
    {
        var nodes = ids.Order(StringComparer.Ordinal).ToArray(); var indegree = nodes.ToDictionary(x => x, _ => 0, StringComparer.Ordinal);
        foreach (var r in rels) { string a = Str(r["predecessorTaskId"]), b = Str(r["successorTaskId"]); if (!indegree.ContainsKey(a) || !indegree.ContainsKey(b)) throw new A2BlockedCalculationException("A2_INVALID_REFERENCE_OR_CYCLE", "Relationship references unknown activity.", [a, b], [Str(r["relationId"])], [], [Str(r["sourceRecordId"])]); indegree[b]++; }
        var q = new SortedSet<string>(indegree.Where(x => x.Value == 0).Select(x => x.Key), StringComparer.Ordinal); var result = new List<string>();
        while (q.Count > 0) { string n = q.Min!; q.Remove(n); result.Add(n); foreach (var r in rels.Where(r => Str(r["predecessorTaskId"]) == n)) { var b = Str(r["successorTaskId"]); if (--indegree[b] == 0) q.Add(b); } }
        if (result.Count != nodes.Length) throw new A2BlockedCalculationException("A2_INVALID_REFERENCE_OR_CYCLE", "Network contains a cycle.", nodes.Except(result, StringComparer.Ordinal)); return result.ToArray();
    }
    private static void ValidateRequest(JsonObject r)
    {
        if (Str(r["timeBasis"]) != "BaselineNetwork" || Str(r["supportProfileId"]) != Support || Str(r["supportProfileVersion"]) != SupportVersion || Str(r["rulesVersion"]) != Rules || Str(r["hashProfileId"]) != "CORE-CANONICAL" || Str(r["hashProfileVersion"]) != "1.1.0") throw new A2BlockedCalculationException("A2_UNSUPPORTED_SEMANTIC", "Request is outside A2 published profile.");
        if (Str(r["purpose"]) != "Baseline") throw new A2BlockedCalculationException("A2_UNSUPPORTED_SEMANTIC", "Unsupported request purpose.");
        if (r["actuals"]!.AsArray().Count != 0 || r["remainingWorkRecords"]!.AsArray().Count != 0 || r["excludedInputs"]!.AsArray().Count != 0) throw new CalculationInputException("Actual/remaining/excluded inputs are outside A2 profile.");
        foreach (var rel in r["relationships"]!.AsArray().Select(n => n!.AsObject()))
        {
            if (Str(rel["kind"]) != "FS" || Long(rel["lagSeconds"]) < 0)
                throw new A2BlockedCalculationException("A2_UNSUPPORTED_SEMANTIC", "A2 supports only FS with nonnegative Lag.",
                    [Str(rel["predecessorTaskId"]), Str(rel["successorTaskId"])], [Str(rel["relationId"])], [], [Str(rel["sourceRecordId"])]);
        }
        foreach (var c in r["constraints"]!.AsArray().Select(n => n!.AsObject()))
            if (Str(c["kind"]) != "SNET" || Str(c["strength"]) != "Hard")
                throw new A2BlockedCalculationException("A2_UNSUPPORTED_SEMANTIC", "A2 supports only hard SNET constraints.",
                    [Str(c["appliesToTaskId"])], [], [], [Str(c["sourceRecordId"])]);
        if (r["analysisTargets"]!.AsArray().Count == 0) throw new A2BlockedCalculationException("A2_INVALID_REFERENCE_OR_CYCLE", "At least one AnalysisTarget is required.");
        if (r["timeZoneRulesVersion"] is not null || r["timeZoneResolution"]!["timeZoneRulesVersion"] is not null)
            throw new A2BlockedCalculationException("A2_UNSUPPORTED_SEMANTIC", "General TZDB/DST resolution is outside the fixed-offset synthetic A2 profile.");
        foreach (var t in r["analysisTargets"]!.AsArray().Select(n => n!.AsObject()))
        {
            if (Str(t["endpoint"]) != "Finish") throw new A2BlockedCalculationException("A2_UNSUPPORTED_SEMANTIC", "A2 supports Finish targets only.", [Str(t["targetTaskId"])]);
            string basis = Str(t["anchorBasis"]), source = Str(t["targetSource"]);
            if (basis == "ExplicitTargetDate") { if (t["targetDate"] is null || source != "Internal") throw new A2BlockedCalculationException("A2_UNSUPPORTED_SEMANTIC", "Explicit target must have an Internal target date.", [Str(t["targetTaskId"])]); }
            else if (basis == "EarliestAchievableEndpoint") { if (t["targetDate"] is not null || source != "Analysis") throw new A2BlockedCalculationException("A2_UNSUPPORTED_SEMANTIC", "Earliest target must be an Analysis target without a date.", [Str(t["targetTaskId"])]); }
            else throw new A2BlockedCalculationException("A2_UNSUPPORTED_SEMANTIC", "Unsupported AnalysisTarget basis.", [Str(t["targetTaskId"])]);
        }
    }

    private static void ValidateDecimalLexemes(JsonObject request)
    {
        foreach (var n in request["activities"]!.AsArray().Select(x => x!.AsObject()))
        {
            string text = Str(n["originalDuration"]!["value"]);
            if (!decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out _))
                throw new CalculationInputException("Original duration is not a normalizable Decimal value.");
        }
        foreach (var n in request["relationships"]!.AsArray().Select(x => x!.AsObject()))
        {
            string text = Str(n["originalLag"]!["value"]);
            if (!decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out _))
                throw new CalculationInputException("Original Lag is not a normalizable Decimal value.");
        }
    }

    private sealed class A2BlockedCalculationException : Exception
    {
        public string Code { get; }
        public string[] TaskIds { get; }
        public string[] RelationIds { get; }
        public string[] CalendarIds { get; }
        public string[] SourceRecordIds { get; }
        public A2BlockedCalculationException(string code, string message, IEnumerable<string>? taskIds = null,
            IEnumerable<string>? relationIds = null, IEnumerable<string>? calendarIds = null, IEnumerable<string>? sourceRecordIds = null) : base(message)
        {
            Code = code;
            TaskIds = (taskIds ?? []).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
            RelationIds = (relationIds ?? []).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
            CalendarIds = (calendarIds ?? []).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
            SourceRecordIds = (sourceRecordIds ?? []).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        }
    }

    private static void ValidateInputInstants(JsonNode node)
    {
        if (node is JsonObject obj)
        {
            if (obj["utcEpochSeconds"] is JsonValue epochNode)
            {
                long epoch; string local, offset;
                try { epoch = epochNode.GetValue<long>(); local = Str(obj["localDateTime"]); offset = Str(obj["originalOffset"]); }
                catch (Exception ex) when (ex is InvalidOperationException or FormatException or CalculationInputException) { throw new CalculationInputException("Malformed source instant."); }
                if (offset != "+08:00" || !DateTimeOffset.TryParse(local, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var value) ||
                    value.Offset != FixedOffset || value.Ticks % TimeSpan.TicksPerSecond != 0 || value.ToUnixTimeSeconds() != epoch)
                    throw new CalculationInputException("Input instant is not an exact, self-consistent fixed +08:00 second.");
            }
            foreach (var p in obj) if (p.Value is not null) ValidateInputInstants(p.Value);
        }
        else if (node is JsonArray array) foreach (var x in array) if (x is not null) ValidateInputInstants(x);
    }

    private sealed class Activity
    {
        public string Id { get; } public string RevisionId { get; } public string SourceId { get; } public string SourceRevision { get; }
        public JsonObject OriginalDuration { get; } public WorkCalendar Calendar { get; } public long Duration { get; }
        public Activity(JsonObject n, Dictionary<string, WorkCalendar> calendars)
        {
            Id = Str(n["taskId"]); RevisionId = Str(n["activityRevisionId"]); SourceId = Str(n["sourceRecordId"]); SourceRevision = Str(n["sourceRevisionId"]);
            OriginalDuration = n["originalDuration"]!.AsObject(); Calendar = calendars[Str(n["calendarId"])];
            var value = decimal.Parse(Str(OriginalDuration["value"]), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);
            long factor;
            try
            {
                factor = Str(OriginalDuration["unit"]) switch
                {
                    "WorkingDay" => checked(Long(OriginalDuration["projectMinutesPerWorkingDay"]) * 60L),
                    "WorkingHour" => 3600L, "WorkingMinute" => 60L, "Second" => 1L,
                    _ => throw new A2BlockedCalculationException("A2_UNSUPPORTED_SEMANTIC", "Unsupported duration unit.", [Id], [], [Calendar.Id], [SourceId])
                };
            }
            catch (OverflowException) { throw new A2BlockedCalculationException("A2_PRECISION_UNSUPPORTED", "Duration conversion factor exceeds supported Int64 seconds.", [Id], [], [Calendar.Id], [SourceId]); }
            decimal exact;
            try { exact = checked(value * factor); }
            catch (OverflowException) { throw new A2BlockedCalculationException("A2_PRECISION_UNSUPPORTED", "Duration exceeds supported Decimal-to-Int64-seconds conversion.", [Id], [], [Calendar.Id], [SourceId]); }
            if (exact != decimal.Truncate(exact) || exact <= 0 || exact > long.MaxValue)
                throw new A2BlockedCalculationException("A2_PRECISION_UNSUPPORTED", "Duration cannot be exactly represented as positive Int64 seconds.", [Id], [], [Calendar.Id], [SourceId]);
            Duration = (long)exact;
            if (n["calculationDurationSeconds"]!.GetValue<long>() != Duration)
                throw new A2BlockedCalculationException("A2_INCONSISTENT_INPUT", "Stored calculationDurationSeconds contradicts exact conversion.", [Id], [], [Calendar.Id], [SourceId]);
        }
    }
    private sealed class WorkCalendar
    {
        private readonly (long start, long end)[] _intervals;
        public string Id { get; } public string RevisionId { get; } public string SourceId { get; } public string SourceRevision { get; } public string ContentHash { get; }
        public WorkCalendar(JsonObject c)
        {
            Id = Str(c["calendarId"]); RevisionId = Str(c["revisionId"]); SourceId = Str(c["sourceRecordId"]); SourceRevision = Str(c["syntheticSourceRecord"]!["recordRevisionId"]); ContentHash = Str(c["contentHash"]);
            string key = Str(c["calendarKey"]);
            var raw = c["resolvedWorkIntervals"]!.AsArray().Select(x => x!.AsObject()).Select(x => (start: Long(x["startUtcEpochSeconds"]), end: Long(x["endUtcEpochSeconds"]))).ToArray();
            if (raw.Length == 0 || raw.Any(x => x.end <= x.start) || raw.Zip(raw.Skip(1)).Any(p => p.First.end > p.Second.start)) throw new CalculationInputException("Calendar intervals invalid or overlapping.");
            ValidateResolvedCalendar(c, key, raw);
            _intervals = raw;
        }
        private static void ValidateResolvedCalendar(JsonObject c, string key, (long start, long end)[] actual)
        {
            static long ParseFixed(string text)
            {
                if (!DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var d) || d.Offset != FixedOffset || d.Ticks % TimeSpan.TicksPerSecond != 0)
                    throw new CalculationInputException("Calendar coverage must be exact fixed +08:00 seconds.");
                return d.ToUnixTimeSeconds();
            }
            long start = ParseFixed(Str(c["coverageStart"])), end = ParseFixed(Str(c["coverageEndExclusive"]));
            if (end <= start || Long(c["coverageStartUtcEpochSeconds"]) != start || Long(c["coverageEndExclusiveUtcEpochSeconds"]) != end)
                throw new CalculationInputException("Calendar coverage text and UTC bounds disagree.");
            var rule = c["ruleDefinitionFromExistingCaseSpec"] as JsonObject ?? throw new CalculationInputException("Calendar rule definition is required.");
            var expected = new List<(long start, long end)>();
            if (key == "C24")
            {
                if (!SetEquals(rule, "kind", "weeklyPattern") || Str(rule["kind"]) != "continuous" || Str(rule["weeklyPattern"]) != "all days, 00:00-24:00")
                    throw new CalculationInputException("C24 rule definition is outside BASELINE-CORE-A2.");
                expected.Add((start, end));
            }
            else if (key is "C5" or "C7")
            {
                if (!SetEquals(rule, "kind", "workingDays", "sessions") || Str(rule["kind"]) != "weekly")
                    throw new CalculationInputException($"{key} rule definition is outside BASELINE-CORE-A2.");
                string weekdays = key == "C5" ? "Monday-Friday" : "Monday-Sunday";
                if (Str(rule["workingDays"]) != weekdays || rule["sessions"] is not JsonArray sessions ||
                    !sessions.Select(x => x!.GetValue<string>()).Order(StringComparer.Ordinal).SequenceEqual(new[] { "08:00-12:00", "13:00-17:00" }, StringComparer.Ordinal))
                    throw new CalculationInputException($"{key} sessions or working days do not match the published profile.");
                var localStart = DateTimeOffset.FromUnixTimeSeconds(start).ToOffset(FixedOffset).Date;
                var localEnd = DateTimeOffset.FromUnixTimeSeconds(end).ToOffset(FixedOffset).Date.AddDays(1);
                for (var day = localStart; day < localEnd; day = day.AddDays(1))
                {
                    if (key == "C5" && (day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)) continue;
                    foreach (var (from, to) in new[] { (8, 12), (13, 17) })
                    {
                        var a = new DateTimeOffset(day.AddHours(from), FixedOffset).ToUnixTimeSeconds();
                        var b = new DateTimeOffset(day.AddHours(to), FixedOffset).ToUnixTimeSeconds();
                        a = Math.Max(a, start); b = Math.Min(b, end); if (b > a) expected.Add((a, b));
                    }
                }
            }
            else throw new CalculationInputException("Unsupported A2 calendar key: " + key);
            if (!actual.SequenceEqual(expected)) throw new CalculationInputException($"{key} resolved work intervals contradict its declared synthetic rule.");
        }
        private static bool SetEquals(JsonObject obj, params string[] keys) => obj.Select(x => x.Key).Order(StringComparer.Ordinal).SequenceEqual(keys.Order(StringComparer.Ordinal), StringComparer.Ordinal);
        public long NextStart(long lower)
        {
            foreach (var i in _intervals) { if (lower <= i.start) return i.start; if (lower < i.end) return lower; }
            throw new CalculationInputException("Calendar coverage exhausted during forward calculation.");
        }
        public long Advance(long start, long seconds)
        {
            if (seconds < 0) throw new CalculationInputException("Negative advance unsupported.");
            // A zero Lag is an endpoint identity, including at a work-session boundary.
            // Calendar snapping belongs to the successor activity's NextStart operation.
            if (seconds == 0) return start;
            long remaining = seconds, cursor = start;
            foreach (var i in _intervals)
            {
                if (cursor < i.start) cursor = i.start;
                if (cursor >= i.end) continue;
                long available = i.end - cursor;
                if (remaining <= available) return cursor + remaining;
                remaining -= available; cursor = i.end;
            }
            throw new CalculationInputException("Calendar coverage exhausted during advance.");
        }
        public long Retreat(long finish, long seconds)
        {
            if (seconds < 0) throw new CalculationInputException("Negative retreat unsupported.");
            // Retain the exact endpoint for zero Lag; do not snap it to a prior session.
            if (seconds == 0) return finish;
            long remaining = seconds;
            foreach (var i in _intervals.Reverse())
            {
                long cursor = Math.Min(finish, i.end); if (cursor <= i.start) continue;
                long available = cursor - i.start;
                if (remaining <= available) return cursor - remaining;
                remaining -= available; finish = i.start;
            }
            throw new CalculationInputException("Calendar coverage exhausted during retreat.");
        }
        public long LatestFinishAtOrBefore(long bound)
        {
            foreach (var i in _intervals.Reverse()) if (i.start < bound) return Math.Min(bound, i.end);
            throw new CalculationInputException("Calendar coverage exhausted during finish-bound resolution.");
        }
        public long SignedWorkSeconds(long from, long to)
        {
            if (from == to) return 0; if (to < from) return -SignedWorkSeconds(to, from);
            long sum = 0; foreach (var i in _intervals) { long a = Math.Max(from, i.start), b = Math.Min(to, i.end); if (b > a) sum = checked(sum + b - a); } return sum;
        }
    }
}

public sealed class A2CalculationResult
{
    public JsonObject Result { get; }
    public string InputHash { get; }
    public string CoreOutputHash { get; }
    public A2CalculationResult(JsonObject result, string inputHash, string coreOutputHash) { Result = result; InputHash = inputHash; CoreOutputHash = coreOutputHash; }
}

/// <summary>Deep immutable snapshot for ScheduleCalculationRequest@1.1.0.</summary>
public sealed class A2ScheduleCalculationRequest
{
    private readonly string _json;
    private A2ScheduleCalculationRequest(JsonObject request) => _json = request.ToJsonString();
    public JsonObject Snapshot => JsonNode.Parse(_json)!.AsObject();
    public static A2ScheduleCalculationRequest FromRequest(JsonObject request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return new A2ScheduleCalculationRequest((JsonObject)request.DeepClone());
    }
    public static A2ScheduleCalculationRequest FromFixture(JsonObject fixture)
    {
        ArgumentNullException.ThrowIfNull(fixture);
        return FromRequest(fixture["request"]?.AsObject() ?? throw new CalculationInputException("Fixture request is required."));
    }
}

internal static class A2CanonicalHash
{
    private static readonly JsonSerializerOptions CanonicalOptions = new() { WriteIndented = false, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    public static string InputHash(JsonObject request, JsonObject registry)
    {
        var normalized = Normalize(request, registry["inputWhitelist"]!.AsObject(), "request");
        return "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(normalized, CanonicalOptions))));
    }
    public static string CoreOutputHash(JsonObject req, JsonObject result, string inputHash, JsonObject registry)
    {
        var normalizedResult = Normalize(result, registry["resultWhitelist"]!.AsObject(), "result");
        var projection = new JsonObject { ["hashProfileId"] = req["hashProfileId"]!.DeepClone(), ["hashProfileVersion"] = req["hashProfileVersion"]!.DeepClone(), ["inputHash"] = inputHash, ["result"] = result.DeepClone() };
        var p = new JsonObject { ["hashProfileId"] = registry["inputWhitelist"]!["properties"]!["hashProfileId"]!.DeepClone(), ["hashProfileVersion"] = registry["inputWhitelist"]!["properties"]!["hashProfileVersion"]!.DeepClone(), ["inputHash"] = new JsonObject { ["types"] = new JsonArray("string") }, ["result"] = registry["resultWhitelist"]!.DeepClone() };
        var normalizedProjection = Normalize(projection, new JsonObject { ["types"] = new JsonArray("object"), ["properties"] = new JsonObject { ["hashProfileId"] = registry["inputWhitelist"]!["properties"]!["hashProfileId"]!.DeepClone(), ["hashProfileVersion"] = registry["inputWhitelist"]!["properties"]!["hashProfileVersion"]!.DeepClone(), ["inputHash"] = new JsonObject { ["types"] = new JsonArray("string"), ["required"] = true }, ["result"] = registry["resultWhitelist"]!.DeepClone() }, ["additionalProperties"] = false }, "projection");
        return "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(normalizedProjection, CanonicalOptions))));
    }
    private static JsonNode? Normalize(JsonNode? value, JsonObject schema, string path)
    {
        if (value is null) { if (!schema["types"]!.AsArray().Any(x => x!.GetValue<string>() == "null")) throw new CalculationInputException($"{path}: null forbidden"); return null; }
        if (value is JsonObject discriminated && schema["discriminator"] is JsonObject discriminator)
        {
            string property = discriminator["property"]!.GetValue<string>(); string tag = discriminated[property]!.GetValue<string>();
            if (discriminator["variants"]?[tag] is not JsonObject variant) throw new CalculationInputException($"{path}: unknown discriminator {tag}");
            return Normalize(value, variant, path);
        }
        var types = schema["types"]!.AsArray().Select(x => x!.GetValue<string>()).ToArray();
        if (value is JsonObject obj)
        {
            if (!types.Contains("object") || schema["properties"] is not JsonObject props) throw new CalculationInputException($"{path}: object shape invalid");
            foreach (var p in obj) if (!props.ContainsKey(p.Key)) throw new CalculationInputException($"{path}: unexpected field {p.Key}");
            foreach (var p in props) if (p.Value!["required"]?.GetValue<bool>() == true && !obj.ContainsKey(p.Key)) throw new CalculationInputException($"{path}: missing {p.Key}");
            var result = new JsonObject(); foreach (var p in obj.OrderBy(x => x.Key, StringComparer.Ordinal)) result[p.Key] = Normalize(p.Value, props[p.Key]!.AsObject(), path + "." + p.Key); return result;
        }
        if (value is JsonArray arr)
        {
            if (!types.Contains("array")) throw new CalculationInputException($"{path}: array shape invalid");
            if (schema["items"]!["emptyOnly"]?.GetValue<bool>() == true) { if (arr.Count != 0) throw new CalculationInputException($"{path}: only empty array supported"); return new JsonArray(); }
            var items = arr.Select(x => Normalize(x, schema["items"]!.AsObject(), path + "[]")).ToList();
            string ordering = schema["ordering"]?.GetValue<string>() ?? "sequence";
            if (ordering.StartsWith("key:")) { string k = ordering[4..]; items = items.OrderBy(x => x![k]!.ToJsonString(), StringComparer.Ordinal).ToList(); if (items.Select(x => x![k]!.ToJsonString()).Distinct().Count() != items.Count) throw new CalculationInputException(path + ": duplicate identity"); }
            else if (ordering == "string-set") items = items.OrderBy(x => x!.GetValue<string>(), StringComparer.Ordinal).ToList();
            else if (ordering.StartsWith("tuple:")) items = items.OrderBy(x => x!["startUtcEpochSeconds"]!.GetValue<long>()).ThenBy(x => x!["endUtcEpochSeconds"]!.GetValue<long>()).ToList();
            else if (ordering.StartsWith("path-set:")) items = items.OrderBy(x => x!["taskIds"]!.ToJsonString(), StringComparer.Ordinal).ThenBy(x => x!["relationIds"]!.ToJsonString(), StringComparer.Ordinal).ToList();
            return new JsonArray(items.ToArray());
        }
        if (value is JsonValue j)
        {
            if (j.TryGetValue<string>(out var s)) { if (!types.Contains("string")) throw new CalculationInputException(path + ": string invalid"); s = s.Normalize(NormalizationForm.FormC); if (schema["const"] is JsonValue c && c.GetValue<string>() != s) throw new CalculationInputException(path + ": const mismatch"); if (schema["enum"] is JsonArray e && !e.Any(x => x!.GetValue<string>() == s)) throw new CalculationInputException(path + ": enum mismatch"); return JsonValue.Create(s); }
            if (j.TryGetValue<long>(out var l)) { if (!types.Contains("integer")) throw new CalculationInputException(path + ": integer invalid"); return JsonValue.Create(l); }
            if (j.TryGetValue<bool>(out var b)) { if (!types.Contains("boolean")) throw new CalculationInputException(path + ": boolean invalid"); return JsonValue.Create(b); }
        }
        throw new CalculationInputException(path + ": unsupported JSON value");
    }
}
