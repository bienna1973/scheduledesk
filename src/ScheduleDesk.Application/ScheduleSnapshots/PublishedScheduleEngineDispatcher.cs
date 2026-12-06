using System.Text.Json;
using System.Text.Json.Nodes;
using ScheduleDesk.Scheduling;

namespace ScheduleDesk.Application.ScheduleSnapshots;

public sealed record EngineDispatchResult(
    string Outcome,
    string RequestSchemaVersion,
    string? EngineVersion,
    string? ResultSchemaVersion,
    string? InputHash,
    string? CoreOutputHash,
    string? ResultJson,
    string? RejectionMessage);

/// <summary>Routes immutable Request JSON to the already published A1/A2 engines. It contains no scheduling algorithm.</summary>
public sealed class PublishedScheduleEngineDispatcher
{
    public EngineDispatchResult Calculate(string requestJson, string? a2HashRegistryJson = null)
    {
        string requestSchema = "Unknown";
        try
        {
            JsonObject request;
            try
            {
                request = JsonNode.Parse(requestJson)?.AsObject()
                    ?? throw new CalculationInputException("Request root must be an object.");
            }
            catch (JsonException ex)
            {
                throw new CalculationInputException($"Request JSON is invalid: {ex.Message}");
            }

            requestSchema = request["requestSchemaVersion"] is JsonValue schemaNode && schemaNode.TryGetValue<string>(out var schemaText) && !string.IsNullOrWhiteSpace(schemaText)
                ? schemaText : throw new CalculationInputException("Request schema version must be a non-empty string.");

            if (requestSchema == "ScheduleCalculationRequest-1.0.0")
            {
                var actual = new ScheduleCalculationEngine().Calculate(ScheduleCalculationRequest.FromRequestJson(requestJson));
                var result = actual.Result;
                return new(Text(result["calculationStatus"]), requestSchema, actual.EngineVersion, Text(result["resultSchemaVersion"]),
                    actual.InputHash, actual.CoreOutputHash, result.ToJsonString(), null);
            }

            if (requestSchema == "ScheduleCalculationRequest@1.1.0")
            {
                if (string.IsNullOrWhiteSpace(a2HashRegistryJson))
                    throw new InvalidOperationException("The published A2 hash registry was not configured.");
                JsonObject registry;
                try
                {
                    registry = JsonNode.Parse(a2HashRegistryJson)?.AsObject()
                        ?? throw new InvalidDataException("A2 hash registry root must be an object.");
                }
                catch (JsonException ex)
                {
                    throw new InvalidDataException("A2 hash registry JSON is invalid.", ex);
                }
                var actual = new A2ScheduleCalculationEngine().Calculate(request, registry);
                return new(Text(actual.Result["calculationStatus"]), requestSchema, "ScheduleDesk.Scheduling.A2@1.1.0", Text(actual.Result["resultSchemaVersion"]),
                    actual.InputHash, actual.CoreOutputHash, actual.Result.ToJsonString(), null);
            }

            throw new CalculationInputException($"No published calculation engine is registered for Request schema {requestSchema}.");
        }
        catch (CalculationInputException ex)
        {
            return new("InputRejected", requestSchema, null, null, null, null, null, ex.Message);
        }
    }

    private static string Text(JsonNode? value) => value?.GetValue<string>()
        ?? throw new InvalidDataException("Engine Result is missing a required string field.");
}

public sealed class FileCalculationEngineRegistryProvider(string repositoryRoot) : ICalculationEngineRegistryProvider
{
    private readonly string root = Path.GetFullPath(repositoryRoot);

    public string? ReadRegistryJson(string requestSchemaVersion)
    {
        if (requestSchemaVersion == "ScheduleCalculationRequest-1.0.0") return null;
        if (requestSchemaVersion != "ScheduleCalculationRequest@1.1.0") return null;
        string[] candidates =
        [
            Path.Combine(root, "docs", "contracts", "a2-1.1.0", "CORE-CANONICAL-1.1.0-REGISTRY.json"),
            Path.Combine(root, "contracts", "CORE-CANONICAL-1.1.0-REGISTRY.json")
        ];
        string path = candidates.FirstOrDefault(File.Exists)
            ?? throw new FileNotFoundException("Published A2 hash registry was not found in the configured root.", candidates[0]);
        return File.ReadAllText(path);
    }
}
