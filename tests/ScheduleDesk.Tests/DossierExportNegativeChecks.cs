using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ScheduleDesk.Application.Mspdi;

internal static partial class DossierExportNegativeChecks
{
    public static int Run()
    {
        string fixture = Path.Combine(AppContext.BaseDirectory, "Assets", "Mspdi", "DecisionDossier", "mapping-gate-basic.xml");
        var result = new MspdiXmlPreflightReader().ReadAsync(fixture).GetAwaiter().GetResult();
        byte[] first = MspdiDecisionDossierWriter.CreateJson(result);
        byte[] second = MspdiDecisionDossierWriter.CreateJson(result);
        using var json = JsonDocument.Parse(first);
        var root = json.RootElement;
        if (!first.SequenceEqual(second) || root.GetProperty("approved").GetBoolean() || root.GetProperty("executable").GetBoolean() ||
            root.GetProperty("decisions").EnumerateArray().Any(d => d.GetProperty("approvalStatus").GetString() != "Unreviewed"))
            throw new InvalidOperationException("D01 dossier determinism or approval state failed.");
        Console.WriteLine("DOSSIER_CASE D01 PASS");
        string dir = Path.Combine(Path.GetTempPath(), "ScheduleDesk-Dossier-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string dest = Path.Combine(dir, "result.json");
        MspdiDecisionDossierWriter.WriteNewAsync(dest, result).GetAwaiter().GetResult();
        if (!File.ReadAllBytes(dest).SequenceEqual(first) || Directory.GetFiles(dir, "*.tmp").Length != 0) throw new Exception("D02 output mismatch");
        Console.WriteLine("DOSSIER_CASE D02 PASS");
        try { MspdiDecisionDossierWriter.WriteNewAsync(dest, result).GetAwaiter().GetResult(); throw new Exception("D03 overwrite accepted"); } catch (IOException) { }
        if (!File.ReadAllBytes(dest).SequenceEqual(first)) throw new Exception("D03 output changed");
        Console.WriteLine("DOSSIER_CASE D03 PASS");
        byte[] before = File.ReadAllBytes(fixture);
        foreach (var path in new[] { fixture, Path.Combine(Path.GetDirectoryName(fixture)!, ".", Path.GetFileName(fixture)) })
            try { MspdiDecisionDossierWriter.WriteNewAsync(path, result).GetAwaiter().GetResult(); throw new Exception("D04 source accepted"); } catch (IOException) { }
        if (!File.ReadAllBytes(fixture).SequenceEqual(before)) throw new Exception("D04 source changed");
        Console.WriteLine("DOSSIER_CASE D04 PASS");
        foreach (string ext in new[] { ".db", ".sqlite", ".sqlite3" })
        {
            string db = Path.Combine(dir, "test" + ext);
            try { MspdiDecisionDossierWriter.WriteNewAsync(db, result).GetAwaiter().GetResult(); throw new Exception("D05 database accepted"); } catch (IOException) { }
            if (File.Exists(db)) throw new Exception("D05 database created");
        }
        Console.WriteLine("DOSSIER_CASE D05 PASS");
        using var cts = new CancellationTokenSource(); cts.Cancel();
        string cancelled = Path.Combine(dir, "cancel.json");
        try { MspdiDecisionDossierWriter.WriteNewAsync(cancelled, result, cts.Token).GetAwaiter().GetResult(); throw new Exception("D06 cancel ignored"); } catch (OperationCanceledException) { }
        if (File.Exists(cancelled) || Directory.GetFiles(dir, "*.tmp").Length != 0) throw new Exception("D06 residue");
        Console.WriteLine("DOSSIER_CASE D06 PASS");
        // Run the headless async scenarios off the STA entry thread to avoid synchronous
        // waits on a captured WPF DispatcherSynchronizationContext.
        Task.Run(() => RunRemainingAsync(result, fixture, dir)).GetAwaiter().GetResult();
        Console.WriteLine("DOSSIER_NEGATIVE_MATRIX_COMPLETE PASS 12/12");
        return 0;
    }
}
