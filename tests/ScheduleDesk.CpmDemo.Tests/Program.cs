using ScheduleDesk.Application.CpmDemo;
using System.Text.Json;

string? outputDir = args.Length == 2 && args[0] == "--output" ? Path.GetFullPath(args[1]) : null;
if (outputDir is not null) Directory.CreateDirectory(outputDir);

var passed = 0;
var failed = 0;
void Check(string name, Action action)
{
    try { action(); passed++; Console.WriteLine($"PASS {name}"); }
    catch (Exception ex) { failed++; Console.WriteLine($"FAIL {name}: {ex.GetType().Name}: {ex.Message}"); }
}

var service = new FrozenGoldenCpmDemoService();
Check("CPM demo catalog exposes exactly four published synthetic cases", () =>
{
    string[] expected = ["GD-001", "GD-044-v1", "GD-016b", "GD-026-2"];
    if (!service.Cases.Select(x => x.Id).SequenceEqual(expected)) throw new InvalidOperationException("Demo case catalog differs from the requested four cases.");
});
foreach (var item in service.Cases)
{
    var local = item;
    Check($"Real demo engine calculation and post-run Golden reconciliation {local.Id}", () =>
    {
        var actual = service.Calculate(local.Id);
        if (actual.Status != "Computed" || !actual.GoldenMatched || actual.Activities.Count == 0 || actual.Scopes.Count == 0)
            throw new InvalidOperationException($"Unexpected result status/reconciliation for {local.Id}: {actual.Status}/{actual.GoldenStatus}");
        if (!actual.InputHash.StartsWith("sha256:", StringComparison.Ordinal) || !actual.CoreOutputHash.StartsWith("sha256:", StringComparison.Ordinal))
            throw new InvalidOperationException($"Formal hashes missing for {local.Id}.");
        if (outputDir is not null)
        {
            var envelope = new { caseId = local.Id, calculationMode = "real-engine", status = actual.Status, inputHash = actual.InputHash, coreOutputHash = actual.CoreOutputHash, goldenMatched = actual.GoldenMatched, result = JsonDocument.Parse(actual.ActualResultJson).RootElement };
            File.WriteAllText(Path.Combine(outputDir, local.Id + ".actual.json"), JsonSerializer.Serialize(envelope, new JsonSerializerOptions { WriteIndented = true }));
        }
    });
}
Check("GD-026-2 preserves independent C/D Scope results and negative float", () =>
{
    var result = service.Calculate("GD-026-2");
    if (result.Scopes.Count != 2 || !result.Activities.Any(r => r.TotalFloat.StartsWith("-2", StringComparison.Ordinal)) || !result.Activities.Any(r => r.ScopeState == "不属于当前Scope"))
        throw new InvalidOperationException("Multi-Scope/negative-TF/OutOfScope presentation missing.");
});
Check("Changing case clears previous calculation until explicitly run", () =>
{
    var vm = new CpmDemoViewModel(service); vm.RunCalculation();
    if (vm.Calculation is null) throw new InvalidOperationException("Expected initial demo calculation.");
    vm.SelectedCase = service.Cases.Single(x => x.Id == "GD-044-v1");
    if (vm.Calculation is not null) throw new InvalidOperationException("Case selection must not imply a new calculation.");
});
Check("Unknown case is rejected without selecting another case", () =>
{
    try { _ = service.LoadCase("missing"); }
    catch (ArgumentException) { return; }
    throw new InvalidOperationException("Unknown case accepted.");
});
Check("Blocked result remains visibly Blocked and carries diagnostic output", () =>
{
    var vm = new CpmDemoViewModel(new StubService("Blocked", "A2_UNSUPPORTED_SEMANTIC", "Unsupported demo request"));
    vm.RunCalculation();
    if (vm.Calculation?.Status != "Blocked" || vm.Calculation.Diagnostics.Count != 1 || vm.Calculation.ErrorMessage is not null)
        throw new InvalidOperationException("Blocked state was not kept distinct.");
});
Check("InputRejected remains visibly rejected without a Result or Hash", () =>
{
    var vm = new CpmDemoViewModel(new StubService("InputRejected", null, "fixture schema error"));
    vm.RunCalculation();
    if (vm.Calculation?.Status != "InputRejected" || vm.Calculation.InputHash != "未生成" || vm.ErrorMessage != "fixture schema error")
        throw new InvalidOperationException("InputRejected state was not kept distinct.");
});

Console.WriteLine($"CPM_DEMO_ADAPTER: {passed} passed, {failed} failed.");
return failed == 0 ? 0 : 1;

sealed class StubService(string status, string? diagnostic, string? error) : ICpmDemoService
{
    public IReadOnlyList<CpmDemoCase> Cases { get; } = [new("TEST", "Test case", "Synthetic", "fixture", "expected", null)];
    public CpmDemoCase LoadCase(string caseId) => Cases.Single(x => x.Id == caseId);
    public string Preview(string caseId) => "synthetic preview";
    public CpmDemoCalculation Calculate(string caseId) => new(status, "未生成", "未生成", false, "未对账", [], [], diagnostic is null ? [] : [new("Error", diagnostic, error ?? "", "—")], "", status == "InputRejected" ? error : null);
}
