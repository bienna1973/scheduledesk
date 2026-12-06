using System.Security.Cryptography;
using System.Text.Json;
using System.Xml.Linq;

namespace ScheduleDesk.Application.Mspdi;

public sealed record MspdiPlanBinding(MspdiFs0Binding Relationships, string PriorReviewPolicyVersion,
    string MappingRulesVersion, string PlanPolicyVersion, string ConfigurationSha256);
public sealed record MspdiPlanDecision(string DecisionKey, string Mapping, MspdiPlanLocation Source);
public sealed record MspdiPlanReview(MspdiPlanBinding Binding, string ReviewerLabel,
    IReadOnlyList<MspdiReviewDecision> Decisions, bool Executable, bool Production);
public sealed record MspdiPlanReport(MspdiPlanBinding Binding, string ReviewChallenge, bool PlanPreviewReady,
    bool Executable, bool Production, bool ScheduleImportReady, string? ReviewerLabel,
    IReadOnlyList<MspdiPlanIssue> Issues, IReadOnlyList<string> ReviewErrors,
    IReadOnlyList<MspdiPlanDecision> ReviewCandidates, MspdiPlanProjection? Plan);

public sealed class MspdiPlanPreview
{
    private const string PolicyVersion = "MSPDI-C24-PLAN-PREVIEW-1";
    private const string PlantPolicyVersion = "MSPDI-SYNTHETIC-PLANT-SHIFT-PREVIEW-1";
    private readonly MspdiFs0Preview relationships;
    private readonly IReadOnlyList<MspdiFs0Candidate> relationshipCandidates;
    private readonly IReadOnlyList<MspdiPlanIssue> issues;
    private readonly MspdiPlanProjection? projection;
    private readonly IReadOnlyList<MspdiPlanDecision> decisions;
    public MspdiPlanBinding Binding { get; }
    public string ReviewChallenge { get; }
    public MspdiPlanProjection? ReadOnlyPreview => projection;

    private MspdiPlanPreview(MspdiPreflightResult source, XElement? root,
        MspdiPlanConfiguration configuration, string configurationSha256, CancellationToken cancellationToken, bool allowShiftCalendar = false)
    {
        relationships = new(source, root, cancellationToken, allowShiftCalendar);
        Binding = new(relationships.Binding, MspdiReviewGate.PolicyVersion, MspdiDecisionDossierWriter.RuleVersion,
            allowShiftCalendar ? PlantPolicyVersion : PolicyVersion, configurationSha256);
        ReviewChallenge = Hash(JsonSerializer.SerializeToUtf8Bytes(Binding, MspdiReviewGate.JsonOptions));

        var issuesFound = new List<MspdiPlanIssue>();
        var plan = root is null ? null : new MspdiPlanSource(configuration, issuesFound, allowShiftCalendar).Read(root, cancellationToken);
        var relationReport = relationships.Evaluate(null);
        relationshipCandidates = relationReport.ReviewCandidates;
        foreach (var finding in relationReport.Findings)
            issuesFound.Add(new("RelationshipGate", new(finding.SourcePath, finding.Line, finding.Column), finding.Reason));
        if (plan is not null && issuesFound.Count == 0)
            CheckRecordedRelationshipOrder(plan, relationshipCandidates, issuesFound, cancellationToken);

        issues = issuesFound;
        projection = issues.Count == 0 ? plan : null;
        decisions = projection is null ? [] : DescribeDecisions(projection, relationshipCandidates);
    }

    public static async Task<MspdiPlanPreview> OpenAsync(string xmlPath, byte[] configurationBytes,
        CancellationToken cancellationToken = default, MspdiPreflightOptions? limits = null, bool allowShiftCalendar = false)
    {
        // The same configuration snapshot is decoded and hashed before opening the XML.
        if (configurationBytes.Length > 4096)
            throw new JsonException("Plan configuration exceeds 4096 bytes.");
        var configurationSnapshot = configurationBytes.ToArray();
        var configuration = JsonSerializer.Deserialize<MspdiPlanConfiguration>(
            configurationSnapshot, MspdiReviewGate.JsonOptions) ?? throw new JsonException("Expected a configuration object.");
        string configurationSha256 = Hash(configurationSnapshot);
        XElement? root = null;
        var source = await new MspdiXmlPreflightReader(limits).ReadAsync(
            xmlPath, parsed => root = parsed, cancellationToken);
        return new(source, root, configuration, configurationSha256, cancellationToken, allowShiftCalendar);
    }

