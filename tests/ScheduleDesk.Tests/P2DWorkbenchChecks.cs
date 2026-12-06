using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using ScheduleDesk.Application.ScheduleSnapshots;
using ScheduleDesk.Desktop;

internal static class P2DWorkbenchChecks
{
    public static void Run(MainWindow main, string output, Action<bool, string> check, Action pump,
        Action<Window, string> capture)
    {
        var previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        string folder = Path.Combine(Path.GetTempPath(), "ScheduleDesk-P2DWorkbench-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);

        if (main.FindName("OpenF1ReportButton") is not Button entry)
            throw new Exception("OpenF1ReportButton toolbar entry is missing.");
        check(entry.IsVisible, "Main window exposes visible OpenF1ReportButton");
        entry.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, entry));
        pump();

        var win = Application.Current.Windows.OfType<F1MilestoneReportWindow>().SingleOrDefault()
            ?? throw new Exception("OpenF1ReportButton did not open F1MilestoneReportWindow.");
        try
        {
            win.WindowState = WindowState.Maximized;
            win.UpdateLayout();
            pump();
            check(win.Title.Contains("Synthetic/Test", StringComparison.Ordinal) && win.Title.Contains("只读", StringComparison.Ordinal),
                "F1 report window is labeled Synthetic/Test and read-only");
            var runBtn = win.FindName("RunF1ReportButton") as Button
                ?? throw new Exception("RunF1ReportButton is missing.");
            var rawBox = win.FindName("RawReportJsonBox") as TextBox;
            check(rawBox is null || rawBox.IsReadOnly, "Raw report JSON textbox is read-only");

            // State 1: missing file + empty SQLite
            string missingPath = Path.Combine(folder, "missing-db.sqlite3");
            var missingTask = win.ViewModel.OpenDatabaseAsync(missingPath);
            WaitUntil(() => missingTask.IsCompleted && !win.ViewModel.IsBusy, pump, "Missing DB load did not finish.");
            missingTask.GetAwaiter().GetResult();
            check(!File.Exists(missingPath) && win.ViewModel.ReportStatus == "Error", "Missing SQLite never created and reports Error");

            string emptyPath = Path.Combine(folder, "empty.sqlite3");
            File.WriteAllBytes(emptyPath, Array.Empty<byte>());
            var emptyTask = win.ViewModel.OpenDatabaseAsync(emptyPath);
            WaitUntil(() => emptyTask.IsCompleted && !win.ViewModel.IsBusy, pump, "Empty DB load did not finish.");
            emptyTask.GetAwaiter().GetResult();
            check(win.ViewModel.ReportStatus == "Empty" && win.ViewModel.Milestones.Count == 0,
                "Empty SQLite shows Empty status with zero fabricated milestones");
            capture(win, Path.Combine(output, "p2d_ui_empty_or_error.png"));

            // State 2: Blocked calculation via invalid timezone canonical JSON
            string? repoRootEarly = FindRepoRoot();
            check(repoRootEarly is not null, "Located repository root for P2-C hand.json fixture");
            string blockedJsonPath = Path.Combine(folder, "blocked_timezone.json");
            string handText = File.ReadAllText(Path.Combine(repoRootEarly!, "tests", "ScheduleDesk.Scheduling.Tests", "p2c", "hand.json"));
            File.WriteAllText(blockedJsonPath, handText.Replace("\"timeZoneId\": \"Asia/Shanghai\"", "\"timeZoneId\": \"Invalid/Timezone\""));
            var blockedLoad = win.ViewModel.LoadCanonicalJsonAsync(blockedJsonPath);
            WaitUntil(() => blockedLoad.IsCompleted && !win.ViewModel.IsBusy, pump, "Blocked JSON load did not finish.");
            blockedLoad.GetAwaiter().GetResult();
            runBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, runBtn));
            pump();
            check(win.ViewModel.ReportStatus == "Blocked" && win.ViewModel.DiagnosticText.Contains("P2B_UNSUPPORTED_TIMEZONE", StringComparison.Ordinal),
                "Blocked timezone input surfaces Blocked status and P2B_UNSUPPORTED_TIMEZONE");
            capture(win, Path.Combine(output, "p2d_ui_blocked.png"));

            // State 3: Accepted synthetic industrial plant F1 SQLite (configured E: path, required)
            string r4Zip = Environment.GetEnvironmentVariable("P2D_PLANT_R4_ZIP")
                ?? Path.Combine(Path.GetDirectoryName(repoRootEarly!)!, "ScheduleDesk_M0_A1_Handoff", "Return", "ScheduleDesk_M0_P2B_R6_GateB_R4_Review.zip");
            if (!File.Exists(r4Zip))
                throw new FileNotFoundException("Configured GateB R4 fixture zip was not found: " + r4Zip, r4Zip);

            string plantDbPath = Path.Combine(folder, "Plant_V0_Jan1.sqlite3");
            using (var arc = ZipFile.OpenRead(r4Zip))
            {
                var dbEntry = arc.Entries.FirstOrDefault(e => e.FullName.EndsWith("Plant_V0_Jan1.sqlite3", StringComparison.OrdinalIgnoreCase))
                    ?? throw new FileNotFoundException("Plant_V0_Jan1.sqlite3 not found in GateB R4 archive.");
                dbEntry.ExtractToFile(plantDbPath, overwrite: true);
            }
            string beforeSha = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(plantDbPath)));

            var plantTask = win.ViewModel.OpenDatabaseAsync(plantDbPath);
            WaitUntil(() => plantTask.IsCompleted && !win.ViewModel.IsBusy && win.ViewModel.F1Snapshots.Count > 0, pump, "Plant DB F1 load did not finish.");
            plantTask.GetAwaiter().GetResult();

            var w2Snap = win.ViewModel.F1Snapshots.Single(s => s.CycleNumber == 2 && s.RevisionNumber == 1);
            win.ViewModel.SelectedF1Snapshot = w2Snap;
            win.ViewModel.TargetTaskIdsText = "3c510ec5-298d-57d5-8fc7-a05be908f439";
            pump();
            runBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, runBtn));
            pump();

            check(win.ViewModel.ReportStatus == "Computed" && win.ViewModel.Milestones.Count == 1,
                "Industrial plant W2 F1 report computes selected endpoint");
            var plantRow = win.ViewModel.Milestones[0];
            check(plantRow.ForecastFinishText == "2027-04-01T17:00:00+08:00",
                "Industrial plant W2 forecast finish matches 2027-04-01T17:00:00+08:00 (got " + plantRow.ForecastFinishText + ")");
            check(plantRow.ContractVarianceText.Contains("NotSupplied", StringComparison.Ordinal) &&
                  plantRow.DrivingPathsText.Contains("3c510ec5-298d-57d5-8fc7-a05be908f439", StringComparison.Ordinal),
                "Industrial plant report preserves missing external dates and shows driving path");
            check(win.ViewModel.ProvenanceSummary.Contains("Stored InputOverlaySha256:", StringComparison.Ordinal) &&
                  win.ViewModel.ProvenanceSummary.Contains("Report CoreOutputHash:", StringComparison.Ordinal),
                "Industrial plant Computed report shows both snapshot and derived report provenance");
            capture(win, Path.Combine(output, "p2d_ui_plant_w2_computed.png"));

            // Computed -> invalid -> valid regression on WPF SQLite path
            win.ViewModel.MaxPathsText = "bad";
            pump();
            runBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, runBtn));
            pump();
            check(win.ViewModel.ReportStatus == "Rejected" &&
                  string.IsNullOrEmpty(win.ViewModel.RawReportJson) &&
                  string.IsNullOrEmpty(rawBox?.Text) &&
                  win.ViewModel.Milestones.Count == 0 &&
                  win.ViewModel.SelectedMilestone is null &&
                  !string.IsNullOrWhiteSpace(win.ViewModel.ErrorText),
                "SQLite invalid-options rejection clears stale raw JSON, rows, detail and surfaces error");
            check(win.ViewModel.ProvenanceSummary.Contains("Stored InputOverlaySha256:", StringComparison.Ordinal) &&
                  !win.ViewModel.ProvenanceSummary.Contains("Report CoreOutputHash:", StringComparison.Ordinal) &&
                  !win.ViewModel.ProvenanceSummary.Contains("Report InputOverlaySha256:", StringComparison.Ordinal),
                "SQLite invalid-options rejection drops derived report hashes while preserving source provenance");
            capture(win, Path.Combine(output, "p2d_ui_rejected_cleared.png"));

            win.ViewModel.MaxPathsText = "16";
            pump();
            runBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, runBtn));
            pump();
            check(win.ViewModel.ReportStatus == "Computed" &&
                  win.ViewModel.Milestones.Count == 1 &&
                  !string.IsNullOrWhiteSpace(win.ViewModel.RawReportJson) &&
                  win.ViewModel.ErrorText is null &&
                  win.ViewModel.ProvenanceSummary.Contains("Report CoreOutputHash:", StringComparison.Ordinal),
                "SQLite report recovers cleanly after fixing invalid MaxPaths");

            // NoInput after Computed clears stale output and derived hashes
            win.ViewModel.SelectedF1Snapshot = null;
            pump();
            runBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, runBtn));
            pump();
            check(win.ViewModel.ReportStatus == "NoInput" &&
                  string.IsNullOrEmpty(win.ViewModel.RawReportJson) &&
                  win.ViewModel.Milestones.Count == 0 &&
                  win.ViewModel.SelectedMilestone is null &&
                  !win.ViewModel.ProvenanceSummary.Contains("Report CoreOutputHash:", StringComparison.Ordinal),
                "NoInput attempt after Computed leaves zero stale output or report hashes");

            string afterSha = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(plantDbPath)));
            check(beforeSha == afterSha, "Read-only F1 workbench leaves SQLite bytes untouched");
            check(!File.Exists(plantDbPath + "-wal") && !File.Exists(plantDbPath + "-shm") && !File.Exists(plantDbPath + "-journal"),
                "Read-only F1 workbench leaves zero SQLite sidecar files");

            // State 4: Multi-milestone p2c hand.json + options.json + Computed -> domain-invalid ("0") -> valid
            string? repoRoot = FindRepoRoot();
            check(repoRoot is not null, "Located repository root for P2-C hand.json fixture");
            string handPath = Path.Combine(repoRoot!, "tests", "ScheduleDesk.Scheduling.Tests", "p2c", "hand.json");
            string optPath = Path.Combine(repoRoot!, "tests", "ScheduleDesk.Scheduling.Tests", "p2c", "options.json");
            var handLoad = win.ViewModel.LoadCanonicalJsonAsync(handPath, optPath);
            WaitUntil(() => handLoad.IsCompleted && !win.ViewModel.IsBusy, pump, "hand.json load did not finish.");
            handLoad.GetAwaiter().GetResult();
            runBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, runBtn));
            pump();

            check(win.ViewModel.ReportStatus == "Computed" && win.ViewModel.Milestones.Count == 2,
                "P2-C hand.json computes two milestones M1 and M2");
            var m1 = win.ViewModel.Milestones.Single(m => m.TaskId == "M1");
            var m2 = win.ViewModel.Milestones.Single(m => m.TaskId == "M2");
            check(m1.ForecastFinishText == "2026-01-06T10:00:00+08:00" && m2.ForecastFinishText == "2026-01-07T09:00:00+08:00",
                "M1 and M2 forecast finishes match P2-C expected outputs");
            check(m1.DrivingPathsText.Contains("A -> A2 -> M1", StringComparison.Ordinal) &&
                  m1.DrivingPathsText.Contains("B -> M1", StringComparison.Ordinal) &&
                  m1.NearPathsText.Contains("X -> M1", StringComparison.Ordinal),
                "M1 displays tied driving paths and bounded near path");
            capture(win, Path.Combine(output, "p2d_ui_hand_multimilestone.png"));

            // Computed -> domain-invalid (MaxPathsText = "0") -> valid
            win.ViewModel.MaxPathsText = "0";
            pump();
            runBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, runBtn));
            pump();
            check(win.ViewModel.ReportStatus == "Rejected" &&
                  win.ViewModel.DiagnosticText.Contains("P2C_REPORT_OPTIONS", StringComparison.Ordinal) &&
                  string.IsNullOrEmpty(win.ViewModel.RawReportJson) &&
                  win.ViewModel.Milestones.Count == 0 &&
                  win.ViewModel.SelectedMilestone is null &&
                  win.ViewModel.ProvenanceSummary.Contains("Direct Canonical JSON", StringComparison.Ordinal) &&
                  !win.ViewModel.ProvenanceSummary.Contains("Report CoreOutputHash:", StringComparison.Ordinal),
                "Domain-invalid option (MaxPaths=0) clears stale JSON/hashes while preserving direct JSON source provenance");

            win.ViewModel.MaxPathsText = "16";
            pump();
            runBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, runBtn));
            pump();
            check(win.ViewModel.ReportStatus == "Computed" && win.ViewModel.Milestones.Count == 2 &&
                  !string.IsNullOrWhiteSpace(win.ViewModel.RawReportJson),
                "Direct JSON report recovers cleanly after valid MaxPaths restoration");

            // Deterministic gated-fake concurrency & stale-error regressions
            RunDeterministicConcurrencyChecks(handPath, optPath, blockedJsonPath, check, pump);

            // Reopen verification
            win.Close();
            pump();
            entry.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, entry));
            pump();
            var reopened = Application.Current.Windows.OfType<F1MilestoneReportWindow>().SingleOrDefault()
                ?? throw new Exception("Failed to reopen F1MilestoneReportWindow from visible button.");
            check(reopened.ViewModel.ReportStatus == "Empty" && reopened.ViewModel.Milestones.Count == 0,
                "Reopened F1 report window starts cleanly");
            reopened.Close();
            pump();
        }
        finally
        {
            if (win.IsLoaded) { win.Close(); pump(); }
            try { Directory.Delete(folder, recursive: true); } catch (IOException) { }
            SynchronizationContext.SetSynchronizationContext(previousContext);
        }
    }

    private static string? FindRepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "ScheduleDesk.sln")))
                return dir.FullName;
        }
        return null;
    }

    private static void WaitUntil(Func<bool> predicate, Action pump, string error)
    {
        var timer = Stopwatch.StartNew();
        while (!predicate() && timer.Elapsed < TimeSpan.FromSeconds(8))
        {
            pump();
            Thread.Sleep(10);
        }
        if (!predicate()) throw new TimeoutException(error);
        pump();
    }

    private static void RunDeterministicConcurrencyChecks(string handPath, string optPath, string blockedJsonPath,
        Action<bool, string> check, Action pump)
    {
        string handJson = File.ReadAllText(handPath);

        // 1. Reverse ordering A->B (stale A response after B computed) + selection reset provenance clear + A->B stale error
        var reader1 = new GatedSnapshotReader(handJson);
        var vm1 = new F1MilestoneReportViewModel(reader1);
        var openTask = vm1.OpenDatabaseAsync("synthetic-db-1");
        WaitUntil(() => openTask.IsCompleted, pump, "OpenDatabaseAsync did not complete.");
        openTask.GetAwaiter().GetResult();
        if (!reader1.GateAStarted.Wait(5000)) throw new TimeoutException("A did not start.");

        vm1.SelectedProject = reader1.B;
        WaitUntil(() => vm1.SelectedF1Snapshot?.ProjectId == reader1.B.ProjectId, pump, "B did not finish.");
        vm1.RunReport();
        check(vm1.ReportStatus == "Computed" && !string.IsNullOrWhiteSpace(vm1.RawReportJson),
            $"Gated fake B computes valid report before delayed A finishes (Status={vm1.ReportStatus}, Diag={vm1.DiagnosticText})");
        string? bReportJson = vm1.RawReportJson;

        reader1.GateARelease.Set();
        WaitUntil(() => !vm1.IsBusy, pump, "Delayed A did not finish.");
        check(vm1.SelectedProject == reader1.B &&
              vm1.F1Snapshots.Count == 1 &&
              vm1.F1Snapshots[0].ProjectId == reader1.B.ProjectId &&
              vm1.SelectedF1Snapshot?.ProjectId == reader1.B.ProjectId &&
              vm1.ReportStatus == "Computed" &&
              vm1.RawReportJson == bReportJson &&
              vm1.ErrorText is null &&
              vm1.ProvenanceSummary.Contains(reader1.B.ProjectId.ToString("D"), StringComparison.Ordinal),
            "Delayed stale A response does not overwrite B snapshots, provenance, or computed output");

        // Selection reset to empty project C clears stale computed output & derived report provenance immediately
        vm1.SelectedProject = reader1.C;
        check(string.IsNullOrEmpty(vm1.RawReportJson) &&
              vm1.Milestones.Count == 0 &&
              vm1.SelectedMilestone is null &&
              !vm1.ProvenanceSummary.Contains("Report CoreOutputHash:", StringComparison.Ordinal) &&
              !vm1.ProvenanceSummary.Contains(reader1.B.ProjectId.ToString("D"), StringComparison.Ordinal),
            "Switching project clears stale output and derived provenance while loading");
        WaitUntil(() => !vm1.IsBusy && vm1.ReportStatus == "NoF1Snapshots", pump, "C empty load did not finish.");

        // 2. Stale A error after B succeeds
        var errReader = new GatedSnapshotReader(handJson) { ThrowOnA = true };
        var vmErr = new F1MilestoneReportViewModel(errReader);
        var openErr = vmErr.OpenDatabaseAsync("synthetic-db-err");
        WaitUntil(() => openErr.IsCompleted, pump, "OpenDatabaseAsync(err) did not complete.");
        openErr.GetAwaiter().GetResult();
        if (!errReader.GateAStarted.Wait(5000)) throw new TimeoutException("Err A did not start.");

        vmErr.SelectedProject = errReader.B;
        WaitUntil(() => vmErr.SelectedF1Snapshot?.ProjectId == errReader.B.ProjectId, pump, "Err B did not load.");
        errReader.GateARelease.Set();
        WaitUntil(() => !vmErr.IsBusy, pump, "Delayed failing A did not finish.");
        check(vmErr.SelectedProject == errReader.B &&
              vmErr.SelectedF1Snapshot?.ProjectId == errReader.B.ProjectId &&
              vmErr.ErrorText is null &&
              vmErr.ReportStatus == "Ready" &&
              !vmErr.DiagnosticText.Contains("Stale A failure", StringComparison.Ordinal),
            "Delayed stale A exception never sets ErrorText or clears newer B selection");

        // 3. Duplicate selection A -> B -> A where first A finishes AFTER second A
        var dupReader = new GatedSnapshotReader(handJson) { GateOnlyFirstA = true };
        var vmDup = new F1MilestoneReportViewModel(dupReader);
        var openDup = vmDup.OpenDatabaseAsync("synthetic-db-dup");
        WaitUntil(() => openDup.IsCompleted, pump, "OpenDatabaseAsync(dup) did not complete.");
        openDup.GetAwaiter().GetResult();
        if (!dupReader.GateAStarted.Wait(5000)) throw new TimeoutException("First A in A->B->A did not start.");

        vmDup.SelectedProject = dupReader.B;
        WaitUntil(() => vmDup.SelectedF1Snapshot?.ProjectId == dupReader.B.ProjectId, pump, "Middle B did not finish.");
        vmDup.SelectedProject = dupReader.A;
        WaitUntil(() => vmDup.SelectedF1Snapshot?.ProjectId == dupReader.A.ProjectId && vmDup.SelectedF1Snapshot?.RevisionNumber == 99,
            pump, "Second A (Rev 99) did not finish.");

        dupReader.GateARelease.Set();
        WaitUntil(() => !vmDup.IsBusy, pump, "First A (Rev 1) did not finish.");
        check(vmDup.SelectedProject == dupReader.A &&
              vmDup.F1Snapshots.Count == 1 &&
              vmDup.SelectedF1Snapshot?.RevisionNumber == 99 &&
              vmDup.ProvenanceSummary.Contains("Rev 99", StringComparison.Ordinal),
            "Duplicate A->B->A ignores stale first A (Rev 1) after newer A (Rev 99) completed");

        // 4. Cross-source switch: delayed DB snapshot load must not overwrite newer LoadCanonicalJsonAsync
        var crossReader = new GatedSnapshotReader(handJson);
        var vmCross = new F1MilestoneReportViewModel(crossReader);
        var openCross = vmCross.OpenDatabaseAsync("synthetic-db-cross");
        WaitUntil(() => openCross.IsCompleted, pump, "OpenDatabaseAsync(cross) did not complete.");
        openCross.GetAwaiter().GetResult();
        if (!crossReader.GateAStarted.Wait(5000)) throw new TimeoutException("Cross A did not start.");

        var loadCrossJson = vmCross.LoadCanonicalJsonAsync(handPath, optPath);
        WaitUntil(() => loadCrossJson.IsCompleted, pump, "Cross JSON load did not finish.");
        loadCrossJson.GetAwaiter().GetResult();
        crossReader.GateARelease.Set();
        WaitUntil(() => !vmCross.IsBusy, pump, "Cross stale DB A did not finish.");
        check(vmCross.F1Snapshots.Count == 0 &&
              vmCross.Projects.Count == 0 &&
              vmCross.SourceLabel.Contains(Path.GetFileName(handPath), StringComparison.Ordinal) &&
              vmCross.ReportStatus == "Ready",
            "Delayed SQLite snapshot load does not overwrite newer LoadCanonicalJsonAsync source");

        // 5. Overlapping direct LoadCanonicalJsonAsync (slow blocked -> fast hand -> slow throws/finishes)
        var slowGate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var vmJsonRace = new F1MilestoneReportViewModel(new GatedSnapshotReader(handJson), async path =>
        {
            if (string.Equals(path, blockedJsonPath, StringComparison.OrdinalIgnoreCase))
                return await slowGate.Task.ConfigureAwait(false);
            return await File.ReadAllTextAsync(path).ConfigureAwait(false);
        });
        var slowLoad = vmJsonRace.LoadCanonicalJsonAsync(blockedJsonPath);
        var fastLoad = vmJsonRace.LoadCanonicalJsonAsync(handPath, optPath);
        WaitUntil(() => fastLoad.IsCompleted, pump, "Fast LoadCanonicalJsonAsync did not finish.");
        fastLoad.GetAwaiter().GetResult();

        slowGate.SetException(new IOException("Stale blocked read failure"));
        WaitUntil(() => slowLoad.IsCompleted && !vmJsonRace.IsBusy, pump, "Slow LoadCanonicalJsonAsync did not settle.");
        vmJsonRace.RunReport();
        check(vmJsonRace.SourceLabel.Contains(Path.GetFileName(handPath), StringComparison.Ordinal) &&
              vmJsonRace.ErrorText is null &&
              vmJsonRace.ReportStatus == "Computed" &&
              vmJsonRace.Milestones.Count == 2,
            "Overlapping stale LoadCanonicalJsonAsync error/response does not overwrite newer direct JSON input");
    }

    private sealed class GatedSnapshotReader : ISnapshotHistoryReader, ISnapshotHistoryReaderFactory
    {
        private readonly string canonicalJson;
        private int aCalls;

        public GatedSnapshotReader(string canonicalJson) => this.canonicalJson = canonicalJson;

        public readonly SnapshotBrowserProject A = new(Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"), "ProjectA", "Synthetic/Test", default);
        public readonly SnapshotBrowserProject B = new(Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb"), "ProjectB", "Synthetic/Test", default);
        public readonly SnapshotBrowserProject C = new(Guid.Parse("cccccccc-cccc-cccc-cccc-cccccccccccc"), "ProjectC-Empty", "Synthetic/Test", default);
        public readonly ManualResetEventSlim GateAStarted = new();
        public readonly ManualResetEventSlim GateARelease = new();
        public bool ThrowOnA { get; init; }
        public bool GateOnlyFirstA { get; init; }

        public ISnapshotHistoryReader OpenExistingReadOnly(string databasePath) => this;
        public IReadOnlyList<SnapshotBrowserProject> ListProjects() => [A, B, C];
        public IReadOnlyList<SnapshotBrowserVersion> ListVersions(Guid projectId) => [];
        public IReadOnlyList<SnapshotBrowserRun> ListRuns(Guid projectId, Guid versionId) => [];
        public SnapshotBrowserRunDetail? ReadRun(Guid projectId, Guid versionId, Guid runId) => null;

        public IReadOnlyList<F1WeeklySnapshotRecord> ListF1Snapshots(Guid projectId)
        {
            if (projectId == A.ProjectId)
            {
                int call = Interlocked.Increment(ref aCalls);
                if (!GateOnlyFirstA || call == 1)
                {
                    GateAStarted.Set();
                    if (!GateARelease.Wait(5000)) throw new TimeoutException("GateARelease timed out.");
                    if (ThrowOnA) throw new InvalidOperationException("Stale A failure");
                }
                int rev = GateOnlyFirstA && call > 1 ? 99 : 1;
                return [new(Guid.NewGuid(), projectId, Guid.Empty, 1, rev, default, default, "Asia/Shanghai", 480, "test", default, "[]", canonicalJson, "in-a", "{}", "core-a", null)];
            }
            if (projectId == C.ProjectId)
                return [];
            return [new(Guid.NewGuid(), projectId, Guid.Empty, 2, 1, default, default, "Asia/Shanghai", 480, "test", default, "[]", canonicalJson, "in-b", "{}", "core-b", null)];
        }
    }
}
