using System.Text.Json.Nodes;

namespace ScheduleDesk.Scheduling;

/// <summary>Only the JSON input boundary translates malformed shapes into input exceptions.
/// No runtime engine exception is caught or reclassified here.</summary>
internal static class CalculationInputShape
{
    internal static void Validate(JsonObject request)
    {
        Strings(request, "requestSchemaVersion projectId scheduleVersionId sourceVersionKind purpose rulesVersion supportProfileId supportProfileVersion hashProfileId hashProfileVersion projectTimeZoneId instantQuantum durationQuantum lagQuantum calendarCoverageStart calendarCoverageEndExclusive scheduleVersionIdentityKind timeBasis constraintAuthority");
        NullableString(request, "sourceContentHash"); NullableString(request, "timeZoneRulesVersion");
        Instant(Object(request["projectEarliestStart"], "projectEarliestStart"));
        var resolution = Object(request["timeZoneResolution"], "timeZoneResolution");
        Strings(resolution, "requestedZoneId resolutionBasis zoneRuleBlocker"); NullableString(resolution, "timeZoneRulesVersion");
        foreach (var name in new[] { "calendars", "activities", "relationships", "constraints", "analysisTargets", "actuals", "remainingWorkRecords", "excludedInputs", "syntheticSourceRecords" })
            _ = Array(request[name], name);
        foreach (var node in Array(request["calendars"], "calendars"))
        {
            var c = Object(node, "Calendar");
            Strings(c, "calendarId calendarKey revisionId timeZoneId coverageStart coverageEndExclusive sourceRecordId");
            Integer(c["coverageStartUtcEpochSeconds"], "Calendar coverage start"); Integer(c["coverageEndExclusiveUtcEpochSeconds"], "Calendar coverage end");
            Strings(Object(c["syntheticSourceRecord"], "Calendar synthetic source"), "recordRevisionId");
            var definition = Object(c["ruleDefinitionFromExistingCaseSpec"], "Calendar rule definition");
            Strings(definition, "kind");
            if (c["calendarKey"]!.GetValue<string>() == "C5")
            {
                Strings(definition, "workingDays");
                foreach (var session in Array(definition["sessions"], "C5 sessions")) String(session, "C5 session");
            }
            if (c["calendarKey"]!.GetValue<string>() == "C24") Strings(definition, "weeklyPattern");
            foreach (var field in new[] { "weeklyPattern", "workingDays" }) OptionalString(definition, field);
            if (definition.ContainsKey("sessions"))
                foreach (var session in Array(definition["sessions"], "sessions")) String(session, "session");
            foreach (var raw in Array(c["resolvedWorkIntervals"], "resolvedWorkIntervals"))
            {
                var interval = Object(raw, "resolved interval");
                Integer(interval["startUtcEpochSeconds"], "interval start"); Integer(interval["endUtcEpochSeconds"], "interval end");
                if (interval.ContainsKey("utcOffsetSeconds")) Integer(interval["utcOffsetSeconds"], "interval offset");
                OptionalString(interval, "startLocalInclusive"); OptionalString(interval, "endLocalExclusive");
            }
        }
        foreach (var node in Array(request["activities"], "activities"))
        {
            var a = Object(node, "Activity");
            Strings(a, "taskId activityRevisionId nodeKind calendarId sourceRecordId sourceRevisionId");
            Integer(a["calculationDurationSeconds"], "activity duration");
            Original(Object(a["originalDuration"], "originalDuration"));
        }
        foreach (var node in Array(request["relationships"], "relationships"))
        {
            var r = Object(node, "Relationship");
            Strings(r, "relationId revisionId predecessorTaskId successorTaskId kind lagCalendarId scope sourceArtifactRef sourceRevisionId");
            Integer(r["lagSeconds"], "Lag seconds"); Original(Object(r["originalLag"], "originalLag"));
        }
        foreach (var node in Array(request["constraints"], "constraints"))
        {
            var c = Object(node, "Constraint");
            Strings(c, "constraintId revisionId kind appliesToTaskId strength sourceRecordId sourceRevisionId sourceArtifactRef");
            Instant(Object(c["instant"], "Constraint instant"));
        }
        foreach (var node in Array(request["analysisTargets"], "analysisTargets"))
            Strings(Object(node, "AnalysisTarget"), "scopeId targetTaskId endpoint anchorBasis targetSource");
        foreach (var node in Array(request["syntheticSourceRecords"], "syntheticSourceRecords"))
        {
            var source = Object(node, "Source");
            Strings(source, "recordId revisionId");
            Boolean(source["synthetic"], "synthetic"); Boolean(source["notExternalEvidence"], "notExternalEvidence");
        }
        foreach (var (name, id) in new[] { ("actuals", "actualId"), ("remainingWorkRecords", "recordId"), ("excludedInputs", "inputId") })
            foreach (var node in Array(request[name], name)) Strings(Object(node, name), id);
    }

    private static void Original(JsonObject original)
    {
        Strings(original, "value unit sourceRecordId sourceRevisionId sourceFieldPath");
        if (original.ContainsKey("projectMinutesPerWorkingDay")) Integer(original["projectMinutesPerWorkingDay"], "working-day conversion");
        OptionalString(original, "sourcePrecision");
        if (original.ContainsKey("conversionBasis"))
        {
            var basis = Object(original["conversionBasis"], "conversionBasis");
            Integer(basis["secondsPerUnitNumerator"], "conversion numerator");
            Integer(basis["secondsPerUnitDenominator"], "conversion denominator");
        }
    }
    private static void Instant(JsonObject instant)
    {
        Strings(instant, "localDateTime"); Integer(instant["utcEpochSeconds"], "instant");
        foreach (var field in new[] { "sourcePrecision", "originalOffset", "sourceRecordId", "sourceRevisionId" }) OptionalString(instant, field);
    }
    private static JsonObject Object(JsonNode? node, string name) =>
        node as JsonObject ?? throw new CalculationInputException(name + " must be a JSON object.");
    private static JsonArray Array(JsonNode? node, string name) =>
        node as JsonArray ?? throw new CalculationInputException(name + " must be a JSON array.");
    private static void Strings(JsonObject value, string names)
    {
        foreach (var name in names.Split(' ')) String(value[name], name);
    }
    private static void String(JsonNode? node, string name)
    {
        if (node is not JsonValue value || !value.TryGetValue<string>(out var text) || text is null)
            throw new CalculationInputException(name + " must be a JSON string.");
    }
    private static void Integer(JsonNode? node, string name)
    {
        if (node is not JsonValue value || !value.TryGetValue<long>(out _))
            throw new CalculationInputException(name + " must be an Int64 JSON integer.");
    }
    private static void Boolean(JsonNode? node, string name)
    {
        if (node is not JsonValue value || !value.TryGetValue<bool>(out _))
            throw new CalculationInputException(name + " must be a JSON boolean.");
    }
    private static void OptionalString(JsonObject value, string name)
    {
        if (value.ContainsKey(name)) String(value[name], name);
    }
    private static void NullableString(JsonObject value, string name)
    {
        if (!value.ContainsKey(name)) throw new CalculationInputException("Missing nullable field " + name + ".");
        if (value[name] is not null) String(value[name], name);
    }
}
