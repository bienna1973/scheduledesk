using System.Globalization;
using System.Security.Cryptography;
using System.Xml;
using System.Xml.Linq;

namespace ScheduleDesk.Application.Mspdi;

public sealed record MspdiFs0Binding(string SourceSha256, string DossierSha256, string PolicyVersion);
public sealed record MspdiFs0Review(MspdiFs0Binding Binding, string ReviewerLabel,
    IReadOnlyList<MspdiReviewDecision> Decisions, bool Executable, bool Production);
public sealed record MspdiFs0Finding(string SourcePath, int Line, int Column, string Reason);
public sealed record MspdiFs0Candidate(string DecisionKey, int PredecessorUid, int SuccessorUid,
    string SourcePath, int Line, int Column);
public sealed record MspdiFs0Relation(string DecisionKey, int PredecessorUid, int SuccessorUid,
    string Type, int Lag, string SourcePath, int Line, int Column);
public sealed record MspdiFs0Report(MspdiFs0Binding Binding, bool RelationshipPreviewReady,
    bool Executable, bool Production, bool ScheduleImportReady, string? ReviewerLabel,
    IReadOnlyList<string> Unmapped, IReadOnlyList<MspdiFs0Finding> Findings, IReadOnlyList<string> ReviewErrors,
    IReadOnlyList<MspdiFs0Candidate> ReviewCandidates, IReadOnlyList<MspdiFs0Relation> Relations);

public sealed class MspdiFs0Preview
{
    private const string PolicyVersion = "MSPDI-LOCAL-FS0-PREVIEW-1";
    private static readonly XNamespace Ns = MspdiXmlPreflightReader.NamespaceUri;
    private static readonly HashSet<string> RelationFields =
        ["PredecessorUID", "Type", "LinkLag", "CrossProject", "LagFormat"];
    private readonly IReadOnlyList<MspdiFs0Finding> findings;
    private readonly IReadOnlyList<MspdiFs0Candidate> candidates;
    private readonly byte[] dossier;
    private readonly bool allowLagFormat7;
    public MspdiFs0Binding Binding { get; }
    internal ReadOnlyMemory<byte> AuthoritativeDossier => dossier;

    internal MspdiFs0Preview(MspdiPreflightResult source, XElement? root, CancellationToken cancellationToken, bool allowLagFormat7 = false)
    {
        this.allowLagFormat7 = allowLagFormat7;
        source.PrecomputeMappingAnalysis(cancellationToken);
        dossier = MspdiDecisionDossierWriter.CreateJson(source, cancellationToken);
        Binding = new(source.SourceSha256, Convert.ToHexStringLower(SHA256.HashData(dossier)), PolicyVersion);
        var issues = new List<MspdiFs0Finding>();
        if (allowLagFormat7 ? source.OverallGate.SourceBlockingCount > 0 : source.OverallGate.Status == MspdiOverallGateStatus.Blocked)
            issues.Add(new("/Project", 0, 0, "Authoritative source or mapping gate is blocked."));
        foreach (var diagnostic in source.Diagnostics.Where(x => x.Severity == MspdiDiagnosticSeverity.Blocking))
            issues.Add(new(diagnostic.FieldPath, 0, 0, diagnostic.RuleId));
        var inspected = root is null ? [] : Inspect(root, source.Tasks, issues, cancellationToken, allowLagFormat7);
        if (inspected.Count == 0)
            issues.Add(new("/Project/Tasks", 0, 0, "No supported local FS+0 relationship was found."));
        findings = issues;
        candidates = issues.Count == 0 ? inspected : [];
    }

    public static async Task<MspdiFs0Preview> OpenAsync(string path, CancellationToken cancellationToken = default)
    {
        XElement? root = null;
        var source = await new MspdiXmlPreflightReader().ReadAsync(path, parsed => root = parsed, cancellationToken);
        return new(source, root, cancellationToken);
    }

    public MspdiFs0Report Evaluate(MspdiFs0Review? review, ReadOnlyMemory<byte>? suppliedDossier = null)
    {
        var errors = new List<string>();
        if (suppliedDossier is { } supplied && !supplied.Span.SequenceEqual(dossier))
            errors.Add("Dossier bytes differ from the authoritative regeneration.");
        if (review is null)
            errors.Add("An explicit relationship review is required.");
        else
            CheckReview(review, errors);

        bool ready = findings.Count == 0 && errors.Count == 0;
        return new(Binding, ready, false, false, false, review?.ReviewerLabel,
            ["Activities", "Calendars", "Durations", "Dates and time zones", "Constraints",
                "Progress", "Resources and assignments", "All other schedule data"],
            findings, errors, review is null ? candidates : [],
            ready ? candidates.Select(x => new MspdiFs0Relation(x.DecisionKey, x.PredecessorUid,
                x.SuccessorUid, "FS", 0, x.SourcePath, x.Line, x.Column)).ToArray() : []);
    }

