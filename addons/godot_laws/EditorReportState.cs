#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using GodotLaws.Core;
using System.Text;

namespace GodotLaws.Editor;

public sealed class EditorReportState
{
    public string Status { get; private set; } = "Not run";
    public VerificationReport? Report { get; private set; }
    public IReadOnlyList<LawResult> VisibleLaws(string filter) => Report?.Laws
        .Where(law => string.IsNullOrEmpty(filter) ||
            law.DisplayName.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
            law.LawId.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToArray() ?? [];

    public void Begin()
    {
        Report = null;
        Status = "Running laws…";
    }

    public void Complete(string json, int exitCode)
    {
        try
        {
            var report = ReportRenderer.FromJson(json);
            if (exitCode != OutcomeRules.ExitCode(report.Outcome))
                throw new InvalidDataException($"CLI exit code {exitCode} disagrees with report outcome {report.Outcome}.");
            Report = report;
            var scope = report.Scope.Kind == VerificationScopeKind.Suite ? "Suite" : "Focused";
            var required = report.Coverage.RequiredCases?.ToString() ?? "?";
            var passed = report.Laws.Count(law => law.Outcome == VerificationOutcome.Passed);
            var failed = report.Laws.Count(law => law.Outcome == VerificationOutcome.Failed);
            Status = $"{scope}: {report.Outcome} — {report.Coverage.CheckedCases}/{required} cases, " +
                $"{passed} passed, {failed} failed, {report.Duration.TotalSeconds:0.###}s";
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidDataException or ArgumentException)
        {
            InfrastructureError($"Malformed CLI report: {ex.Message}");
        }
    }

    public void InfrastructureError(string message)
    {
        Report = null;
        Status = "Error: " + message;
    }

    public void Cancel()
    {
        Report = null;
        Status = "Incomplete: verification cancelled";
    }

    public void Initialized()
    {
        Report = null;
        Status = "Initialization complete. Run laws to verify the project.";
    }

    public string SummaryDetails() => Report is null ? "" :
        string.Join(Environment.NewLine, Report.Diagnostics.Select(diagnostic =>
            $"{diagnostic.Severity} {diagnostic.Code}: {diagnostic.Message}"));

    public string Details(LawResult law)
    {
        var text = new StringBuilder();
        text.Append(law.DisplayName).Append(" — ").AppendLine(law.Outcome.ToString());
        text.Append(law.Coverage.CheckedCases).Append('/').Append(law.Coverage.RequiredCases?.ToString() ?? "?")
            .AppendLine(" cases checked");
        if (law.Source is { } source)
            text.Append("Source: ").Append(source.File).Append(':').Append(source.Line).AppendLine();
        foreach (var diagnostic in law.Diagnostics)
            text.Append(diagnostic.Code).Append(": ").AppendLine(diagnostic.Message);
        if (law.Counterexample is { } example)
        {
            text.AppendLine("First counterexample:");
            foreach (var parameter in example.Parameters)
                text.Append(parameter.Name).Append(" = ").AppendLine(parameter.Value.Display);
            for (var index = 0; index < example.Actions.Length; index++)
                text.Append("action[").Append(index).Append("] = ")
                    .AppendLine(example.Actions[index].Display);
            if (example.Exception is { } exception)
                text.Append(exception.TypeName).Append(": ").AppendLine(exception.Message);
            if (example.DisplayTruncated) text.AppendLine("Display truncated");
            if (example.ReproductionCommand is { } command)
                text.Append("Reproduce: ").AppendLine(command);
        }
        return text.ToString();
    }
}
