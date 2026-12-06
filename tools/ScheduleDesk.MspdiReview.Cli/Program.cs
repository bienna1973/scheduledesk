using System.Text.Json;
using ScheduleDesk.Application.Mspdi;

if (args.Length > 0 && args[0] == "native-preflight")
    return NativeProjectPreflight.Run(args);

if (args.Length > 0 && args[0] is "plan-inspect" or "plan-record" or "plan-check")
    return await PlanCommands.RunAsync(args, ReadBounded);

if (args.Length > 0 && args[0] is "preview-inspect" or "preview-record" or "preview-check")
    return await Fs0Commands.RunAsync(args, ReadBounded);

if (args.Length < 2 || args[0] is not ("inspect" or "check" or "record" or "dossier") ||
    ((args[0] is "inspect" or "dossier") && args.Length != 2) ||
    (args[0] == "check" && args.Length is not (3 or 4)) ||
    (args[0] == "record" && args.Length != 6))
{
    Console.Error.WriteLine("Usage: inspect <xml> | dossier <xml> | check <xml> <review.json> [original-dossier.json] | record <xml> <dossier-sha256> <key> <Confirm|Reject> <reviewer-label>");
    return 64;
}

try
{
    var gate = await MspdiReviewGate.OpenAsync(args[1]);
    var options = MspdiReviewGate.JsonOptions;
    if (args[0] == "dossier")
    {
        await Console.OpenStandardOutput().WriteAsync(gate.AuthoritativeDossier);
        return 0;
    }
    if (args[0] == "record")
    {
        var report = gate.Evaluate(null);
        if (args[2] != report.Binding.DossierSha256 || string.IsNullOrWhiteSpace(args[5]) ||
            args[4] is not ("Confirm" or "Reject") ||
            !report.Findings.Any(x => x.DecisionKey == args[3] && (args[4] == "Reject" || x.Outcome == "ReviewRequired")))
        {
            Console.Error.WriteLine("Review submission rejected: digest, decision key, disposition or reviewer label is invalid.");
            return 3;
        }
        var decisions = report.Findings.Select(x => new MspdiReviewDecision(
            x.DecisionKey, x.DecisionKey == args[3] ? args[4] : "Unreviewed")).ToArray();
        Console.WriteLine(JsonSerializer.Serialize(new MspdiReviewRecord(report.Binding, args[5], decisions), options));
        return 0;
    }

    MspdiReviewRecord? review = null;
    ReadOnlyMemory<byte>? supplied = null;
    if (args[0] == "check")
    {
        review = JsonSerializer.Deserialize<MspdiReviewRecord>(ReadBounded(args[2]), options)
            ?? throw new JsonException("Expected a review object.");
        if (args.Length == 4)
            supplied = ReadBounded(args[3]);
    }
    var result = gate.Evaluate(review, supplied);
    Console.WriteLine(JsonSerializer.Serialize(result, options));
    return result.ReadyForReadOnlyPreview ? 0 : 2;
}
catch (Exception e) when (e is JsonException or MspdiPreflightException or IOException or UnauthorizedAccessException)
{
    Console.Error.WriteLine("Input rejected: " + e.Message);
    return 3;
}

static byte[] ReadBounded(string path)
{
    const int limit = 64 * 1024 * 1024;
    using var file = File.OpenRead(path);
    if (file.Length > limit)
        throw new IOException("JSON input exceeds the limit.");
    var bytes = new byte[(int)file.Length];
    file.ReadExactly(bytes);
    return bytes;
}
