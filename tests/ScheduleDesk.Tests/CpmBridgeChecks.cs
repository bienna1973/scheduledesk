using System.Windows;
using System.Windows.Controls;
using System.IO;
using ScheduleDesk.Application.CpmDemo;
using ScheduleDesk.Desktop;

internal static class CpmBridgeChecks
{
    public static void Run(MainWindow main, string output, Action<bool,string> check, Action pump, Action<Window,string> capture)
    {
        var nav = (ListBox)main.FindName("WorkspaceNav");
        nav.SelectedIndex = 1; pump();
        check(((Button)main.FindName("OpenCpmDemoButton")).Visibility == Visibility.Visible, "Real CPM demo entry is visible in the schedule workspace");
        check(main.ViewModel.Schedule.IsMock && main.ViewModel.Schedule.TaskCount > 0, "WBS Mock remains the default schedule mode");
        var demo = main.OpenCpmDemo();
        demo.WindowStartupLocation = WindowStartupLocation.Manual;
        demo.WindowState = WindowState.Maximized;
        demo.Show(); pump();
        var picker = (ComboBox)demo.FindName("CasePicker");
        check(picker.Items.Count == 4, "Demo window lists the four frozen synthetic cases");
        foreach (var item in demo.ViewModel.Cases)
        {
            picker.SelectedItem = item; pump();
            check(demo.ViewModel.Calculation is null, $"Selecting {item.Id} does not display stale prior results");
            demo.ViewModel.RunCalculation(); pump(); demo.UpdateLayout();
            check(demo.ViewModel.Calculation?.Status == "Computed", $"{item.Id} returned a real Computed engine Result");
            check(demo.ViewModel.Calculation?.GoldenMatched == true, $"{item.Id} post-calculation Golden reconciliation matched");
            check(demo.ViewModel.Calculation?.InputHash.StartsWith("sha256:", StringComparison.Ordinal) == true && demo.ViewModel.Calculation.CoreOutputHash.StartsWith("sha256:", StringComparison.Ordinal), $"{item.Id} formal InputHash/CoreOutputHash are shown");
            if (item.Id == "GD-026-2")
            {
                var calculated = demo.ViewModel.Calculation ?? throw new InvalidOperationException("Expected GD-026-2 calculation result.");
                check(calculated.Scopes.Count == 2 && calculated.Activities.Any(x => x.TotalFloat.StartsWith("-2", StringComparison.Ordinal)) && calculated.Activities.Any(x => x.ScopeState == "不属于当前Scope"), "GD-026-2 shows both scopes, negative Total Float and OutOfScope nulls");
                capture(demo, Path.Combine(output, "cpm-demo-gd0262-maximized.png"));
            }
        }
        demo.Close(); pump();
        check(main.ViewModel.Schedule.IsMock && main.ViewModel.Current.Key == "schedule", "Returning from demo leaves the original Mock workspace active");
        VerifyNonComputedState("Blocked", "A2_UNSUPPORTED_SEMANTIC", "Unsupported normalized demo semantics", main, pump, check);
        VerifyNonComputedState("InputRejected", null, "Invalid fixture input", main, pump, check);
    }

    private static void VerifyNonComputedState(string status, string? code, string message, MainWindow main, Action pump, Action<bool,string> check)
    {
        var window = new CpmDemoWindow(new StateService(status, code, message)) { Owner = main, WindowStartupLocation = WindowStartupLocation.Manual, Left = 60, Top = 60, Width = 900, Height = 500 };
        window.Show(); pump(); window.ViewModel.RunCalculation(); pump();
        check(((TextBlock)window.FindName("CalculationStatusLabel")).Text == status, $"WPF renders {status} distinctly");
        check(window.ViewModel.Calculation?.Status == status && window.ViewModel.Calculation?.GoldenMatched == false, $"{status} is not misrepresented as a Golden-computed success");
        if (status == "InputRejected") check(((TextBlock)window.FindName("ErrorMessageLabel")).Text == message, "InputRejected displays the validation error without hashes");
        window.Close(); pump();
    }

    private sealed class StateService(string status, string? diagnosticCode, string message) : ICpmDemoService
    {
        public IReadOnlyList<CpmDemoCase> Cases { get; } = [new("CASE", "Synthetic status test", "Not a real project", "", "", null)];
        public CpmDemoCase LoadCase(string caseId) => Cases[0];
        public string Preview(string caseId) => "Synthetic status rendering test";
        public CpmDemoCalculation Calculate(string caseId) => new(status, "未生成", "未生成", false, "不适用", [], [], diagnosticCode is null ? [] : [new("Error", diagnosticCode, message, "—")], "", status == "InputRejected" ? message : null);
    }
}
