using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ScheduleDesk.Application.Mspdi;

internal sealed record PilotOptions(string DataOrigin, Guid ProjectId, Guid ScheduleVersionId,
    string Anchor, int TargetUid, string TargetFinish);
internal sealed record PilotInputDigests(string XmlSha256, string ConfigurationSha256, string DossierSha256,
    string ReviewSha256, string OptionsSha256, string RegistrySha256);
internal sealed record PilotTask(int SourceUid, Guid TaskId, string Name, string RawDuration,
    string DurationPath, long DurationSeconds, MspdiPlanDate RecordedStart, MspdiPlanDate RecordedFinish);
internal sealed record PilotBinding(string PilotPolicy, string IdentityPolicy, PilotInputDigests Digests,
    MspdiPlanBinding ReviewBinding, string ReviewerLabel, PilotOptions Options);
internal sealed record PilotRequest(PilotBinding Binding, IReadOnlyList<PilotTask> Tasks,
    IReadOnlyList<MspdiFs0Relation> SourceRelations, string RequestJson)
{
    public const string DataOrigin = "Synthetic/Test";
    public const string Schema = "ScheduleCalculationRequest@1.1.0";
    private const string Policy = "MSPDI-SYNTHETIC-IMPORT-PILOT-1";
    private const string TaskIdentity = "ScheduleDesk/MSPDI/Task/";
    private const string Offset = "+08:00";
    private const string Zone = "UTC+08:00";
    private static readonly JsonSerializerOptions JsonOptions = MspdiReviewGate.JsonOptions;

    public static PilotRequest Create(MspdiPlanProjection plan, MspdiPlanBinding reviewBinding,
        string reviewerLabel, PilotOptions options, string reviewHash, string optionsHash, string registryHash)
    {
        if (options.DataOrigin != DataOrigin || options.ProjectId == Guid.Empty ||
            options.ScheduleVersionId == Guid.Empty || options.ProjectId == options.ScheduleVersionId)
            throw new InvalidDataException("Expected Synthetic/Test and distinct non-empty project and version UUIDs.");

        DateTimeOffset start = ParseFixed(plan.Calendar.CoverageStart);
        DateTimeOffset end = ParseFixed(plan.Calendar.CoverageEnd);
        DateTimeOffset anchor = ParseFixed(options.Anchor);
        DateTimeOffset target = ParseFixed(options.TargetFinish);
        if (anchor < start || anchor >= end || target < anchor || target > end)
            throw new InvalidDataException("The explicit anchor and target finish must be ordered and inside C24 coverage.");

        var tasks = plan.Activities.Select(task => new PilotTask(task.SourceUid, Uuid(options.ProjectId,
            TaskIdentity + task.SourceUid.ToString(CultureInfo.InvariantCulture)), task.Name, task.DurationSourceValue,
            task.DurationSource.Path, task.DurationSeconds, task.RecordedStart, task.RecordedFinish)).ToArray();
        var taskByUid = tasks.ToDictionary(x => x.SourceUid);
        if (!taskByUid.TryGetValue(options.TargetUid, out var targetTask))
            throw new InvalidDataException("The explicit finish target UID must identify a reviewed source activity.");

        var digests = new PilotInputDigests(reviewBinding.Relationships.SourceSha256, reviewBinding.ConfigurationSha256,
            reviewBinding.Relationships.DossierSha256, reviewHash, optionsHash, registryHash);
        var binding = new PilotBinding(Policy, "UUIDv5(projectId, " + TaskIdentity + "<canonical UID>)",
            digests, reviewBinding, reviewerLabel, options);
        var records = new List<object>();

        Guid Revision(string purpose, string hash) => Uuid(options.ScheduleVersionId, Policy + "/" + purpose + "/" + hash);
        (Guid Id, Guid Rev) Mapping(string field, Guid entity, string hash, params string[] paths)
        {
            var id = Revision("record/" + field, hash);
            var rev = Revision("record-revision/" + field, hash);
            records.Add(new
            {
                recordId = id, recordRevisionId = rev, recordKind = "SyntheticFixtureMapping",
                synthetic = true, notExternalEvidence = true, mappingRevision = "A2-SOURCE-MAPPING@1.0.0",
                basis = new
                {
                    sourceEntityId = entity, sourceEntityRevisionId = Revision("source/" + field, hash),
                    sourceFieldPaths = paths, sourceFixtureId = Policy, sourceFixtureSha256 = hash,
                    sourceScheduleVersionId = options.ScheduleVersionId
                }
            });
            return (id, rev);
        }

        var projectSource = Mapping("project-anchor", options.ProjectId, optionsHash, "/options/anchor");
        Guid scopeId = Revision("finish-scope", optionsHash);
        var targetSource = Mapping("target-finish", scopeId, optionsHash, "/options/targetUid", "/options/targetFinish");
        string calendarName = plan.Calendar.Kind + "/" + plan.Calendar.Uid.ToString(CultureInfo.InvariantCulture);
        Guid calendarId = Uuid(options.ProjectId, Policy + "/calendar/" + calendarName);
        Guid calendarSourceId = Revision("calendar-source", digests.XmlSha256);
        Guid calendarSourceRevision = Revision("calendar-source-revision", digests.ConfigurationSha256);
        object calendarSource = new
        {
            recordId = calendarSourceId, recordKind = "SyntheticCalendarDefinition",
            recordRevisionId = calendarSourceRevision, ruleVersion = "SYNTH-CALENDAR-RECURRING-RULES-v1",
            sourceReference = new { path = plan.Calendar.DefinitionSource.Path, description = plan.Calendar.Kind == "C24" ? "Reviewed explicit C24 week and finite fixed-offset configuration" : "Reviewed explicit 7-day shift WorkingTimes and finite fixed-offset configuration" },
            recordScope = "Synthetic/Test", notExternalEvidence = true
        };
        records.Add(calendarSource);

        const string fixedBasis = "Explicit +08:00; UTC epoch seconds from fixed-offset arithmetic only.";
        object[] intervals;
        object definition;
        string calendarKey;
        string calendarContent;
        if (plan.Calendar.Kind.StartsWith("SHIFT_7D", StringComparison.Ordinal) && plan.Calendar.DailyShifts is { Count: > 0 } shifts)
        {
            if (shifts.Count != 2 || shifts[0] != (8 * 3600, 12 * 3600) || shifts[1] != (13 * 3600, 17 * 3600))
                throw new InvalidDataException($"Shift calendar {plan.Calendar.Kind} does not match BASELINE-CORE-A2 C7 (08:00-12:00, 13:00-17:00).");
            var ivList = new List<object>();
            for (var d = start.Date; d < end.Date; d = d.AddDays(1))
            {
                foreach (var (sSec, eSec) in shifts)
                {
                    var sDto = new DateTimeOffset(d, start.Offset).AddSeconds(sSec);
                    var eDto = new DateTimeOffset(d, start.Offset).AddSeconds(eSec);
                    ivList.Add(new
                    {
                        startLocalInclusive = sDto.ToString("O"),
                        endLocalExclusive = eDto.ToString("O"),
                        startUtcEpochSeconds = sDto.ToUnixTimeSeconds(),
                        endUtcEpochSeconds = eDto.ToUnixTimeSeconds(),
                        utcOffsetSeconds = 28800,
                        utcConversionRule = fixedBasis
                    });
                }
            }
            intervals = [.. ivList];
            definition = new { kind = "weekly", workingDays = "Monday-Sunday", sessions = new[] { "08:00-12:00", "13:00-17:00" } };
            calendarKey = "C7";
            calendarContent = JsonSerializer.Serialize(new { definition, intervals });
        }
        else if (plan.Calendar.Kind == "C24" && plan.Calendar.DailyShifts is null)
        {
            var interval = new
            {
                startLocalInclusive = plan.Calendar.CoverageStart, endLocalExclusive = plan.Calendar.CoverageEnd,
                startUtcEpochSeconds = start.ToUnixTimeSeconds(), endUtcEpochSeconds = end.ToUnixTimeSeconds(),
                utcOffsetSeconds = 28800, utcConversionRule = fixedBasis
            };
            intervals = [interval];
            definition = new { kind = "continuous", weeklyPattern = "all days, 00:00-24:00" };
            calendarKey = "C24";
            calendarContent = JsonSerializer.Serialize(new { definition, interval });
        }
        else
        {
            throw new InvalidDataException($"Unsupported calendar kind or shift configuration: {plan.Calendar.Kind}");
        }
        var calendar = new
        {
            calendarId, calendarKey, revisionId = Revision("calendar", HashText(calendarContent)),
            revisionIdentityKind = "SyntheticStableFixtureIdentity", timeZoneId = Zone,
            ruleDefinitionFromExistingCaseSpec = definition, coverageStart = plan.Calendar.CoverageStart,
            coverageEndExclusive = plan.Calendar.CoverageEnd, resolvedWorkIntervals = intervals,
            contentHash = "sha256:" + HashText(calendarContent), sourceArtifactRef = calendarSourceId,
            resolutionStatus = "RESOLVED_FOR_FINITE_SYNTHETIC_FIXED_OFFSET_RANGE_ONLY",
            calendarRuleVersion = "SYNTH-CALENDAR-RECURRING-RULES-v1",
            coverageStartUtcEpochSeconds = start.ToUnixTimeSeconds(), coverageEndExclusiveUtcEpochSeconds = end.ToUnixTimeSeconds(),
            utcOffsetProcessingBasis = fixedBasis, sourceRecordId = calendarSourceId, syntheticSourceRecord = calendarSource,
            contentHashProfile = "Synthetic pilot calendar content (auxiliary)",
            contentHashCanonicalization = "SHA-256 of UTF-8 compact camel-case definition and interval JSON emitted by the pilot."
        };

        var activities = tasks.Select(task =>
        {
            var src = Mapping("activity/" + task.DurationPath, task.TaskId, digests.XmlSha256, task.DurationPath);
            return new
            {
                task.TaskId, activityRevisionId = Revision("activity/" + task.TaskId, digests.XmlSha256), nodeKind = "CpmActivity",
                originalDuration = new
                {
                    value = task.DurationSeconds.ToString(CultureInfo.InvariantCulture), unit = "Second",
                    projectMinutesPerWorkingDay = 1440, sourceFieldPath = task.DurationPath,
                    sourceRecordId = src.Id, sourceRevisionId = src.Rev, sourcePrecision = "ExactSecondsFromReviewedMSPDIDuration"
                },
                calculationDurationSeconds = task.DurationSeconds, calendarId,
                sourceRecordId = src.Id, sourceRevisionId = src.Rev
            };
        }).ToArray();

        var relationships = plan.Relations.Select(link =>
        {
            string key = FormattableString.Invariant($"FS0/{link.PredecessorUid}/{link.SuccessorUid}");
            var id = Uuid(options.ProjectId, Policy + "/" + key);
            string lagPath = link.SourcePath + "/LinkLag";
            var src = Mapping(key, id, digests.XmlSha256, link.SourcePath, lagPath);
            return new
            {
                relationId = id, revisionId = Revision(key, digests.XmlSha256),
                predecessorTaskId = taskByUid[link.PredecessorUid].TaskId, successorTaskId = taskByUid[link.SuccessorUid].TaskId,
                kind = "FS", lagSeconds = 0, lagCalendarId = calendarId, scope = "CpmLogic", sourceArtifactRef = src.Id,
                originalLag = new
                {
                    value = "0", unit = "Second", conversionBasis = new
                    {
                        secondsPerUnitNumerator = 1, secondsPerUnitDenominator = 1, calculation = "Explicit MSPDI zero; endpoint identity."
                    },
                    sourceFieldPath = lagPath, sourcePrecision = "ExactZeroFromReviewedMSPDILinkLag",
                    sourceRecordId = src.Id, sourceRevisionId = src.Rev
                },
                sourceRecordId = src.Id, sourceRevisionId = src.Rev
            };
        }).ToArray();

        var request = new
        {
            requestSchemaVersion = Schema, options.ProjectId, options.ScheduleVersionId,
            sourceVersionKind = "SyntheticV0", sourceContentHash = "sha256:" + digests.XmlSha256,
            purpose = "Baseline", rulesVersion = "CORE-M0-01-A2-RULES@1.0.0",
            supportProfileId = "BASELINE-CORE-A2", supportProfileVersion = "1.0.0",
            hashProfileId = "CORE-CANONICAL", hashProfileVersion = "1.1.0",
            projectTimeZoneId = Zone, timeZoneRulesVersion = (string?)null,
            instantQuantum = "Int64Seconds", durationQuantum = "Int64Seconds", lagQuantum = "Int64Seconds",
            projectEarliestStart = Instant(options.Anchor, anchor, projectSource),
            calendarCoverageStart = plan.Calendar.CoverageStart, calendarCoverageEndExclusive = plan.Calendar.CoverageEnd,
            dataDate = (string?)null, calendars = new[] { calendar }, activities, relationships,
            constraints = Array.Empty<object>(), actuals = Array.Empty<object>(), remainingWorkRecords = Array.Empty<object>(),
            excludedInputs = Array.Empty<object>(), scheduleVersionIdentityKind = "ExplicitSyntheticPilotIdentity",
            timeBasis = "BaselineNetwork",
            timeZoneResolution = new
            {
                requestedZoneId = Zone, resolutionBasis = fixedBasis,
                timeZoneRulesVersion = (string?)null, zoneRuleBlocker = "TZDB and DST are outside this synthetic profile."
            },
            constraintAuthority = "Explicit project anchor. Source Start and Finish remain observations. No activity constraints.",
            analysisTargets = new[]
            {
                new
                {
                    scopeId, targetTaskId = targetTask.TaskId, endpoint = "Finish",
                    targetDate = Instant(options.TargetFinish, target, targetSource), anchorBasis = "ExplicitTargetDate",
                    targetSource = "Internal", targetSourceRef = new
                    {
                        recordId = targetSource.Id, revisionId = targetSource.Rev, sourceFieldPath = "/options/targetFinish"
                    }
                }
            },
            syntheticSourceRecords = records
        };
        return new(binding, tasks, plan.Relations, JsonSerializer.Serialize(request, JsonOptions));
    }

    private static object Instant(string text, DateTimeOffset instant, (Guid Id, Guid Rev) source) => new
    {
        localDateTime = text, originalOffset = Offset, utcEpochSeconds = instant.ToUnixTimeSeconds(),
        sourcePrecision = "ExplicitWholeSecond", sourceRecordId = source.Id, sourceRevisionId = source.Rev
    };

    private static DateTimeOffset ParseFixed(string value) =>
        value.Length == 25 && value.EndsWith(Offset, StringComparison.Ordinal) &&
        DateTimeOffset.TryParseExact(value, "yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var result) ? result :
            throw new InvalidDataException("Expected explicit fixed +08:00 instants at whole-second precision.");

    public static string HashText(string text) => Hash(Encoding.UTF8.GetBytes(text));
    public static string Hash(ReadOnlySpan<byte> data) => Convert.ToHexStringLower(SHA256.HashData(data));

    private static Guid Uuid(Guid namespaceId, string name)
    {
        byte[] material = [.. namespaceId.ToByteArray(bigEndian: true), .. Encoding.UTF8.GetBytes(name)];
        byte[] digest = SHA1.HashData(material);
        digest[6] = (byte)((digest[6] & 0x0f) | 0x50);
        digest[8] = (byte)((digest[8] & 0x3f) | 0x80);
        return new Guid(digest.AsSpan(0, 16), bigEndian: true);
    }
}
