using System.Text.Json;
using ScheduleDesk.Application.Mspdi;

internal static class MspdiReviewGateChecks
{
    public static int Run()
    {
        var binding = new MspdiReviewBinding("source", "dossier", "1", "generator", "rules", "gate");
        var candidate = new MspdiDecisionRecord("key", "MAP-SOURCE-PREVIEW", null, "/Project", null,
            "Mapping", "CandidateOnly", "Source visible", "Review", "Unreviewed");
        var information = candidate with
        {
            RuleId = "MSPDI-A2-MAPPING-NOT-AUTHORIZED", SourceStatus = "Source", MappingStatus = "Informational"
        };
        MspdiReviewRecord Record(string status) => new(binding, "Synthetic operator", [new("key", status)]);

        Check([], null, null);
        Check([information], null, "Informational");
        Check([candidate], null, "ReviewRequired");
        Check([candidate], Record("Confirm"), "Confirmed");
        Check([candidate], Record("Reject"), "Rejected");
        Check([candidate with { RuleId = "MAP-FS-CANDIDATE" }], Record("Confirm"), "Unsupported");
        Check([candidate with { MappingStatus = "MappingBlocked" }], Record("Confirm"), "Unsupported");
        Check([candidate with { MappingStatus = "MappingNeedsDecision" }], Record("Confirm"), "Unsupported");
        Console.WriteLine("PASS: eight synthetic review policy cases.");
        return 0;

        void Check(MspdiDecisionRecord[] entries, MspdiReviewRecord? review, string? expected)
        {
            var errors = new List<string>();
            var result = MspdiReviewGate.EvaluateDecisions(entries, review, binding, errors);
            if (errors.Count != 0 || result.SingleOrDefault()?.Outcome != expected)
                throw new InvalidOperationException("Unexpected decision outcome: " + expected);
        }
    }
}