    private void CheckReview(MspdiFs0Review review, List<string> errors)
    {
        if (review.Binding != Binding)
            errors.Add("Review binding differs from the current source, dossier or policy version.");
        if (review.Executable || review.Production || string.IsNullOrWhiteSpace(review.ReviewerLabel))
            errors.Add("Expected a non-executable, non-production review with a reviewer label.");

        var expected = candidates.Select(x => x.DecisionKey).ToHashSet(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var decision in review.Decisions)
        {
            if (decision is null || string.IsNullOrEmpty(decision.DecisionKey))
            {
                errors.Add("Invalid review decision key.");
                continue;
            }

            if (!seen.Add(decision.DecisionKey))
                errors.Add("Duplicate decision key: " + decision.DecisionKey);
            if (!expected.Contains(decision.DecisionKey))
                errors.Add("Unknown decision key: " + decision.DecisionKey);
            if (decision.Status != "Confirm")
                errors.Add($"Decision must be Confirm (found {decision.Status}): {decision.DecisionKey}");
        }

        foreach (var candidate in candidates.Where(x => !seen.Contains(x.DecisionKey)))
            errors.Add("Missing decision key: " + candidate.DecisionKey);
    }

    private static IReadOnlyList<MspdiFs0Candidate> Inspect(XElement root, IReadOnlyList<MspdiTask> parsedTasks, List<MspdiFs0Finding> issues,
        CancellationToken cancellationToken, bool allowLagFormat7 = false)
    {
        const string tasksPath = "/Project/Tasks";
        var containers = root.Elements().Where(e => e.Name.LocalName.Equals("Tasks", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (containers.Length != 1 || containers[0].Name != Ns + "Tasks")
        {
            issues.Add(Finding(root, tasksPath, "Expected one unambiguous MSPDI Tasks container."));
            return [];
        }

        var container = containers[0];
        var tasks = container.Elements(Ns + "Task").ToArray();
        var taskSet = tasks.ToHashSet();
        var endpoints = new Dictionary<XElement, int>();
        var seenUids = new HashSet<int>();
        var leafUids = new HashSet<int>();
        var outlineNumbers = new HashSet<string>(StringComparer.Ordinal);
        var parents = new HashSet<string>(StringComparer.Ordinal);
        foreach (var task in tasks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var number = Scalar(task, "OutlineNumber");
            var level = Scalar(task, "OutlineLevel");
            if ((HasField(task, "OutlineLevel") && !TryUid(level, out _)) ||
                (HasField(task, "OutlineNumber") && (number is null || number.Length > 256 ||
                    !number.Split('.').All(part => TryUid(part, out _)))))
            {
                issues.Add(Finding(task, tasksPath, "Ambiguous or unsupported task outline metadata."));
                continue;
            }

            if (number is not null)
            {
                if (!outlineNumbers.Add(number))
                    issues.Add(Finding(task, tasksPath, "Duplicate task OutlineNumber."));
                for (int index = number.IndexOf('.'); index >= 0; index = number.IndexOf('.', index + 1))
                    parents.Add(number[..index]);
            }
        }

        for (int index = 0; index < tasks.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var task = tasks[index];
            string path = TaskPath(index);
            if (!TryUid(Scalar(task, "UID"), out int uid) || !seenUids.Add(uid))
            {
                issues.Add(Finding(task, path, "Task UID is missing, ambiguous, noncanonical or duplicated."));
                continue;
            }

            endpoints.Add(task, uid);
            if (uid > 0 && MspdiTaskClassification.Classify(parsedTasks[index]) == MspdiTaskKind.LeafTaskCandidate &&
                IsLocalLeaf(task, tasks.ElementAtOrDefault(index + 1), parents))
                leafUids.Add(uid);
        }

        foreach (var element in root.Descendants())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (element.Name.LocalName.Equals("Task", StringComparison.OrdinalIgnoreCase) && !taskSet.Contains(element))
                issues.Add(Finding(element, tasksPath, "Misplaced or foreign-namespace task."));
            if (element.Name.LocalName.Equals("PredecessorLink", StringComparison.OrdinalIgnoreCase) &&
                (element.Name != Ns + "PredecessorLink" || element.Parent is null || !taskSet.Contains(element.Parent)))
                issues.Add(Finding(element, tasksPath, "Misplaced or foreign-namespace predecessor link."));
        }

        var edges = new HashSet<(int, int)>();
        var candidates = new List<MspdiFs0Candidate>();
        for (int index = 0; index < tasks.Length; index++)
        {
            int linkIndex = 0;
            foreach (var link in tasks[index].Elements(Ns + "PredecessorLink"))
            {
                cancellationToken.ThrowIfCancellationRequested();
                string path = FormattableString.Invariant($"{TaskPath(index)}/PredecessorLink[{++linkIndex}]");
                string? error = LinkError(link, allowLagFormat7);
                if (error is not null)
                {
                    issues.Add(Finding(link, path, error));
                    continue;
                }

                if (!endpoints.TryGetValue(tasks[index], out int successor) ||
                    !TryUid(Scalar(link, "PredecessorUID"), out int predecessor) ||
                    !leafUids.Contains(predecessor) || !leafUids.Contains(successor) || predecessor == successor)
                {
                    issues.Add(Finding(link, path, "Expected two distinct positive UIDs of local leaf activities."));
                    continue;
                }

                if (!edges.Add((predecessor, successor)))
                {
                    issues.Add(Finding(link, path, "Duplicate predecessor-to-successor relationship."));
                    continue;
                }

                var location = (IXmlLineInfo)link;
                string key = FormattableString.Invariant($"FS0:{predecessor}->{successor}@{path}");
                candidates.Add(new(key, predecessor, successor, path, location.LineNumber, location.LinePosition));
            }
        }

        // The full preflight already checks cycles using the same predecessor and successor UID fields.
        // The stricter checks above exclude aliases and competing interpretations of those fields.
        return candidates;
    }

    private static string? LinkError(XElement link, bool allowLagFormat7)
    {
        var fields = link.Elements().ToArray();
        if (HasAttributes(link) || link.Nodes().OfType<XText>().Any(t => !string.IsNullOrWhiteSpace(t.Value)) ||
            fields.Any(e => e.Name.Namespace != Ns || !RelationFields.Contains(e.Name.LocalName) ||
                e.HasElements || HasAttributes(e)) || fields.Select(e => e.Name).Distinct().Count() != fields.Length)
            return "Unknown, duplicated or non-scalar relationship field.";
        if (Scalar(link, "Type") != "1" || Scalar(link, "LinkLag") != "0" || Scalar(link, "CrossProject") != "0")
            return "Expected explicit Type=1, LinkLag=0 and CrossProject=0.";
        string? lagFormat = Scalar(link, "LagFormat");
        if (lagFormat is { Length: > 0 } && !(allowLagFormat7 && lagFormat == "7"))
            return allowLagFormat7
                ? "Synthetic plant profile accepts only absent, empty, or LagFormat=7 with Type=1, LinkLag=0, CrossProject=0."
                : "This policy accepts only absent or empty LagFormat.";
        return null;
    }

    private static bool IsLocalLeaf(XElement task, XElement? next, HashSet<string> parents)
    {
        if (Scalar(task, "Summary") != "0" || HasAttributes(task) || task.Elements(Ns + "Tasks").Any())
            return false;
        foreach (string name in new[] { "ExternalTask", "IsSubproject", "IsNull", "ExternalProject", "SubprojectName",
                     "Milestone" })
        {
            if (HasField(task, name) && Scalar(task, name) is null)
                return false;
        }

        if (Scalar(task, "ExternalTask") is not (null or "0") || Scalar(task, "IsSubproject") is not (null or "0") ||
            Scalar(task, "IsNull") is not (null or "0") || Scalar(task, "Milestone") is not (null or "0") || Scalar(task, "ExternalProject") is not (null or "") ||
            Scalar(task, "SubprojectName") is not (null or ""))
            return false;
        if (Scalar(task, "OutlineNumber") is { } number && parents.Contains(number))
            return false;

        var level = Scalar(task, "OutlineLevel");
        var nextLevel = next is null ? null : Scalar(next, "OutlineLevel");
        return level is null || (TryUid(level, out int current) &&
            (nextLevel is null || (TryUid(nextLevel, out int following) && following <= current)));
    }

    private static bool HasField(XElement parent, string name) => parent.Elements().Any(e => e.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase));
    private static bool HasAttributes(XElement element) => element.Attributes().Any(a => !a.IsNamespaceDeclaration);
    private static string? Scalar(XElement parent, string name)
    {
        var matches = parent.Elements().Where(e => e.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        return matches is [var field] && field.Name == Ns + name && !field.HasElements && !HasAttributes(field)
            ? field.Value : null;
    }

    private static bool TryUid(string? value, out int uid) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out uid) &&
        value == uid.ToString(CultureInfo.InvariantCulture);

    private static string TaskPath(int zeroBasedIndex) =>
        FormattableString.Invariant($"/Project/Tasks/Task[{zeroBasedIndex + 1}]");

    private static MspdiFs0Finding Finding(XElement element, string path, string reason)
    {
        var location = (IXmlLineInfo)element;
        return new(path, location.LineNumber, location.LinePosition, reason);
    }
}
