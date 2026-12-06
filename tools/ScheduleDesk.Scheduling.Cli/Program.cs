using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ScheduleDesk.Scheduling;

if (args.Length > 0 && args[0] == "--milestone-report")
{
    if (args.Length != 4 || args[2] != "--options")
    {
        Console.Error.WriteLine("Usage: --milestone-report <F1 canonical input.json> --options <report options.json>");
        return 64;
    }
    try
    {
        var options = MilestoneReportOptions.FromJson(File.ReadAllText(args[3]));
        var report = MilestoneRiskReport.Analyze(File.ReadAllText(args[1]),options);
        Console.WriteLine(JsonSerializer.Serialize(report));
        return report.Status switch { "Computed" => 0, "Rejected" => 3, _ => 2 };
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
    {
        Console.Error.WriteLine("I/O failure: "+ex.Message);
        return 4;
    }
    catch (Exception ex) when (ex is JsonException or ArgumentException or OverflowException or InvalidDataException)
    {
        Console.WriteLine(JsonSerializer.Serialize(new { Status = "Rejected", Diagnostic = "P2C_INPUT", Detail = ex.Message, Milestones = Array.Empty<object>() }));
        return 3;
    }
}

if (args.Length == 6 && args[0] == "--a2-fixture" && args[2] == "--registry" && args[4] == "--output")
{
    try
    {
        var fixture = JsonNode.Parse(File.ReadAllText(args[1]))!.AsObject();
        var registry = JsonNode.Parse(File.ReadAllText(args[3]))!.AsObject();
        var calculated = new A2ScheduleCalculationEngine().Calculate(fixture["request"]!.AsObject(), registry);
        var output = new JsonObject { ["engineVersion"] = "ScheduleDesk.Scheduling.A2@1.0.0", ["inputHash"] = calculated.InputHash,
            ["coreOutputHash"] = calculated.CoreOutputHash, ["result"] = calculated.Result };
        var path = Path.GetFullPath(args[5]); Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, output.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
        Console.WriteLine($"Status={calculated.Result["calculationStatus"]} InputHash={calculated.InputHash} CoreOutputHash={calculated.CoreOutputHash}");
        return calculated.Result["calculationStatus"]!.GetValue<string>() == "Computed" ? 0 : 2;
    }
    catch (CalculationInputException e) { Console.Error.WriteLine($"INPUT REJECTED: {e.Message}"); return 3; }
    catch (IOException e) { Console.Error.WriteLine($"I/O FAILURE: {e.Message}"); return 4; }
    catch (Exception e) { Console.Error.WriteLine($"ENGINE FAILURE: {e.GetType().Name}: {e.Message}"); return 1; }
}

if (args.Length != 4 || args[0] is not ("--fixture" or "--request") || args[2] != "--output")
{
    Console.Error.WriteLine("Usage: --fixture <fixture.json> --output <actual.json> OR --request <request.json> --output <actual.json> OR --a2-fixture <fixture.json> --registry <registry.json> --output <actual.json>");
    return 64;
}
try
{
    string input = File.ReadAllText(args[1]);
    var request = args[0] == "--fixture" ? ScheduleCalculationRequest.FromFixtureJson(input) : ScheduleCalculationRequest.FromRequestJson(input);
    var calculated = new ScheduleCalculationEngine().Calculate(request);
    var output = new JsonObject
    {
        ["engineVersion"] = calculated.EngineVersion,
        ["inputHash"] = calculated.InputHash,
        ["coreOutputHash"] = calculated.CoreOutputHash,
        ["result"] = calculated.Result
    };
    var path = Path.GetFullPath(args[3]);
    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    File.WriteAllText(path, output.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
    Console.WriteLine($"Status={calculated.Result["calculationStatus"]} InputHash={calculated.InputHash} CoreOutputHash={calculated.CoreOutputHash}");
    return calculated.Result["calculationStatus"]!.GetValue<string>() == "Computed" ? 0 : 2;
}
catch (Exception e) when (e is CalculationInputException or JsonException)
{
    Console.Error.WriteLine($"INPUT REJECTED: {e.Message}");
    return 3;
}
catch (Exception e) when (e is IOException or UnauthorizedAccessException)
{
    Console.Error.WriteLine($"I/O FAILURE: {e.Message}");
    return 4;
}
catch (Exception e)
{
    Console.Error.WriteLine($"ENGINE FAILURE: {e.GetType().Name}: {e.Message}");
    return 1;
}
