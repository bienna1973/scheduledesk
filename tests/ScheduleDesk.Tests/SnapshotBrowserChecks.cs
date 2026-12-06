using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using ScheduleDesk.Application.ScheduleSnapshots;
using ScheduleDesk.Desktop;
using ScheduleDesk.Persistence;

internal static class SnapshotBrowserChecks
{
    public static void Run(MainWindow main, string output, Action<bool, string> check, Action pump,
        Action<Window, string> capture)
    {
        var previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        string folder = Path.Combine(Path.GetTempPath(), "ScheduleDesk-ReadonlyBrowser-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string dbPath = Path.Combine(folder, "synthetic-history.sqlite3");
        var ids = SeedDatabase(dbPath);
        string before = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(dbPath)));

        if (main.FindName("OpenSnapshotBrowserButton") is not Button entry) throw new Exception("SQLite browser toolbar entry is missing.");
        check(entry.IsVisible, "SQLite browser has an independent main-window entry");
        entry.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, entry)); pump();
        var browser = Application.Current.Windows.OfType<SnapshotHistoryBrowserWindow>().SingleOrDefault()
            ?? throw new Exception("Toolbar entry did not open the independent SQLite browser window.");
        try
        {
            check(browser.Title.Contains("Synthetic/Test", StringComparison.Ordinal) && browser.Title.Contains("只读", StringComparison.Ordinal), "Browser window is visibly labeled Synthetic/Test and read-only");
            var resultBox = browser.FindName("ResultJson") as TextBox;
            check(resultBox is null || resultBox.IsReadOnly, "Result detail is not editable");

            var delayedFactory = new SelectiveDelayReaderFactory(new SqliteSnapshotHistoryReaderFactory(), ids.ProjectA, ids.ProjectB);
            browser = ReplaceBrowserViewModel(browser, new SnapshotHistoryBrowserViewModel(delayedFactory));
            var load = browser.ViewModel.OpenDatabaseAsync(dbPath);
            WaitUntil(() => load.IsCompleted || browser.ViewModel.ErrorText is not null, pump, "Project load task did not complete. " + browser.ViewModel.StatusText);
            load.GetAwaiter().GetResult();
            check(browser.ViewModel.Projects.Count == 2, "Read-only database loads both project rows");
            if (browser.ViewModel.ErrorText is not null) throw new InvalidOperationException(browser.ViewModel.ErrorText);
            check(browser.ViewModel.Projects.All(x => x.DataOrigin == "Synthetic/Test"), "Only Synthetic/Test projects are shown");

            browser.ViewModel.SelectedProject = browser.ViewModel.Projects.Single(x => x.ProjectId == ids.ProjectB);
            WaitUntil(() => browser.ViewModel.SelectedProject?.ProjectId == ids.ProjectB && browser.ViewModel.Versions.Count == 1 &&
                browser.ViewModel.Runs.Count == 1 && browser.ViewModel.SelectedRunDetail?.ResultJson is not null, pump, "Project B history did not load.");
            Thread.Sleep(350); pump();
            check(browser.ViewModel.SelectedProject?.ProjectId == ids.ProjectB && browser.ViewModel.Versions.Single().ProjectId == ids.ProjectB,
                "Late Project A response cannot overwrite the newer Project B selection");
            check(browser.ViewModel.SelectedRun?.ProjectId == ids.ProjectB && browser.ViewModel.SelectedRunDetail?.Run.ProjectId == ids.ProjectB,
                "Run and Result remain bound to the selected project");

            browser.ViewModel.SelectedProject = browser.ViewModel.Projects.Single(x => x.ProjectId == ids.ProjectA);
            WaitUntil(() => browser.ViewModel.SelectedProject?.ProjectId == ids.ProjectA && browser.ViewModel.Versions.Count == 1 && browser.ViewModel.Runs.Count == 4,
                pump, "Project A run history did not load.");
            check(browser.ViewModel.Runs.Select(x => x.Outcome).ToHashSet(StringComparer.Ordinal)
                .SetEquals(["Computed", "Blocked", "InputRejected", "Failed"]), "UI distinguishes all four stored run outcomes");

            foreach (var outcome in new[] { "Computed", "Blocked" })
            {
                browser.ViewModel.SelectedRun = browser.ViewModel.Runs.Single(x => x.Outcome == outcome);
                WaitUntil(() => browser.ViewModel.SelectedRunDetail?.Run.Outcome == outcome, pump, outcome + " detail did not load.");
                check(!string.IsNullOrWhiteSpace(browser.ViewModel.ResultJson) && browser.ViewModel.SelectedRunHashText!.Contains("CoreOutputHash", StringComparison.Ordinal),
                    outcome + " shows the saved Result and official hashes");
            }
            foreach (var outcome in new[] { "InputRejected", "Failed" })
            {
                browser.ViewModel.SelectedRun = browser.ViewModel.Runs.Single(x => x.Outcome == outcome);
                WaitUntil(() => browser.ViewModel.SelectedRunDetail?.Run.Outcome == outcome, pump, outcome + " detail did not load.");
                check(browser.ViewModel.ResultJson is null && browser.ViewModel.SelectedRun?.Outcome == outcome,
                    outcome + " remains visible without fabricating a Result");
            }

            var invalidPath = Path.Combine(folder, "missing-must-not-be-created.sqlite3");
            var invalidLoad = browser.ViewModel.OpenDatabaseAsync(invalidPath);
            WaitUntil(() => !browser.ViewModel.IsBusy, pump, "Missing file result did not settle.");
            invalidLoad.GetAwaiter().GetResult();
            check(!File.Exists(invalidPath) && browser.ViewModel.ErrorText?.Contains("不存在", StringComparison.Ordinal) == true,
                "Missing file is reported and never created");

            string corruptPath = Path.Combine(folder, "corrupt.sqlite3");
            File.WriteAllText(corruptPath, "not a sqlite database");
            var corruptLoad = browser.ViewModel.OpenDatabaseAsync(corruptPath);
            WaitUntil(() => corruptLoad.IsCompleted, pump, "Corrupt file load did not settle.");
            corruptLoad.GetAwaiter().GetResult();
            check(browser.ViewModel.Projects.Count == 0 && browser.ViewModel.ErrorText is not null,
                "Corrupt database is surfaced in the WPF browser without retaining old project rows");

            string emptyPath = Path.Combine(folder, "empty.sqlite3");
            File.WriteAllBytes(emptyPath, Array.Empty<byte>());
            var emptyLoad = browser.ViewModel.OpenDatabaseAsync(emptyPath);
            WaitUntil(() => emptyLoad.IsCompleted, pump, "Empty file load did not settle.");
            emptyLoad.GetAwaiter().GetResult();
            check(browser.ViewModel.Projects.Count == 0 && browser.ViewModel.ErrorText is null &&
                browser.ViewModel.StatusText.Contains("没有可浏览", StringComparison.Ordinal),
                "Empty SQLite file is presented as an empty Synthetic/Test history");

            var after = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(dbPath)));
            check(before == after, "Opening and switching the WPF browser does not change SQLite file bytes");
            var reopen = browser.ViewModel.OpenDatabaseAsync(dbPath);
            WaitUntil(() => !browser.ViewModel.IsBusy && browser.ViewModel.Projects.Count == 2, pump, "Browser did not recover after an invalid path.");
            reopen.GetAwaiter().GetResult();
            browser.WindowState = WindowState.Maximized; browser.UpdateLayout(); pump();
            capture(browser, Path.Combine(output, "sqlite-readonly-snapshot-browser.png"));
            check(browser.ActualWidth > 0 && browser.ActualHeight > 0, "Read-only history window is rendered in WPF");
            if (load.IsCompleted) load.GetAwaiter().GetResult();
        }
        finally
        {
            browser.Close(); pump();
            try { Directory.Delete(folder, recursive: true); } catch (IOException) { }
            SynchronizationContext.SetSynchronizationContext(previousContext);
        }
    }

    private static SnapshotHistoryBrowserWindow ReplaceBrowserViewModel(SnapshotHistoryBrowserWindow old,
        SnapshotHistoryBrowserViewModel viewModel)
    {
        var owner = old.Owner;
        old.Close();
        var replacement = new SnapshotHistoryBrowserWindow(viewModel) { Owner = owner, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        replacement.Show();
        return replacement;
    }

    private static (Guid ProjectA, Guid ProjectB) SeedDatabase(string path)
    {
        var repository = new SqliteImmutableScheduleRepository(path);
        Guid projectA = Guid.Parse("e1000000-0000-4000-8000-000000000001");
        Guid projectB = Guid.Parse("e1000000-0000-4000-8000-000000000002");
        Guid versionA = Guid.Parse("e2000000-0000-4000-8000-000000000001");
        Guid versionB = Guid.Parse("e2000000-0000-4000-8000-000000000002");
        repository.CreateProject(new(projectA, "Browser Synthetic Project A", "Synthetic/Test", DateTimeOffset.Parse("2026-10-25T08:00:00+00:00")));
        repository.CreateProject(new(projectB, "Browser Synthetic Project B", "Synthetic/Test", DateTimeOffset.Parse("2026-10-25T08:01:00+00:00")));
        const string schema = "BrowserSynthetic@1";
        string requestA = Request(projectA, versionA, schema);
        string requestB = Request(projectB, versionB, schema);
        repository.CommitScheduleVersion(projectA, versionA, "Project A snapshot", schema, "Synthetic/Test browser fixture A", requestA, DateTimeOffset.Parse("2026-10-25T08:02:00+00:00"));
        repository.CommitScheduleVersion(projectB, versionB, "Project B snapshot", schema, "Synthetic/Test browser fixture B", requestB, DateTimeOffset.Parse("2026-10-25T08:03:00+00:00"));
        var clock = DateTimeOffset.Parse("2026-10-25T09:00:00+00:00");
        Save("Computed", true, 1); Save("Blocked", true, 2); Save("InputRejected", false, 3); Save("Failed", false, 4);
        Guid projectBRunId = Guid.Parse("e3000000-0000-4000-8000-000000000099");
        var projectBRun = new CalculationRunRecord(projectBRunId, projectB, versionB, "Computed", "SyntheticEngine@1",
            clock.AddMinutes(10), clock.AddMinutes(11), null, null);
        var projectBResult = new CalculationResultRecord(projectBRunId, "ScheduleCalculationResult-1.0.1", "Computed",
            "sha256:" + new string('c', 64), "sha256:" + new string('d', 64),
            JsonSerializer.Serialize(new { resultSchemaVersion = "ScheduleCalculationResult-1.0.1", projectId = projectB,
                scheduleVersionId = versionB, calculationStatus = "Computed", diagnostics = Array.Empty<object>() }), clock.AddMinutes(11));
        repository.SaveCalculationRun(projectBRun, projectBResult);
        return (projectA, projectB);

        void Save(string outcome, bool includeResult, int index)
        {
            Guid runId = Guid.Parse($"e3000000-0000-4000-8000-{index:000000000000}");
            Guid version = versionA;
            var run = new CalculationRunRecord(runId, projectA, version, outcome, outcome is "Computed" or "Blocked" ? "SyntheticEngine@1" : null,
                clock.AddMinutes(index), clock.AddMinutes(index + 1), outcome == "Failed" ? "SyntheticFailure" : null,
                outcome is "Failed" or "InputRejected" ? "Synthetic browser test status" : null);
            CalculationResultRecord? result = includeResult
                ? new(runId, "ScheduleCalculationResult-1.0.1", outcome,
                    "sha256:" + new string('a', 64), "sha256:" + new string('b', 64),
                    JsonSerializer.Serialize(new { resultSchemaVersion = "ScheduleCalculationResult-1.0.1", projectId = projectA,
                        scheduleVersionId = versionA, calculationStatus = outcome, diagnostics = outcome == "Blocked" ? new[] { new { code = "SYNTHETIC_BLOCK", severity = "Error" } } : Array.Empty<object>() }), clock.AddMinutes(index + 1))
                : null;
            repository.SaveCalculationRun(run, result);
        }
    }

    private static string Request(Guid project, Guid version, string schema) =>
        JsonSerializer.Serialize(new { requestSchemaVersion = schema, projectId = project, scheduleVersionId = version });

    private static void WaitUntil(Func<bool> predicate, Action pump, string error)
    {
        var timer = Stopwatch.StartNew();
        while (!predicate() && timer.Elapsed < TimeSpan.FromSeconds(8)) { pump(); Thread.Sleep(10); }
        if (!predicate()) throw new TimeoutException(error);
        pump();
    }

    private sealed class SelectiveDelayReaderFactory(ISnapshotHistoryReaderFactory inner, Guid delayedProject, Guid quickProject) : ISnapshotHistoryReaderFactory
    {
        public ISnapshotHistoryReader OpenExistingReadOnly(string databasePath) => new DelayedReader(inner.OpenExistingReadOnly(databasePath), delayedProject, quickProject);
    }

    private sealed class DelayedReader(ISnapshotHistoryReader inner, Guid delayedProject, Guid quickProject) : ISnapshotHistoryReader
    {
        public IReadOnlyList<SnapshotBrowserProject> ListProjects() => inner.ListProjects();
        public IReadOnlyList<SnapshotBrowserVersion> ListVersions(Guid projectId)
        {
            if (projectId == delayedProject) Thread.Sleep(300);
            if (projectId == quickProject) Thread.Sleep(10);
            return inner.ListVersions(projectId);
        }
        public IReadOnlyList<SnapshotBrowserRun> ListRuns(Guid projectId, Guid scheduleVersionId) => inner.ListRuns(projectId, scheduleVersionId);
        public SnapshotBrowserRunDetail? ReadRun(Guid projectId, Guid scheduleVersionId, Guid runId) => inner.ReadRun(projectId, scheduleVersionId, runId);
        public IReadOnlyList<F1WeeklySnapshotRecord> ListF1Snapshots(Guid projectId) => inner.ListF1Snapshots(projectId);
    }
}
