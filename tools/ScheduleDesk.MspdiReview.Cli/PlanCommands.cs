using System.Text.Json;
using ScheduleDesk.Application.Mspdi;

internal static class PlanCommands
{
    public static async Task<int> RunAsync(string[] args, Func<string, byte[]> readBounded)
    {
        string command = args[0];
        if ((command == "plan-inspect" && args.Length != 3) ||
            (command == "plan-check" && args.Length is not (4 or 5)) ||
            (command == "plan-record" && args.Length < 7))
        {
            Console.Error.WriteLine("Usage: plan-inspect <xml> <config.json> | plan-record <xml> <config.json> <review-challenge> <Confirm|Reject> <reviewer-label> <key> [<key> ...] | plan-check <xml> <config.json> <review.json> [original-dossier.json]");
            return 64;
        }

        try
        {
            var preview = await MspdiPlanPreview.OpenAsync(args[1], readBounded(args[2]));
            var options = MspdiReviewGate.JsonOptions;
            if (command == "plan-record")
            {
                var record = preview.Record(args[3], args[4], args[5], args[6..]);
                if (record is null)
                {
                    Console.Error.WriteLine("Review submission rejected: expected an eligible plan, current review challenge, complete exact decision keys, disposition and reviewer label.");
                    return 3;
                }

                Console.WriteLine(JsonSerializer.Serialize(record, options));
                return 0;
            }

            MspdiPlanReview? review = null;
            ReadOnlyMemory<byte>? suppliedDossier = null;
            if (command == "plan-check")
            {
                review = JsonSerializer.Deserialize<MspdiPlanReview>(readBounded(args[3]), options)
                    ?? throw new JsonException("Expected a plan review object.");
                if (args.Length == 5)
                    suppliedDossier = readBounded(args[4]);
            }

            var report = preview.Evaluate(review, suppliedDossier);
            Console.WriteLine(JsonSerializer.Serialize(report, options));
            return report.PlanPreviewReady ? 0 : 2;
        }
        catch (Exception e) when (e is JsonException or MspdiPreflightException or IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine("Input rejected: " + e.Message);
            return 3;
        }
    }
}
