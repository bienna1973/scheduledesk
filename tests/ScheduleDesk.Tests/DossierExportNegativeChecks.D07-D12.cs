using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ScheduleDesk.Application.Mspdi;

internal static partial class DossierExportNegativeChecks
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(8);

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    private static string CaseDirectory(string baseDir, string name)
    {
        string dir = Path.Combine(baseDir, name);
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void CheckNoStaging(string dir, string caseId) =>
        Check(!Directory.EnumerateFiles(dir, "*.tmp", SearchOption.TopDirectoryOnly).Any(), caseId + " temporary file left behind");

    private static TaskCompletionSource<bool> Gate() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    public static async Task RunRemainingAsync(MspdiPreflightResult source, string fixture, string root)
    {
        // D07: cancellation after REAL bytes have been written to staging and flushed.
        {
            string dir = CaseDirectory(root, "D07");
            string dest = Path.Combine(dir, "cancel.json");
            bool observedPartial = false;
            using var cts = new CancellationTokenSource();
            try
            {
                await MspdiDecisionDossierWriter.WriteNewWithStagingHookAsync(dest, source, (stage, _) =>
                {
                    observedPartial = new FileInfo(stage).Length > 0;
                    Check(observedPartial, "D07 did not write staging bytes before cancellation");
                    cts.Cancel();
                    return Task.CompletedTask;
                }, cts.Token).WaitAsync(Timeout).ConfigureAwait(false);
                throw new InvalidOperationException("D07 cancellation ignored");
            }
            catch (OperationCanceledException) { /* expected only after the probe */ }
            Check(observedPartial && !File.Exists(dest), "D07 partial final file");
            CheckNoStaging(dir, "D07");
            Console.WriteLine("DOSSIER_CASE D07 PASS");
        }

        // D08: controlled exception AFTER nonzero staging bytes exist.
        {
            string dir = CaseDirectory(root, "D08");
            string dest = Path.Combine(dir, "error.json");
            bool observedPartial = false;
            const string Marker = "D08_INJECTED_AFTER_STAGING_FLUSH";
            try
            {
                await MspdiDecisionDossierWriter.WriteNewWithStagingHookAsync(dest, source, (stage, _) =>
                {
                    observedPartial = new FileInfo(stage).Length > 0;
                    Check(observedPartial, "D08 did not write staging bytes before injected failure");
                    throw new IOException(Marker);
                }).WaitAsync(Timeout).ConfigureAwait(false);
                throw new InvalidOperationException("D08 fault ignored");
            }
            catch (IOException ex) when (ex.Message == Marker) { }
            Check(observedPartial && !File.Exists(dest), "D08 partial final file");
            CheckNoStaging(dir, "D08");
            Console.WriteLine("DOSSIER_CASE D08 PASS");
        }

        // D09: ViewModel must reject a second export while the first is deliberately paused.
        {
            string dir = CaseDirectory(root, "D09");
            string firstPath = Path.Combine(dir, "first.json");
            string secondPath = Path.Combine(dir, "second.json");
            var entered = Gate(); var release = Gate();
            async Task PausedWriter(string path, MspdiPreflightResult snapshot, CancellationToken ct)
            {
                entered.TrySetResult(true);
                await release.Task.WaitAsync(ct).ConfigureAwait(false);
                await MspdiDecisionDossierWriter.WriteNewAsync(path, snapshot, ct).ConfigureAwait(false);
            }
            using var vm = new MspdiPreflightViewModel(dossierWriter: PausedWriter);
            await vm.LoadFileAsync(fixture).WaitAsync(Timeout).ConfigureAwait(false);
            Check(vm.Result is not null, "D09 fixture preflight failed");
            Task first = vm.ExportDecisionDossierAsync(firstPath);
            await entered.Task.WaitAsync(Timeout).ConfigureAwait(false);
            Check(!vm.ExportDossierEnabled, "D09 export action still enabled while writing");
            await vm.ExportDecisionDossierAsync(secondPath).WaitAsync(Timeout).ConfigureAwait(false);
            Check(!File.Exists(secondPath), "D09 parallel export was accepted");
            release.TrySetResult(true);
            await first.WaitAsync(Timeout).ConfigureAwait(false);
            Check(File.Exists(firstPath) && vm.ExportDossierEnabled, "D09 first export did not recover");
            Console.WriteLine("DOSSIER_CASE D09 PASS");
        }

        // D10: reject source switching while export is active; allow it after export ends.
        {
            string dir = CaseDirectory(root, "D10");
            string dest = Path.Combine(dir, "before-switch.json");
            var entered = Gate(); var release = Gate();
            async Task PausedWriter(string path, MspdiPreflightResult snapshot, CancellationToken ct)
            {
                entered.TrySetResult(true);
                await release.Task.WaitAsync(ct).ConfigureAwait(false);
                await MspdiDecisionDossierWriter.WriteNewAsync(path, snapshot, ct).ConfigureAwait(false);
            }
            using var vm = new MspdiPreflightViewModel(dossierWriter: PausedWriter);
            await vm.LoadFileAsync(fixture).WaitAsync(Timeout).ConfigureAwait(false);
            var original = vm.Result;
            Check(original is not null, "D10 fixture preflight failed");
            Task exporting = vm.ExportDecisionDossierAsync(dest);
            await entered.Task.WaitAsync(Timeout).ConfigureAwait(false);
            await vm.LoadFileAsync(Path.Combine(dir, "does-not-exist.xml")).WaitAsync(Timeout).ConfigureAwait(false);
            Check(ReferenceEquals(original, vm.Result), "D10 source changed during export");
            release.TrySetResult(true);
            await exporting.WaitAsync(Timeout).ConfigureAwait(false);
            Check(File.Exists(dest) && ReferenceEquals(original, vm.Result), "D10 exported wrong source");
            await vm.LoadFileAsync(Path.Combine(dir, "does-not-exist.xml")).WaitAsync(Timeout).ConfigureAwait(false);
            Check(vm.Result is null, "D10 source did not change after export was released");
            Console.WriteLine("DOSSIER_CASE D10 PASS");
        }

        // D11: Writer failure must be observed by ViewModel and restore the export action.
        // D12: a later retry must succeed and clear the earlier failure message.
        {
            string dir = CaseDirectory(root, "D11-D12");
            string failingPath = Path.Combine(dir, "failing.json");
            string retryPath = Path.Combine(dir, "retry.json");
            int calls = 0;
            async Task FailOnce(string path, MspdiPreflightResult snapshot, CancellationToken ct)
            {
                if (Interlocked.Increment(ref calls) == 1) throw new IOException("D11_INJECTED_WRITE_FAILURE");
                await MspdiDecisionDossierWriter.WriteNewAsync(path, snapshot, ct).ConfigureAwait(false);
            }
            using var vm = new MspdiPreflightViewModel(dossierWriter: FailOnce);
            await vm.LoadFileAsync(fixture).WaitAsync(Timeout).ConfigureAwait(false);
            Check(vm.Result is not null, "D11 fixture preflight failed");
            await vm.ExportDecisionDossierAsync(failingPath).WaitAsync(Timeout).ConfigureAwait(false);
            Check(vm.ErrorText is not null && vm.ErrorText.Contains("D11_INJECTED_WRITE_FAILURE", StringComparison.Ordinal) &&
                  !File.Exists(failingPath) && vm.ExportDossierEnabled, "D11 writer failure was not surfaced/recovered");
            Console.WriteLine("DOSSIER_CASE D11 PASS");
            await vm.ExportDecisionDossierAsync(retryPath).WaitAsync(Timeout).ConfigureAwait(false);
            Check(File.Exists(retryPath) && vm.ErrorText is null && vm.ExportDossierEnabled && calls == 2,
                "D12 retry did not clear stale error or produce output");
            Console.WriteLine("DOSSIER_CASE D12 PASS");
        }
    }
}