    public MspdiPlanReport Evaluate(MspdiPlanReview? review, ReadOnlyMemory<byte>? suppliedDossier = null)
    {
        var errors = new List<string>();
        if (suppliedDossier is { } supplied && !supplied.Span.SequenceEqual(relationships.AuthoritativeDossier.Span))
            errors.Add("Dossier bytes differ from the authoritative regeneration.");
        var statuses = new Dictionary<string, string>(StringComparer.Ordinal);
        if (review is null)
            errors.Add("Explicit review of the complete decision set is required.");
        else
            CheckReview(review, statuses, errors);

        MspdiPlanProjection? plan = null;
        if (projection is not null && errors.Count == 0 && review is not null)
        {
            var relationshipReview = new MspdiFs0Review(relationships.Binding, review.ReviewerLabel,
                relationshipCandidates.Select(x => new MspdiReviewDecision(x.DecisionKey, statuses[x.DecisionKey])).ToArray(),
                review.Executable, review.Production);
            var result = relationships.Evaluate(relationshipReview);
            errors.AddRange(result.ReviewErrors);
            if (result.RelationshipPreviewReady)
                plan = projection with { Relations = result.Relations };
        }

        return new(Binding, ReviewChallenge, plan is not null, false, false, false, review?.ReviewerLabel,
            issues, errors, review is null ? decisions : [], plan);
    }

    public MspdiPlanReview? Record(string challenge, string status, string reviewerLabel, IReadOnlyList<string> keys)
    {
        if (projection is null || challenge != ReviewChallenge || status is not ("Confirm" or "Reject") ||
            string.IsNullOrWhiteSpace(reviewerLabel) || keys.Count != decisions.Count ||
            !decisions.Select(x => x.DecisionKey).ToHashSet(StringComparer.Ordinal).SetEquals(keys))
            return null;

        return new(Binding, reviewerLabel, decisions.Select(x => new MspdiReviewDecision(x.DecisionKey, status)).ToArray(),
            false, false);
    }

    private void CheckReview(MspdiPlanReview review, Dictionary<string, string> statuses, List<string> errors)
    {
        if (review.Binding != Binding)
            errors.Add("Review binding differs from the current source, dossier, policies or configuration.");
        if (review.Executable || review.Production || string.IsNullOrWhiteSpace(review.ReviewerLabel))
            errors.Add("Expected a non-executable, non-production review with a reviewer label.");

        var keys = decisions.Select(x => x.DecisionKey).ToHashSet(StringComparer.Ordinal);
        foreach (var decision in review.Decisions)
        {
            if (decision is null || string.IsNullOrEmpty(decision.DecisionKey))
            {
                errors.Add("Invalid decision key.");
                continue;
            }

            if (!statuses.TryAdd(decision.DecisionKey, decision.Status))
                errors.Add("Duplicate decision key: " + decision.DecisionKey);
            if (!keys.Contains(decision.DecisionKey))
                errors.Add("Unknown decision key: " + decision.DecisionKey);
            if (decision.Status != "Confirm")
                errors.Add($"Decision must be Confirm (found {decision.Status}): {decision.DecisionKey}");
        }
        foreach (var decision in decisions.Where(x => !statuses.ContainsKey(x.DecisionKey)))
            errors.Add("Missing decision key: " + decision.DecisionKey);
    }

    private static IReadOnlyList<MspdiPlanDecision> DescribeDecisions(MspdiPlanProjection plan,
        IReadOnlyList<MspdiFs0Candidate> links)
    {
        var result = new List<MspdiPlanDecision>();
        Add("SourceProjectName", plan.NameSource);
        Add("SourceSaveVersion", plan.SaveVersionSource);
        Add(plan.Calendar.DailyShifts is { Count: > 0 }
            ? "ExplicitShiftCalendarAndFiniteFixedOffsetCoverage"
            : "ExplicitC24AndFiniteFixedOffsetCoverage", plan.Calendar.DefinitionSource);
        Add("ProjectCalendarReference", plan.Calendar.ProjectReferenceSource);
        foreach (var task in plan.Activities)
        {
            Add("LocalLeafSourceUid", task.UidSource);
            Add("SourceActivityName", task.NameSource);
            Add("ActivityCalendarReference", task.CalendarSource);
            Add("ExactDurationSeconds", task.DurationSource);
            Add("RecordedStart", task.RecordedStart.Source);
            Add("RecordedFinish", task.RecordedFinish.Source);
        }

        result.AddRange(links.Select(x => new MspdiPlanDecision(x.DecisionKey, "LocalFSZeroLag",
            new(x.SourcePath, x.Line, x.Column))));
        return result;

        void Add(string mapping, MspdiPlanLocation location) =>
            result.Add(new($"{mapping}@{location.Path}", mapping, location));
    }

    private static void CheckRecordedRelationshipOrder(MspdiPlanProjection plan,
        IReadOnlyList<MspdiFs0Candidate> links, List<MspdiPlanIssue> issues, CancellationToken cancellationToken)
    {
        var byUid = plan.Activities.ToDictionary(x => x.SourceUid);
        foreach (var link in links)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var predecessor = byUid[link.PredecessorUid];
            var successor = byUid[link.SuccessorUid];
            if (string.CompareOrdinal(predecessor.RecordedFinish.Utc, successor.RecordedStart.Utc) > 0)
                issues.Add(new("RecordedRelationshipOrder", new(link.SourcePath, link.Line, link.Column),
                    "The source predecessor finish follows the recorded successor start."));
        }
    }

    private static string Hash(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
}
