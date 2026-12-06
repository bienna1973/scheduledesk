using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using System.Windows.Input;
using ScheduleDesk.Scheduling;
using ScheduleDesk.Application.ScheduleSnapshots;

namespace ScheduleDesk.Application.CpmDemo;

public sealed record CpmDemoCase(string Id, string Title, string Description, string FixturePath, string ExpectedPath, string? HashRegistryPath);
public sealed record CpmDemoActivityRow(string TaskId, string Name, string Calendar, string Duration, string Es, string Ef, string Ls, string Lf, string TotalFloat, string FreeFloat, string ScopeState)
{
    public bool IsNegativeTotalFloat => TotalFloat.StartsWith("-", StringComparison.Ordinal);
    public string ShortTaskId => CpmDemoDisplay.ShortIdentity(TaskId);
}
public sealed record CpmDemoScopeRow(string ScopeId, string TargetTaskId, string Endpoint, string Target, string AnchorBasis)
{
    public string ShortScopeId => CpmDemoDisplay.ShortIdentity(ScopeId);
    public string ShortTargetTaskId => CpmDemoDisplay.ShortIdentity(TargetTaskId);
}
public sealed record CpmDemoDiagnosticRow(string Severity, string Code, string Message, string ScopeId);

public sealed record CpmDemoCalculation(
    string Status,
    string InputHash,
    string CoreOutputHash,
    bool GoldenMatched,
    string GoldenStatus,
    IReadOnlyList<CpmDemoActivityRow> Activities,
    IReadOnlyList<CpmDemoScopeRow> Scopes,
    IReadOnlyList<CpmDemoDiagnosticRow> Diagnostics,
    string ActualResultJson,
    string? ErrorMessage)
{
    public string StatusColor => Status switch { "Computed" => "#087F83", "Blocked" => "#9B2C2C", "InputRejected" => "#8A5A12", _ => "#536674" };
}

public static class CpmDemoDisplay
{
    public static string ShortIdentity(string value) => value.Length > 13 ? value[..8] + "…" + value[^4..] : value;
}

public interface ICpmDemoService
{
    IReadOnlyList<CpmDemoCase> Cases { get; }
    CpmDemoCase LoadCase(string caseId);
    string Preview(string caseId);
    CpmDemoCalculation Calculate(string caseId);
}

