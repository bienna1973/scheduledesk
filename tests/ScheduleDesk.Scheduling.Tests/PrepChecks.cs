using System.Text.Json.Nodes;
using ScheduleDesk.Scheduling;

internal static class PrepChecks
{
    internal static void Run(Action<string, Action> check, Func<string, string> fixture, string? output)
    {
        JsonObject Request(string name) => JsonNode.Parse(fixture(name))!["request"]!.DeepClone().AsObject();
        ScheduleCalculationResult Calculate(JsonObject r) => new ScheduleCalculationEngine().Calculate(ScheduleCalculationRequest.FromRequestJson(r.ToJsonString()));
        void Shape(string name, string seed, Action<JsonObject> mutate)
        {
            check("PREP " + name, () =>
            {
                var r = Request(seed); mutate(r["calendars"]![0]!["ruleDefinitionFromExistingCaseSpec"]!.AsObject());
                if (output is not null) File.WriteAllText(Path.Combine(output, "prep-" + name + ".request.json"), r.ToJsonString());
                try { Calculate(r); }
                catch (CalculationInputException) { return; }
                throw new InvalidOperationException("Malformed calendar must raise CalculationInputException.");
            });
        }
        Shape("c5-missing-sessions", "GD-044-v1", d => d.Remove("sessions"));
        Shape("c5-null-sessions", "GD-044-v1", d => d["sessions"] = null);
        Shape("c5-string-sessions", "GD-044-v1", d => d["sessions"] = "08:00-12:00");
        Shape("c5-object-sessions", "GD-044-v1", d => d["sessions"] = new JsonObject());
        Shape("c5-number-sessions", "GD-044-v1", d => d["sessions"] = 12);
        Shape("c5-bool-sessions", "GD-044-v1", d => d["sessions"] = true);
        Shape("c5-null-session-member", "GD-044-v1", d => d["sessions"] = new JsonArray((JsonNode?)null));
        Shape("c24-missing-weeklyPattern", "GD-001", d => d.Remove("weeklyPattern"));
        check("PREP c5-valid-array-semantic-conflict-is-Blocked", () =>
        {
            var r = Request("GD-044-v1");
            r["calendars"]![0]!["ruleDefinitionFromExistingCaseSpec"]!["sessions"] = new JsonArray("09:00-12:00", "13:00-17:00");
            if (output is not null) File.WriteAllText(Path.Combine(output, "prep-semantic-conflict.request.json"), r.ToJsonString());
            if (Calculate(r).Result["calculationStatus"]!.GetValue<string>() != "Blocked") throw new InvalidOperationException("Semantic conflict not Blocked.");
        });
        check("PREP c5-equivalent-session-order-Computed-and-identical-hashes", () =>
        {
            var r = Request("GD-044-v1"); var first = Calculate(r);
            r["calendars"]![0]!["ruleDefinitionFromExistingCaseSpec"]!["sessions"] = new JsonArray("13:00-17:00", "08:00-12:00");
            var second = Calculate(r);
            if (second.Result["calculationStatus"]!.GetValue<string>() != "Computed" || first.InputHash != second.InputHash || first.CoreOutputHash != second.CoreOutputHash)
                throw new InvalidOperationException("Equivalent session order changed status/hash.");
        });
    }
}
