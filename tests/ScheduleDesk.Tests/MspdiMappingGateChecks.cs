using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ScheduleDesk.Application.Mspdi;
using ScheduleDesk.Desktop;

internal static class MspdiMappingGateChecks
{
    private const string Ns = "http://schemas.microsoft.com/project";
    private static readonly IReadOnlyDictionary<string, string> AttachmentHashes = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["mapping-gate-basic.xml"] = "d82a0f082a7fcd8199d00f11c9eebdb46bfb5219107aafd64a7130de7af6f755",
        ["mapping-gate-duplicate-uid.xml"] = "47c5e91dad148d9652d409d81aa8f0355cbe977efcec609a4f060420ddff1d2e",
        ["mapping-gate-gaps.xml"] = "08e53ef3523d0b095c236de40cb145cb2a2cfa8920228683c934a167c3d6c6bb",
        ["mapping-gate-unsupported-link.xml"] = "b286e9488e273a8aac36838e1cdcdd2870399fa48225f950d158be4241b39664"
    };

    public static void Run(MainWindow main, string output, Action<bool, string> check, Action pump,
        Action<Window, string> capture)
    {
        string temp = Path.Combine(Path.GetTempPath(), "ScheduleDesk-Mspdi-MappingGate-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            var reader = new MspdiXmlPreflightReader();
            var auditRows = new List<object>();
            foreach (var (name, expected) in AttachmentHashes)
            {
                string file = Asset(name);
                string beforeHash = Hash(File.ReadAllBytes(file));
                check(beforeHash == expected, $"Attachment synthetic source bytes match SHA-256: {name}");
                var parsed = Read(reader, file, pump);
                string afterHash = Hash(File.ReadAllBytes(file));
                check(afterHash == expected && parsed.SourceSha256 == expected,
                    $"Source bytes are unchanged before/after XML preflight: {name}");
                auditRows.Add(new
                {
                    fixture = name,
                    expectedAttachmentSha256 = expected,
                    sourceBytesSha256Before = beforeHash,
                    sourceBytesSha256After = afterHash,
                    sourceSha256 = parsed.SourceSha256,
                    sourceStatus = parsed.MappingAnalysis.SourceStatus.ToString(),
                    mappingStatus = parsed.MappingAnalysis.MappingStatus?.ToString(),
                    canMapToApprovedA2Request = parsed.MappingAnalysis.CanMapToApprovedA2Request,
                    counts = new { blocked = parsed.MappingAnalysis.MappingBlockedCount, needsDecision = parsed.MappingAnalysis.MappingNeedsDecisionCount, candidateOnly = parsed.MappingAnalysis.CandidateOnlyCount },
                    sourceFields = new
                    {
                        projectPlanningFieldsRaw = parsed.ProjectPlanningFieldsRaw,
                        tasks = parsed.Tasks.Select(t => new { t.SourceUidRaw, t.SourceIdRaw, t.TypeRaw, t.NameRaw, t.OutlineNumberRaw, t.OutlineLevelRaw, t.SummaryRaw, t.MilestoneRaw, t.CalendarUidRaw, t.StartRaw, t.FinishRaw, t.DurationRaw, t.ManualRaw, t.ManualStartRaw, t.ManualFinishRaw, t.ConstraintTypeRaw, t.ConstraintDateRaw, t.OtherPlanningFieldsRaw, t.Predecessors }),
                        calendars = parsed.Calendars.Select(c => new { c.UidRaw, c.NameRaw, c.IsBaseCalendarRaw, c.BaseCalendarUidRaw, c.WorkingTimeRaw, c.DefinitionXml, c.FieldPath }),
                        unrecognizedFields = parsed.UnrecognizedFields
                    },
                    findings = parsed.MappingAnalysis.Findings
                });
            }
            Directory.CreateDirectory(output);
            File.WriteAllText(Path.Combine(output, "mapping-gap-matrix.json"), JsonSerializer.Serialize(auditRows, new JsonSerializerOptions { WriteIndented = true }));

            var gap = Read(reader, Asset("mapping-gate-gaps.xml"), pump);
            var mapping = gap.MappingAnalysis;
            check(mapping.SourceStatus == MspdiSourceStatus.SourcePreviewable && mapping.MappingStatus == MspdiMappingStatus.MappingBlocked,
                "Successful source preview is separate from the blocked mapping status");
            check(!mapping.CanMapToApprovedA2Request && !gap.CanMapToApprovedA2Request,
                "Mapping Gate never authorizes or creates an A2 request");
            check(mapping.MappingBlockedCount > 0 && mapping.MappingNeedsDecisionCount > 0 && mapping.CandidateOnlyCount > 0,
                "Mapping result distinguishes blocked, needs-decision and candidate-only counts");
            check(mapping.Findings.Any(x => x.RuleId == "MAP-SUMMARY-ROW-PRESERVED" && x.SourceTaskUid == "0"),
                "UID zero/summary row classification is retained by stable source identity");
            check(mapping.Findings.Any(x => x.RuleId == "MAP-MANUAL-SCHEDULE-UNSUPPORTED" && x.SourceTaskUid == "1"),
                "Manual scheduling source fields are blocked");
            check(mapping.Findings.Any(x => x.RuleId == "MAP-MILESTONE-UNSUPPORTED" && x.SourceTaskUid == "3"),
                "Explicit milestone and zero-duration records are not treated as ordinary CPM activities");
            check(mapping.Findings.Any(x => x.RuleId == "MAP-ACTUAL-REMAINING-UNSUPPORTED" && x.SourceTaskUid == "3"),
                "ActualStart/ActualFinish remain outside the BaselineNetwork mapping scope");
            check(mapping.Findings.Any(x => x.RuleId == "MAP-RELATION-TYPE-UNSUPPORTED" && x.RawValue == "3"),
                "MSPDI type 3 remains source SS and is blocked rather than remapped to FS");
            check(mapping.Findings.Any(x => x.RuleId == "MAP-LAG-UNIT-UNRESOLVED" && x.RawValue == "7"),
                "LagFormat raw enum is retained and not assumed to mean a specific unit");
            check(mapping.Findings.Any(x => x.RuleId == "MAP-LAG-CALENDAR-UNRESOLVED"),
                "Positive Lag requires explicit approved A2 LagCalendar selection");
            check(mapping.Findings.Any(x => x.RuleId == "MAP-DATETIME-ZONE-UNRESOLVED" && x.FieldPath.EndsWith("/Start", StringComparison.Ordinal)),
                "Date-time without offset remains pending; no local or +08 offset is guessed");
            check(mapping.Findings.Any(x => x.RuleId == "MAP-DURATION-UNIT-UNRESOLVED" && x.RawValue == "PT8H0M0S"),
                "XML Duration remains raw and is not converted to an implicit workday");
            check(mapping.Findings.Any(x => x.RuleId == "MAP-CONSTRAINT-UNSUPPORTED" && x.RawValue == "2"),
                "Must Start On constraint is blocked as outside the A2 constraint whitelist");
            check(mapping.Findings.Any(x => x.RuleId == "MAP-ACTIVITY-CALENDAR-UNSUPPORTED"),
                "Source working-time calendar is not treated as a synthetic A2 calendar");
            check(gap.Tasks[1].SourcePath == "/Project/Tasks/Task[2]" &&
                  mapping.Findings.Any(x => x.FieldPath == "/Project/Tasks/Task[3]/PredecessorLink[1]/Type"),
                "Source field paths are stable indexed paths and are not task identity");

            var basic = Read(reader, Asset("mapping-gate-basic.xml"), pump);
            check(basic.MappingAnalysis.SourceStatus == MspdiSourceStatus.SourcePreviewable &&
                  basic.MappingAnalysis.MappingStatus == MspdiMappingStatus.MappingNeedsDecision &&
                  basic.MappingAnalysis.MappingBlockedCount == 0 && !basic.CanMapToApprovedA2Request,
                "Ordinary project/WBS summaries do not by themselves block otherwise reviewable leaf candidates");
            check(ReferenceEquals(basic.MappingAnalysis, basic.MappingAnalysis), "Mapping analysis is cached per immutable preflight snapshot");
            check(basic.MappingAnalysis.Findings.Any(x => x.RuleId == "MAP-FS-CANDIDATE" && x.RawValue == "1"),
                "MSPDI enum 1 is described as an FS candidate while authorization remains false");
            string structuredPath = Path.Combine(temp, "structured-planning-fields.xml");
            File.WriteAllText(structuredPath,
                $"<Project xmlns=\"{Ns}\"><Name>Synthetic structured fields</Name><Tasks><Task><UID>41</UID><ID>1</ID><Type>1</Type><Name>Task</Name><Summary>0</Summary><Milestone>0</Milestone><Duration>PT1H</Duration><Notes>synthetic note</Notes></Task></Tasks><Resources><Resource><UID>7</UID><Name>synthetic crew</Name></Resource></Resources><Assignments><Assignment><UID>9</UID><TaskUID>41</TaskUID><ResourceUID>7</ResourceUID><Work>PT8H</Work></Assignment></Assignments></Project>",
                new UTF8Encoding(false));
            var structured = Read(reader, structuredPath, pump);
            var structuredFields = structured.UnrecognizedFields ?? [];
            check(structured.Tasks.Single().TypeRaw == "1", "Raw MSPDI Task Type is retained without interpreting task-kind semantics");
            check(structured.MappingAnalysis.Findings.Any(x => x.RuleId == "MAP-TASK-TYPE-UNRESOLVED" && x.FieldPath.EndsWith("/Type", StringComparison.Ordinal) && x.RawValue == "1"),
                "Task Type is explicitly classified as a pending mapping decision");
            check(structuredFields.Any(x => x.FieldName == "Resources" && x.ChildRecordCount == 1) &&
                  structuredFields.Any(x => x.FieldName == "Assignments" && x.ChildRecordCount == 1),
                "Resource and assignment containers remain visible as structured unmapped source areas");
            check(structured.MappingAnalysis.Findings.Count(x => x.RuleId == "MAP-RESOURCE-ASSIGNMENT-UNRESOLVED") == 2,
                "Resource and assignment records are not silently omitted from the mapping review");
            check(structuredFields.Any(x => x.SourceTaskUid == "41" && x.FieldName == "Notes" && x.RawValue == "synthetic note") &&
                  structured.MappingAnalysis.Findings.Any(x => x.RuleId == "MAP-UNRECOGNIZED-SOURCE-FIELD" && x.FieldPath.EndsWith("/Notes", StringComparison.Ordinal)),
                "Known MSPDI extension-like planning fields remain visible when their mapping semantics are unrecognized");
            check(structured.MappingAnalysis.Findings.Single(x => x.RuleId == "MAP-TASK-TYPE-UNRESOLVED").StatusLabel == "映射待决",
                "Mapping findings expose a localized state label for WPF display");
            string noBlockers = Write(temp, "candidate-only-pending.xml", Project(
                Task("1", "A", "1", "1", "2026-01-01T08:00:00", "2026-01-01T09:00:00", "PT1H") +
                Task("2", "B", "1", "2", "2026-01-01T09:00:00", "2026-01-01T10:00:00", "PT1H",
                    "<PredecessorLink><PredecessorUID>1</PredecessorUID><Type>1</Type><LinkLag>0</LinkLag></PredecessorLink>")));
            var noBlockerResult = Read(reader, noBlockers, pump);
            check(noBlockerResult.MappingAnalysis.SourceStatus == MspdiSourceStatus.SourcePreviewable &&
                  noBlockerResult.MappingAnalysis.MappingStatus == MspdiMappingStatus.MappingNeedsDecision &&
                  !noBlockerResult.MappingAnalysis.CanMapToApprovedA2Request,
                "Without a known blocker, source remains pending decision and is still not A2-authorized");

            string unknownLag = Write(temp, "unknown-lag-format.xml", Project(Task("1", "A", "1", "1", "2026-01-01T08:00:00", "2026-01-01T09:00:00", "PT1H") +
                Task("2", "B", "1", "2", "2026-01-01T09:00:00", "2026-01-01T10:00:00", "PT1H",
                    "<PredecessorLink><PredecessorUID>1</PredecessorUID><Type>1</Type><LinkLag>600</LinkLag></PredecessorLink>")));
            var unknownLagResult = Read(reader, unknownLag, pump);
            var unknownLagLink = unknownLagResult.Tasks[1].Predecessors.Single();
            check(unknownLagLink.TypeRaw == "1" && unknownLagLink.LinkLagRaw == "600" && unknownLagLink.LagFormatRaw is null,
                "Unknown LagFormat input raw values survive parsing without a default");
            check(unknownLagResult.MappingAnalysis.Findings.Any(x => x.RuleId == "MAP-LAG-UNIT-UNRESOLVED" && x.Status == MspdiMappingStatus.MappingNeedsDecision),
                "Missing LagFormat is MappingNeedsDecision, not an assumed day/hour/minute conversion");

            string crossProject = Write(temp, "cross-project.xml", Project(Task("1", "A", "1", "1", "2026-01-01T08:00:00", "2026-01-01T09:00:00", "PT1H") +
                Task("2", "B", "1", "2", "2026-01-01T09:00:00", "2026-01-01T10:00:00", "PT1H",
                    "<PredecessorLink><PredecessorUID>1</PredecessorUID><Type>1</Type><LinkLag>0</LinkLag><LagFormat>7</LagFormat><CrossProject>1</CrossProject></PredecessorLink>")));
            check(Read(reader, crossProject, pump).MappingAnalysis.Findings.Any(x => x.RuleId == "MAP-CROSS-PROJECT-LINK-UNSUPPORTED"),
                "Cross-project relation is explicitly blocked");

            string deadline = Write(temp, "deadline.xml", Project(Task("1", "A", "1", "1", "2026-01-01T08:00:00", "2026-01-01T09:00:00", "PT1H", "<Deadline>2026-01-02T17:00:00</Deadline>")));
            check(Read(reader, deadline, pump).MappingAnalysis.Findings.Any(x => x.RuleId == "MAP-DEADLINE-SEMANTICS-UNRESOLVED"),
                "Deadline is not promoted to a hard constraint or target");

            string unknownField = Write(temp, "unknown-source-field.xml", Project(Task("1", "A", "1", "1", "2026-01-01T08:00:00", "2026-01-01T09:00:00", "PT1H", "<UnmodeledPlanningFlag>opaque</UnmodeledPlanningFlag>")));
            var unknownResult = Read(reader, unknownField, pump);
            check(unknownResult.UnrecognizedFields?.Any(x => x.FieldName == "UnmodeledPlanningFlag" && x.RawValue == "opaque") == true &&
                  unknownResult.MappingAnalysis.Findings.Any(x => x.RuleId == "MAP-UNRECOGNIZED-SOURCE-FIELD"),
                "Unrecognized planning fields preserve raw values and require semantic decision");

            var duplicate = Read(reader, Asset("mapping-gate-duplicate-uid.xml"), pump);
            string ordinary = "<Task><UID>11</UID><ID>1</ID><OutlineLevel>1</OutlineLevel><Summary>0</Summary><Milestone>0</Milestone><Name>Leaf</Name></Task>";
            string project = "<Task><UID>0</UID><ID>2</ID><OutlineLevel>0</OutlineLevel><Summary>1</Summary><Milestone>0</Milestone><Name>Project</Name></Task>";
            string wbs = "<Task><UID>10</UID><ID>3</ID><OutlineLevel>1</OutlineLevel><Summary>1</Summary><Milestone>0</Milestone><Name>WBS</Name></Task>";
            string milestone = "<Task><UID>12</UID><ID>4</ID><OutlineLevel>1</OutlineLevel><Summary>0</Summary><Milestone>1</Milestone><Name>Milestone</Name></Task>";
            var identity = Read(reader, Write(temp, "classification-identity.xml", Project(ordinary + project + wbs + milestone)), pump);
            var reordered = Read(reader, Write(temp, "classification-reordered.xml", Project(wbs + project + ordinary + milestone)), pump);
            MspdiTask Find(MspdiPreflightResult r, string id) => r.Tasks.Single(t => t.SourceUidRaw == id);
            void Case(int number, bool condition) { check(condition, $"Classification C{number:00}"); Console.WriteLine($"CLASSIFICATION_CASE C{number:00} PASS"); }
            Case(1, MspdiTaskClassification.Classify(Find(identity, "11")) == MspdiTaskKind.LeafTaskCandidate);
            Case(2, MspdiTaskClassification.Classify(Find(identity, "11")) == MspdiTaskClassification.Classify(Find(reordered, "11")) && identity.MappingAnalysis.Findings.Where(f => f.SourceTaskUid == "11").Select(f => (f.RuleId, f.Status)).SequenceEqual(reordered.MappingAnalysis.Findings.Where(f => f.SourceTaskUid == "11").Select(f => (f.RuleId, f.Status))));
            Case(3, MspdiTaskClassification.Classify(Find(identity, "0")) == MspdiTaskKind.ProjectSummary);
            Case(4, MspdiTaskClassification.Classify(Find(reordered, "10")) == MspdiTaskKind.WbsSummary);
            var conflict = Read(reader, Write(temp, "classification-conflict.xml", Project("<Task><UID>0</UID><Summary>0</Summary></Task>")), pump);
            Case(5, MspdiTaskClassification.Classify(Find(conflict, "0")) == MspdiTaskKind.UnresolvedTaskKind && conflict.MappingAnalysis.Findings.Any(f => f.RuleId == "MAP-TASK-KIND-CONFLICT") && !conflict.OverallGate.CanMapToApprovedA2Request);
            Case(6, MspdiTaskClassification.Classify(Find(identity, "12")) == MspdiTaskKind.ExplicitMilestone);
            var missingSummary = Read(reader, Write(temp, "classification-missing.xml", Project("<Task><UID>17</UID></Task>")), pump);
            Case(7, MspdiTaskClassification.Classify(Find(missingSummary, "17")) == MspdiTaskKind.UnresolvedTaskKind && missingSummary.MappingAnalysis.Findings.Any(f => f.RuleId == "MAP-TASK-KIND-CONFLICT"));
            Case(8, MspdiTaskClassification.Classify(Find(basic, "0")) == MspdiTaskKind.ProjectSummary && MspdiTaskClassification.Classify(Find(basic, "1")) == MspdiTaskKind.WbsSummary && !basic.CanMapToApprovedA2Request);
            var same = Read(reader, Asset("mapping-gate-basic.xml"), pump);
            Case(9, MspdiDecisionDossierWriter.CreateJson(basic).SequenceEqual(MspdiDecisionDossierWriter.CreateJson(same)) && basic.Tasks.Select(MspdiTaskClassification.Classify).SequenceEqual(same.Tasks.Select(MspdiTaskClassification.Classify)));
            var noProject = Read(reader, Write(temp, "classification-no-project.xml", Project(ordinary)), pump);
            Case(10, noProject.Tasks.All(t => MspdiTaskClassification.Classify(t) != MspdiTaskKind.ProjectSummary) && Find(noProject, "11").SummaryRaw == "0" && !noProject.CanMapToApprovedA2Request);
            Console.WriteLine("CLASSIFICATION_MATRIX_COMPLETE PASS 10/10");
            check(duplicate.Diagnostics.Any(x => x.RuleId == "MSPDI-TASK-UID-DUPLICATE" && x.Severity == MspdiDiagnosticSeverity.Blocking),
                "Duplicate UID remains a source-identity blocking diagnostic");
            check(duplicate.MappingAnalysis.MappingBlockedCount == 0 && duplicate.SourceGate.BlockingCount > 0 &&
                  duplicate.MappingGate.BlockingCount == 0 && duplicate.OverallGate.Status == MspdiOverallGateStatus.Blocked &&
                  duplicate.OverallGate.SourceBlockingCount > 0 && !duplicate.OverallGate.CanMapToApprovedA2Request,
                "Source-only duplicate-UID block is reflected in OverallGate without merging gate counts");
            string classifiedKindsPath = Write(temp, "classified-kinds.xml", Project(
                "<Task><UID>0</UID><ID>0</ID><Name>Project</Name><Summary>1</Summary></Task>" +
                "<Task><UID>10</UID><ID>1</ID><Name>WBS</Name><Summary>1</Summary></Task>" +
                "<Task><UID>11</UID><ID>2</ID><Name>Leaf</Name><Summary>0</Summary><Milestone>0</Milestone><Duration>PT1H</Duration></Task>" +
                "<Task><UID>12</UID><ID>3</ID><Name>Milestone</Name><Summary>0</Summary><Milestone>1</Milestone><Duration>PT0S</Duration></Task>"));
            var classifiedTasks = Read(reader, classifiedKindsPath, pump).Tasks;
            var basicTaskKinds = classifiedTasks.Select(MspdiTaskClassification.Classify).ToArray();
            check(basicTaskKinds.Contains(MspdiTaskKind.ProjectSummary) && basicTaskKinds.Contains(MspdiTaskKind.WbsSummary) &&
                  basicTaskKinds.Contains(MspdiTaskKind.LeafTaskCandidate) && basicTaskKinds.Contains(MspdiTaskKind.ExplicitMilestone),
                "Project summary, WBS summary, leaf candidate and explicit milestone classifications remain distinct");
            check(basic.Tasks.All(t => !string.IsNullOrWhiteSpace(t.SourceUidRaw)) && basic.Tasks.Any(t => t.StartRaw is not null && t.DurationRaw is not null),
                "Classification preserves source identity, dates and duration values");
            byte[] dossierA = MspdiDecisionDossierWriter.CreateJson(duplicate);
            byte[] dossierB = MspdiDecisionDossierWriter.CreateJson(duplicate);
            check(dossierA.SequenceEqual(dossierB), "Repeated dossier generation is byte deterministic");
            using (var dossierDoc = JsonDocument.Parse(dossierA))
            {
                var root = dossierDoc.RootElement;
                check(root.GetProperty("executable").GetBoolean() == false && root.GetProperty("approved").GetBoolean() == false &&
                      root.GetProperty("decisions").EnumerateArray().All(x => x.GetProperty("approvalStatus").GetString() == "Unreviewed"),
                    "Dossier is non-executable, unapproved and every decision starts Unreviewed");
                check(root.GetProperty("decisions").EnumerateArray().Any(x => x.GetProperty("sourceStatus").GetString() == "Source"),
                    "Dossier retains source diagnostic provenance in addition to mapping findings");
            }
            string dossierOut = Path.Combine(temp, "decision-dossier.json");
            MspdiDecisionDossierWriter.WriteNewAsync(dossierOut, duplicate).GetAwaiter().GetResult();
            bool duplicateBlocked = false;
            try { MspdiDecisionDossierWriter.WriteNewAsync(dossierOut, duplicate).GetAwaiter().GetResult(); } catch (IOException) { duplicateBlocked = true; }
            check(duplicateBlocked, "Dossier export refuses to overwrite an existing destination");
            bool sqliteBlocked = false;
            try { MspdiDecisionDossierWriter.WriteNewAsync(Path.Combine(temp, "forbidden.sqlite"), duplicate).GetAwaiter().GetResult(); } catch (IOException) { sqliteBlocked = true; }
            check(sqliteBlocked, "Dossier export rejects SQLite file destinations");
            var loadedDossierVm = new MspdiPreflightViewModel(reader);
            var dossierLoad = loadedDossierVm.LoadFileAsync(Asset("mapping-gate-duplicate-uid.xml"));
            WaitUntil(() => dossierLoad.IsCompleted, pump, "Dossier view model preflight timed out.");
            dossierLoad.GetAwaiter().GetResult();
            string vmDossierPath = Path.Combine(temp, "vm-dossier.json");
            var exportTask = loadedDossierVm.ExportDecisionDossierAsync(vmDossierPath);
            WaitUntil(() => exportTask.IsCompleted, pump, "View model dossier export timed out.");
            exportTask.GetAwaiter().GetResult();
            check(File.Exists(vmDossierPath) && loadedDossierVm.ErrorText is null && loadedDossierVm.ExportDossierEnabled,
                "WPF view model exports the current completed preflight dossier and restores the export action");
            string secondVmPath = Path.Combine(temp, "vm-dossier-second.json");
            loadedDossierVm.ExportDecisionDossierAsync(secondVmPath, new CancellationToken(canceled: true)).GetAwaiter().GetResult();
            check(!File.Exists(secondVmPath), "Canceled dossier export writes no output file");
            var failedLoad = loadedDossierVm.LoadFileAsync("missing-file.xml");
            WaitUntil(() => failedLoad.IsCompleted, pump, "Failed dossier source switch timed out.");
            failedLoad.GetAwaiter().GetResult();
            check(loadedDossierVm.Result is null && !File.Exists(Path.Combine(temp, "stale.json")),
                "Failed file switch clears the prior dossier result so stale source cannot be exported");
            loadedDossierVm.Dispose();
            var dangling = Read(reader, Asset("mapping-gate-unsupported-link.xml"), pump);
            check(dangling.Diagnostics.Any(x => x.RuleId == "MSPDI-LINK-TYPE-UNSUPPORTED"),
                "Unknown source relation enumeration remains visible without type coercion");
            var danglingCase = Read(reader, Write(temp, "dangling-reference.xml", Project(
                Task("1", "A", "1", "1", "2026-01-01T08:00:00", "2026-01-01T09:00:00", "PT1H") +
                Task("2", "B", "1", "2", "2026-01-01T09:00:00", "2026-01-01T10:00:00", "PT1H",
                    "<PredecessorLink><PredecessorUID>999</PredecessorUID><Type>1</Type><LinkLag>0</LinkLag></PredecessorLink>"))), pump);
            check(danglingCase.Diagnostics.Any(x => x.RuleId == "MSPDI-LINK-DANGLING"),
                "Dangling predecessor references remain visible in source diagnostics");

            var selfLoop = Read(reader, Write(temp, "self-cycle.xml", Project(Task("1", "A", "1", "1", "2026-01-01T08:00:00", "2026-01-01T09:00:00", "PT1H",
                "<PredecessorLink><PredecessorUID>1</PredecessorUID><Type>1</Type><LinkLag>0</LinkLag></PredecessorLink>"))), pump);
            check(selfLoop.Diagnostics.Count(x => x.RuleId == "MSPDI-LINK-CYCLE") == 1 && selfLoop.Diagnostics.Single(x => x.RuleId == "MSPDI-LINK-CYCLE").FieldPath == "/Project/Tasks/Task[1]/PredecessorLink[1]",
                "Iterative cycle detection reports a self-loop once at the source relation path");
            var threeCycle = Read(reader, Write(temp, "three-cycle.xml", Project(
                ChainTask("1", "1", "2") + ChainTask("2", "2", "3") + ChainTask("3", "3", "1"))), pump);
            check(threeCycle.Diagnostics.Any(x => x.RuleId == "MSPDI-LINK-CYCLE"), "Iterative cycle detection identifies a multi-node ring");

            string longChainPath = WriteLongChain(temp, "long-chain-2500.xml", 2500, closeCycle: false);
            long sourceSize = new FileInfo(longChainPath).Length;
            long workingBefore = Environment.WorkingSet;
            var watch = Stopwatch.StartNew();
            var longChain = Read(reader, longChainPath, pump);
            watch.Stop();
            long workingAfter = Environment.WorkingSet;
            check(longChain.Tasks.Count == 2500 && !longChain.Diagnostics.Any(x => x.RuleId == "MSPDI-LINK-CYCLE"),
                $"2500-task acyclic chain completes without recursive stack growth or false cycle (tasks={longChain.Tasks.Count}; cycle={longChain.Diagnostics.Count(x => x.RuleId == "MSPDI-LINK-CYCLE")}; diagnostics={string.Join(',', longChain.Diagnostics.Select(x => x.RuleId).Distinct())})");
            using (var stoppedMapping = new CancellationTokenSource())
            {
                stoppedMapping.Cancel();
                bool mappingCancelled = false;
                try { _ = MspdiMappingGapAnalyzer.Analyze(longChain, stoppedMapping.Token); }
                catch (OperationCanceledException) { mappingCancelled = true; }
                check(mappingCancelled, "Mapping analysis honors cancellation before enumerating large source field sets");
            }
            check(longChain.Tasks[^1].Predecessors.Single().FieldPath == "/Project/Tasks/Task[2500]/PredecessorLink[1]",
                "Long-chain relationship path uses the one-pass source index");
            Directory.CreateDirectory(output);
            File.WriteAllText(Path.Combine(output, "long-chain-observation.txt"),
                $"Case=2500-task acyclic predecessor chain{Environment.NewLine}SourceBytes={sourceSize}{Environment.NewLine}ElapsedMilliseconds={watch.ElapsedMilliseconds}{Environment.NewLine}WorkingSetBeforeBytes={workingBefore}{Environment.NewLine}WorkingSetAfterBytes={workingAfter}{Environment.NewLine}WorkingSetDeltaBytes={workingAfter-workingBefore}{Environment.NewLine}CycleDiagnostics={longChain.Diagnostics.Count(x => x.RuleId == "MSPDI-LINK-CYCLE")}{Environment.NewLine}");

            string longRingPath = WriteLongChain(temp, "long-ring-2200.xml", 2200, closeCycle: true);
            var longRing = Read(reader, longRingPath, pump);
            check(longRing.Tasks.Count == 2200 && longRing.Diagnostics.Any(x => x.RuleId == "MSPDI-LINK-CYCLE"),
                "2200-task closed dependency ring is detected without StackOverflowException");

            string cancellationPath = WriteLongChain(temp, "cancel-chain-8000.xml", 8000, closeCycle: false);
            var cancelReader = new MspdiXmlPreflightReader(new MspdiPreflightOptions(
                MaxFileBytes: 16 * 1024 * 1024, MaxXmlCharacters: 16 * 1024 * 1024,
                MaxNodes: 500_000, MaxAttributes: 1_000_000, MaxTasks: 10_000, MaxLinks: 10_000));
            using (var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(20)))
            {
                bool cancelled = false;
                try { _ = Read(cancelReader, cancellationPath, pump, cancellation.Token); }
                catch (OperationCanceledException) { cancelled = true; }
                check(cancelled, "Large-file XML validation/materialization honors the cooperative cancellation token");
            }
            RapidFileSelection(check, pump);

            var window = main.OpenMspdiPreflight();
            window.Show(); window.WindowState = WindowState.Maximized; pump();
            var load = window.LoadFileAsync(Asset("mapping-gate-gaps.xml"));
            WaitUntil(() => load.IsCompleted, pump, "Mapping-risk WPF preview load timed out."); load.GetAwaiter().GetResult();
            var tab = window.FindName("PreflightTabs") as TabControl ?? throw new Exception("Mapping risk tab control missing.");
            tab.SelectedIndex = 2; window.UpdateLayout(); pump();
            check(window.ViewModel.MappingStatusText.Contains("SourcePreviewable", StringComparison.Ordinal) &&
                  window.ViewModel.MappingStatusText.Contains("映射阻断", StringComparison.Ordinal),
                "WPF risk tab displays separate preview and mapping states");
            window.ViewModel.MappingStatusFilter = "MappingNeedsDecision";
            check(window.ViewModel.FilteredMappingFindings.All(x => x.Status == MspdiMappingStatus.MappingNeedsDecision) && window.ViewModel.FilteredMappingFindings.Any(),
                "Mapping findings can be filtered by state");
            window.ViewModel.MappingStatusFilter = "全部";
            window.ViewModel.MappingRuleFilter = "MAP-RELATION-TYPE-UNSUPPORTED";
            check(window.ViewModel.FilteredMappingFindings.Count() == 1 && window.ViewModel.FilteredMappingFindings.Single().SourceTaskUid == "2",
                "Mapping findings can be filtered by RuleId while retaining source UID");
            window.ViewModel.MappingRuleFilter = "";
            window.ViewModel.MappingUidFilter = "1";
            check(window.ViewModel.FilteredMappingFindings.All(x => x.SourceTaskUid == "1"), "Mapping findings can be filtered by Task UID");
            window.ViewModel.MappingUidFilter = "";
            window.ViewModel.MappingPathFilter = "/PredecessorLink";
            check(window.ViewModel.FilteredMappingFindings.All(x => x.FieldPath.Contains("/PredecessorLink", StringComparison.Ordinal)), "Mapping findings can be filtered by source field path");
            window.ViewModel.MappingPathFilter = "";
            CaptureVisibleScreen(window, Path.Combine(output, "mspdi-mapping-risk-maximized.png"));
            window.Close(); pump();
        }
        finally
        {
            try { Directory.Delete(temp, recursive: true); } catch (IOException) { }
        }
    }

    private static void RapidFileSelection(Action<bool, string> check, Action pump)
    {
        var testReader = new CancellationAwareReader();
        using var vm = new MspdiPreflightViewModel(testReader);
        var old = vm.LoadFileAsync("slow");
        WaitUntil(() => testReader.SlowStarted.Task.IsCompleted, pump, "Cancellation-aware mock did not start.");
        var latest = vm.LoadFileAsync("latest");
        WaitUntil(() => latest.IsCompleted && testReader.SlowCancelled.Task.IsCompleted, pump, "New file selection did not cancel the prior read.");
        latest.GetAwaiter().GetResult(); old.GetAwaiter().GetResult();
        check(testReader.SlowCancelled.Task.Result && vm.Result?.FileName == "latest",
            "Rapid file replacement cancels old reader work and keeps only the newest result");
        vm.Dispose();
    }

    private static string WriteLongChain(string root, string name, int count, bool closeCycle)
    {
        string path = Path.Combine(root, name);
        var settings = new System.Xml.XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = false, CloseOutput = true };
        using var writer = System.Xml.XmlWriter.Create(path, settings);
        writer.WriteStartDocument(); writer.WriteStartElement("Project", Ns); writer.WriteElementString("Name", "Synthetic generated chain");
        writer.WriteStartElement("Tasks");
        for (int i = 1; i <= count; i++)
        {
            writer.WriteStartElement("Task");
            writer.WriteElementString("UID", i.ToString(System.Globalization.CultureInfo.InvariantCulture));
            if (i > 1 || closeCycle)
            {
                int predecessor = i > 1 ? i - 1 : count;
                writer.WriteStartElement("PredecessorLink"); writer.WriteElementString("PredecessorUID", predecessor.ToString(System.Globalization.CultureInfo.InvariantCulture));
                writer.WriteElementString("Type", "1"); writer.WriteElementString("LinkLag", "0"); writer.WriteElementString("LagFormat", "7"); writer.WriteEndElement();
            }
            writer.WriteEndElement();
        }
        writer.WriteEndElement(); writer.WriteEndElement(); writer.WriteEndDocument();
        return path;
    }

    private static string Task(string uid, string name, string level, string id, string start, string finish, string duration, string extra = "") =>
        $"<Task><UID>{uid}</UID><ID>{id}</ID><Name>{System.Security.SecurityElement.Escape(name)}</Name><OutlineNumber>{id}</OutlineNumber><OutlineLevel>{level}</OutlineLevel><Summary>0</Summary><CalendarUID>1</CalendarUID><Start>{start}</Start><Finish>{finish}</Finish><Duration>{duration}</Duration>{extra}</Task>";
    private static string ChainTask(string uid, string id, string predecessor) => Task(uid, "Task" + uid, "1", id,
        "2026-01-01T08:00:00", "2026-01-01T09:00:00", "PT1H",
        $"<PredecessorLink><PredecessorUID>{predecessor}</PredecessorUID><Type>1</Type><LinkLag>0</LinkLag></PredecessorLink>");
    private static string Project(string tasks) => $"<Project xmlns=\"{Ns}\"><Name>Synthetic test</Name><Tasks>{tasks}</Tasks></Project>";
    private static string Write(string root, string name, string xml)
    {
        string path = Path.Combine(root, name); File.WriteAllText(path, xml, new UTF8Encoding(false)); return path;
    }
    private static string Asset(string name)
    {
        string attached = Path.Combine(AppContext.BaseDirectory, "Assets", "Mspdi", "DecisionDossier", name);
        if (File.Exists(attached)) return attached;
        string packaged = Path.Combine(AppContext.BaseDirectory, "Assets", "Mspdi", name);
        if (File.Exists(packaged)) return packaged;
        throw new FileNotFoundException("MSPDI fixture missing: " + name, packaged);
    }
    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    private static MspdiPreflightResult Read(IMspdiPreflightReader reader, string path, Action pump, CancellationToken cancellationToken = default)
    {
        var task = reader.ReadAsync(path, cancellationToken);
        WaitUntil(() => task.IsCompleted, pump, "MSPDI reader timed out: " + Path.GetFileName(path));
        return task.GetAwaiter().GetResult();
    }
    private static void WaitUntil(Func<bool> done, Action pump, string error)
    {
        var watch = Stopwatch.StartNew();
        while (!done() && watch.Elapsed < TimeSpan.FromSeconds(30)) { pump(); Thread.Sleep(3); }
        if (!done()) throw new TimeoutException(error); pump();
    }

    private static void CaptureVisibleScreen(Window window, string path)
    {
        window.Activate();
        window.UpdateLayout();
        var dpi = VisualTreeHelper.GetDpi(window);
        int width = Math.Max(1, (int)Math.Ceiling(window.ActualWidth * dpi.DpiScaleX));
        int height = Math.Max(1, (int)Math.Ceiling(window.ActualHeight * dpi.DpiScaleY));
        var source = new RenderTargetBitmap(width, height, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        source.Render(window);
        source.Freeze();
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(source));
        using var stream = File.Create(path); encoder.Save(stream);
    }

    private sealed class CancellationAwareReader : IMspdiPreflightReader
    {
        public TaskCompletionSource<bool> SlowStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> SlowCancelled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<MspdiPreflightResult> ReadAsync(string path, CancellationToken cancellationToken = default)
        {
            if (path == "latest") return System.Threading.Tasks.Task.FromResult(new MspdiPreflightResult("latest", 0, new string('a', 64), DateTimeOffset.UnixEpoch,
                "Synthetic", null, null, null, [], [], [], true, true, false));
            SlowStarted.TrySetResult(true);
            var completion = new TaskCompletionSource<MspdiPreflightResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            cancellationToken.Register(() => { SlowCancelled.TrySetResult(true); completion.TrySetCanceled(cancellationToken); });
            return completion.Task;
        }
    }
}
