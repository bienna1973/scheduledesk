using System.Text.Json;
using ScheduleDesk.Application.Mspdi;

internal static class Fs0Commands
{
    public static async Task<int> RunAsync(string[] args, Func<string, byte[]> readBounded)
    {
        string command = args[0];
        if ((command == "preview-inspect" && args.Length != 2) ||
            (command == "preview-check" && args.Length is not (3 or 4)) ||
            (command == "preview-record" && args.Length < 6))
        {
            Console.Error.WriteLine("Usage: preview-inspect <xml> | preview-check <xml> <review.json> [original-dossier.json] | preview-record <xml> <dossier-sha256> <Confirm|Reject> <reviewer-label> <key> [<key> ...]");
            return 64;
        }

        try
        {
            var preview = await MspdiFs0Preview.OpenAsync(args[1]);
            var options = MspdiReviewGate.JsonOptions;
            if (command == "preview-record")
            {
                var report = preview.Evaluate(null);
                var keys = args.Skip(5).ToArray();
                var expected = report.ReviewCandidates.Select(x => x.DecisionKey).ToHashSet(StringComparer.Ordinal);
                if (report.Findings.Count > 0 || args[2] != preview.Binding.DossierSha256 ||
                    args[3] is not ("Confirm" or "Reject") || string.IsNullOrWhiteSpace(args[4]) ||
                    keys.Length != expected.Count || !expected.SetEquals(keys))
                {
                    Console.Error.WriteLine("Review submission rejected: expected the current dossier digest, reviewer label, disposition, and the complete exact relationship keys.");
                    return 3;
                }

                var decisions = report.ReviewCandidates.Select(x => new MspdiReviewDecision(x.DecisionKey, args[3])).ToArray();
                var record = new MspdiFs0Review(preview.Binding, args[4], decisions, false, false);
                Console.WriteLine(JsonSerializer.Serialize(record, options));
                return 0;
            }

            MspdiFs0Review? review = null;
            ReadOnlyMemory<byte>? suppliedDossier = null;
            if (command == "preview-check")
            {
                review = JsonSerializer.Deserialize<MspdiFs0Review>(readBounded(args[2]), options)
                    ?? throw new JsonException("Expected an FS+0 review object.");
                if (args.Length == 4)
                    suppliedDossier = readBounded(args[3]);
            }

            var result = preview.Evaluate(review, suppliedDossier);
            Console.WriteLine(JsonSerializer.Serialize(result, options));
            return result.RelationshipPreviewReady ? 0 : 2;
        }
        catch (Exception e) when (e is JsonException or MspdiPreflightException or IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine("Input rejected: " + e.Message);
            return 3;
        }
    }
}