/// <summary>Runs the published A1/A2 engines on frozen synthetic fixture requests. Expected is read only after Calculate returns and is used only for reconciliation.</summary>
public sealed class FrozenGoldenCpmDemoService : ICpmDemoService
{
    private readonly string root;
    private readonly IReadOnlyList<CpmDemoCase> cases;
    private static readonly IReadOnlyDictionary<string, string> Titles = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["GD-001"] = "GD-001 · FS+0 / SNET / C24",
        ["GD-044-v1"] = "GD-044-v1 · Decimal精确转换 / C5",
        ["GD-016b"] = "GD-016b · C5/C7 / FS+Lag / C24",
        ["GD-026-2"] = "GD-026-2 · 多Scope / 负浮时 / OutOfScope"
    };

    public FrozenGoldenCpmDemoService(string? root = null)
    {
        this.root = Path.GetFullPath(root ?? Path.Combine(AppContext.BaseDirectory, "CpmDemo"));
        cases = [
            new("GD-001", Titles["GD-001"], "合成测试案例 · A1 基线规则 1.0.0", "A1/GD-001/fixture.json", "A1/GD-001/expected.json", null),
            new("GD-044-v1", Titles["GD-044-v1"], "合成测试案例 · 0.01工作日精确换算为288秒", "A1/GD-044-v1/fixture.json", "A1/GD-044-v1/expected.json", null),
            new("GD-016b", Titles["GD-016b"], "合成测试案例 · A2独立Lag日历与正Lag", "A2/GD-016b/fixture.json", "A2/GD-016b/expected.json", "A2/hash-registry.json"),
            new("GD-026-2", Titles["GD-026-2"], "合成测试案例 · A2双Scope、负Total Float及Scope外后续", "A2/GD-026-2/fixture.json", "A2/GD-026-2/expected.json", "A2/hash-registry.json")
        ];
    }

    public IReadOnlyList<CpmDemoCase> Cases => cases;

    public CpmDemoCase LoadCase(string caseId)
    {
        var item = cases.SingleOrDefault(x => x.Id == caseId) ?? throw new ArgumentException($"Unknown CPM demo case: {caseId}", nameof(caseId));
        var fixture = ReadJson(item.FixturePath);
        var request = fixture["request"]?.AsObject() ?? throw new InvalidDataException($"{item.Id}: fixture.request missing");
        return item with { Description = $"{item.Description} · {request["rulesVersion"]?.GetValue<string>() ?? "规则版本缺失"}" };
    }

    public string Preview(string caseId)
    {
        var item = cases.SingleOrDefault(x => x.Id == caseId) ?? throw new ArgumentException($"Unknown CPM demo case: {caseId}", nameof(caseId));
        var request = ReadJson(item.FixturePath)["request"]?.AsObject() ?? throw new InvalidDataException($"{item.Id}: fixture.request missing");
        var activities = request["activities"]!.AsArray().Select(a => $"{a!["taskId"]}: {a["name"]} · {CalendarName(request, Text(a["calendarId"]))} · {a["originalDuration"]?["value"]} {a["originalDuration"]?["unit"]}");
        var relations = request["relationships"]!.AsArray().Select(r => $"{r!["predecessorTaskId"]} → {r["successorTaskId"]} · {r["kind"]} · Lag {r["lagSeconds"]} 秒 · LagCalendar {CalendarName(request, Text(r["lagCalendarId"]))}");
        var targets = request["analysisTargets"]!.AsArray().Select(t => $"{t!["scopeId"]} → {t["targetTaskId"]} {t["targetEndpoint"]} · {t["anchorBasis"]}");
        return $"案例：{item.Id}（合成测试案例）\n规则：{request["rulesVersion"]} / {request["supportProfileId"]}@{request["supportProfileVersion"]}\n\n活动\n{string.Join("\n", activities)}\n\n关系\n{(request["relationships"]!.AsArray().Count == 0 ? "无" : string.Join("\n", relations))}\n\n分析目标\n{string.Join("\n", targets)}";
    }

    public CpmDemoCalculation Calculate(string caseId)
    {
        var item = cases.SingleOrDefault(x => x.Id == caseId) ?? throw new ArgumentException($"Unknown CPM demo case: {caseId}", nameof(caseId));
        var fixture = ReadJson(item.FixturePath);
        var request = fixture["request"]?.AsObject() ?? throw new InvalidDataException($"{item.Id}: fixture.request missing");

        // This is the only call that produces the displayed Result. The Expected is not passed to either engine.
        JsonObject result;
        string inputHash, outputHash;
        try
        {
            var requestSchemaVersion = Text(request["requestSchemaVersion"]);
            var registryJson = item.HashRegistryPath is null ? null : ReadJson(item.HashRegistryPath).ToJsonString();
            var dispatch = new PublishedScheduleEngineDispatcher().Calculate(request.ToJsonString(), registryJson);
            if (dispatch.Outcome == "InputRejected")
                return new("InputRejected", "未生成", "未生成", false, "未执行Golden对账（输入被拒绝）", [], [], [], "", dispatch.RejectionMessage);
            result = JsonNode.Parse(dispatch.ResultJson!)!.AsObject();
            inputHash = dispatch.InputHash!;
            outputHash = dispatch.CoreOutputHash!;
        }
        catch (CalculationInputException ex)
        {
            return new("InputRejected", "未生成", "未生成", false, "未执行Golden对账（输入被拒绝）", [], [], [], "", ex.Message);
        }

        var expectedEnvelope = ReadJson(item.ExpectedPath);
        var expectedResult = expectedEnvelope["result"];
        var expectedInput = item.Id is "GD-001" or "GD-044-v1" ? expectedEnvelope["integrity"]?["inputHash"]?.GetValue<string>() : expectedEnvelope["hashes"]?["inputHash"]?.GetValue<string>();
        var expectedOutput = item.Id is "GD-001" or "GD-044-v1" ? expectedEnvelope["integrity"]?["coreOutputHash"]?.GetValue<string>() : expectedEnvelope["hashes"]?["coreOutputHash"]?.GetValue<string>();
        var sameResult = JsonNode.DeepEquals(result, expectedResult);
        var hashesMatch = inputHash == expectedInput && outputHash == expectedOutput;
        var rows = new List<CpmDemoActivityRow>();
        var scopes = new List<CpmDemoScopeRow>();
        var diagnostics = new List<CpmDemoDiagnosticRow>();
        foreach (var scope in result["scopeResults"]?.AsArray() ?? [])
        {
            if (scope is not JsonObject s) continue;
            var scopeId = Text(s["scopeId"]);
            scopes.Add(new(scopeId, Text(s["targetTaskId"]), Text(s["targetEndpoint"]), FormatInstant(s["targetInstant"], "InScope"), Text(s["anchorBasis"])));
            foreach (var task in s["tasks"]?.AsArray() ?? [])
            {
                if (task is not JsonObject t) continue;
                rows.Add(new(Text(t["taskId"]), ActivityName(request, Text(t["taskId"])), CalendarName(request, Text(t["calendarId"])), DurationLabel(request, Text(t["taskId"]), t["durationSeconds"]),
                    FormatInstant(t["es"], Text(t["scopeMembership"])), FormatInstant(t["ef"], Text(t["scopeMembership"])), FormatInstant(t["ls"], Text(t["scopeMembership"])), FormatInstant(t["lf"], Text(t["scopeMembership"])), FormatSeconds(t["totalFloatSeconds"], Text(t["scopeMembership"])), FormatSeconds(t["freeFloatSeconds"], Text(t["scopeMembership"])), Text(t["scopeMembership"]) is "OutOfScope" ? "不属于当前Scope" : "纳入当前Scope"));
            }
            foreach (var diagnostic in s["diagnostics"]?.AsArray() ?? [])
                if (diagnostic is JsonObject d) diagnostics.Add(new(Text(d["severity"]), Text(d["code"]), Text(d["message"]), scopeId));
        }
        foreach (var diagnostic in result["diagnostics"]?.AsArray() ?? [])
            if (diagnostic is JsonObject d) diagnostics.Add(new(Text(d["severity"]), Text(d["code"]), Text(d["message"]), Text(d["scopeId"])));
        return new(Text(result["calculationStatus"]), inputHash, outputHash, sameResult && hashesMatch,
            sameResult && hashesMatch ? "与Frozen Golden Result及Hash一致" : "Golden不一致", rows, scopes, diagnostics, result.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }), null);
    }

    public JsonObject ReadFixture(string relativePath) => ReadJson(relativePath);
    private JsonObject ReadJson(string relativePath) => JsonNode.Parse(File.ReadAllText(Path.GetFullPath(Path.Combine(root, relativePath))))?.AsObject() ?? throw new InvalidDataException($"JSON root must be an object: {relativePath}");
    private static string Text(JsonNode? n) => n?.ToString() ?? "—";
    private static string FormatSeconds(JsonNode? n, string membership) => n is null ? membership == "OutOfScope" ? "不属于当前Scope" : "未提供" : $"{n.GetValue<long>() / 3600.0:+0.##;-0.##;0} 小时";
    private static string FormatInstant(JsonNode? n, string membership)
    {
        if (n is not JsonObject o || o["utcEpochSeconds"] is not JsonValue value || !value.TryGetValue<long>(out var seconds)) return membership == "OutOfScope" ? "不属于当前Scope" : "未提供";
        return DateTimeOffset.FromUnixTimeSeconds(seconds).ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
    }
    private static string ActivityName(JsonObject request, string id) => request["activities"]?.AsArray().OfType<JsonObject>().FirstOrDefault(a => Text(a["taskId"]) == id)?["name"]?.GetValue<string>() ?? "活动名称未提供";
    private static string CalendarName(JsonObject request, string id) => request["calendars"]?.AsArray().OfType<JsonObject>().FirstOrDefault(c => Text(c["calendarId"]) == id)?["calendarKey"]?.GetValue<string>() ?? "—";
    private static string DurationLabel(JsonObject request, string id, JsonNode? duration)
    {
        var original = request["activities"]?.AsArray().OfType<JsonObject>().FirstOrDefault(a => Text(a["taskId"]) == id)?["originalDuration"] as JsonObject;
        string source = original is null ? "" : $"；原值 {original["value"]} {original["unit"]}";
        return duration is null ? "—" : $"{duration.GetValue<long>()} 秒{source}";
    }
}

