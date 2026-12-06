using System.Security.Cryptography;
using System.Text.Json;

namespace ScheduleDesk.Application.Mspdi;

public sealed record MspdiReviewBinding(string SourceSha256, string DossierSha256,
    string SchemaVersion, string GeneratorVersion, string RuleVersion, string GateVersion);
public sealed record MspdiReviewDecision(string DecisionKey, string Status);
public sealed record MspdiReviewRecord(MspdiReviewBinding Binding, string ReviewerLabel,
    IReadOnlyList<MspdiReviewDecision> Decisions);
public sealed record MspdiReviewFinding(string DecisionKey, string RuleId, string Outcome, string Reason);
public sealed record MspdiReviewReport(MspdiReviewBinding Binding, bool ReadyForReadOnlyPreview,
    bool Executable, bool Production, string? ReviewerLabel, IReadOnlyList<string> Errors,
    IReadOnlyList<MspdiReviewFinding> Findings);

public sealed class MspdiReviewGate
{
    internal const string PolicyVersion = "MSPDI-READONLY-REVIEW-1";

    public static JsonSerializerOptions JsonOptions => new(JsonSerializerDefaults.General)
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        WriteIndented = true,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
    };

    private readonly MspdiDecisionDossier dossier;
    public ReadOnlyMemory<byte> AuthoritativeDossier { get; }
    public MspdiReviewBinding Binding { get; }

    private MspdiReviewGate(byte[] bytes)
    {
        AuthoritativeDossier = bytes;
        dossier = JsonSerializer.Deserialize<MspdiDecisionDossier>(bytes, JsonOptions)!;
        Binding = new(dossier.SourceSha256, Convert.ToHexStringLower(SHA256.HashData(bytes)),
            dossier.SchemaVersion, dossier.GeneratorVersion, dossier.RuleVersion, PolicyVersion);
    }

    public static async Task<MspdiReviewGate> OpenAsync(string xmlPath, CancellationToken cancellationToken = default)
    {
        var source = await new MspdiXmlPreflightReader().ReadAsync(xmlPath, cancellationToken);
        source.PrecomputeMappingAnalysis(cancellationToken);
        return new(MspdiDecisionDossierWriter.CreateJson(source, cancellationToken));
    }

    public MspdiReviewReport Evaluate(MspdiReviewRecord? review, ReadOnlyMemory<byte>? suppliedDossier = null)
    {
        var errors = new List<string>();
        if (suppliedDossier is { } supplied && !supplied.Span.SequenceEqual(AuthoritativeDossier.Span))
            errors.Add("Dossier bytes differ from the authoritative regeneration.");
        var findings = EvaluateDecisions(dossier.Decisions, review, Binding, errors);
        if (dossier.OverallGate.Status == MspdiOverallGateStatus.Blocked)
            errors.Add("Authoritative source or mapping gate is blocked.");
        return new(Binding, errors.Count == 0 && findings.All(x => x.Outcome is "Informational" or "Confirmed"),
            false, false, review?.ReviewerLabel, errors, findings);
    }

    internal static IReadOnlyList<MspdiReviewFinding> EvaluateDecisions(
        IReadOnlyList<MspdiDecisionRecord> decisions, MspdiReviewRecord? review,
        MspdiReviewBinding binding, List<string> errors)
    {
        var keys = decisions.Select(x => x.DecisionKey).ToHashSet(StringComparer.Ordinal);
        if (keys.Count != decisions.Count)
            errors.Add("Authoritative decision keys are ambiguous.");
        var statuses = new Dictionary<string, string>(StringComparer.Ordinal);
        if (review is not null)
        {
            if (review.Binding != binding)
                errors.Add("Review binding differs from the authoritative source, dossier or versions.");
            if (string.IsNullOrWhiteSpace(review.ReviewerLabel))
                errors.Add("A reviewer identity label is required.");
            foreach (var entry in review.Decisions)
            {
                if (entry is null || string.IsNullOrEmpty(entry.DecisionKey))
                {
                    errors.Add("Invalid review decision key.");
                    continue;
                }
                if (!statuses.TryAdd(entry.DecisionKey, entry.Status))
                    errors.Add("Duplicate decision key: " + entry.DecisionKey);
                if (!keys.Contains(entry.DecisionKey))
                    errors.Add("Unknown decision key: " + entry.DecisionKey);
                if (entry.Status is not ("Confirm" or "Reject" or "Unreviewed"))
                    errors.Add("Unknown review status for: " + entry.DecisionKey);
            }
            foreach (var decision in decisions.Where(x => !statuses.ContainsKey(x.DecisionKey)))
                errors.Add("Missing decision key: " + decision.DecisionKey);
        }

        return decisions.Select(decision => Classify(decision,
            errors.Count == 0 ? statuses.GetValueOrDefault(decision.DecisionKey) : null)).ToArray();
    }

    private static MspdiReviewFinding Classify(MspdiDecisionRecord decision, string? status)
    {
        // The allowlist covers viewing the captured source, with no scheduling semantics.
        bool preview = decision is { SourceStatus: "Mapping", MappingStatus: "CandidateOnly",
            RuleId: "MAP-SOURCE-PREVIEW", FieldPath: "/Project", SourceTaskUid: null };
        bool informational = decision is { SourceStatus: "Source", MappingStatus: "Informational",
            RuleId: "MSPDI-A2-MAPPING-NOT-AUTHORIZED" };
        string outcome = (preview, informational, status) switch
        {
            (_, _, "Reject") => "Rejected",
            (true, _, "Confirm") => "Confirmed",
            (true, _, _) => "ReviewRequired",
            (_, true, "Confirm") => "Unsupported",
            (_, true, _) => "Informational",
            _ => "Unsupported"
        };
        return new(decision.DecisionKey, decision.RuleId, outcome, decision.Reason);
    }
}