public sealed class CpmDemoViewModel : INotifyPropertyChanged
{
    private readonly ICpmDemoService service;
    private CpmDemoCase? selectedCase;
    private CpmDemoCalculation? calculation;
    private string errorMessage = "";
    public event PropertyChangedEventHandler? PropertyChanged;
    public IReadOnlyList<CpmDemoCase> Cases => service.Cases;
    public CpmDemoCase? SelectedCase { get => selectedCase; set { if (selectedCase?.Id == value?.Id) return; selectedCase = value; Calculation = null; ErrorMessage = ""; Notify(); Notify(nameof(SelectedFixturePreview)); } }
    public CpmDemoCalculation? Calculation { get => calculation; private set { calculation = value; Notify(); } }
    public string ErrorMessage { get => errorMessage; private set { errorMessage = value; Notify(); } }
    public string SelectedFixturePreview
    {
        get
        {
            if (SelectedCase is null) return "请选择案例";
            return SelectedCase is null ? "请选择案例" : service.Preview(SelectedCase.Id);
        }
    }
    public ICommand RunCalculationCommand { get; }
    public CpmDemoViewModel(ICpmDemoService service)
    {
        this.service = service;
        selectedCase = service.Cases.FirstOrDefault();
        RunCalculationCommand = new RelayCommand(_ => RunCalculation());
    }
    public void RunCalculation()
    {
        Calculation = null; ErrorMessage = "";
        if (SelectedCase is null) { ErrorMessage = "请先选择合成案例。"; return; }
        try { Calculation = service.Calculate(SelectedCase.Id); if (Calculation.ErrorMessage is not null) ErrorMessage = Calculation.ErrorMessage; }
        catch (Exception ex) { ErrorMessage = $"计算未完成：{ex.GetType().Name}：{ex.Message}"; }
    }
    private void Notify([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new(name));
}
