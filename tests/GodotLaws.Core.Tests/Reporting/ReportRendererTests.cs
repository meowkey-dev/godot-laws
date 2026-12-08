using System.Collections.Immutable;
using System.Text.Json.Nodes;
using GodotLaws.Core;

namespace GodotLaws.Core.Tests.Reporting;

public sealed class ReportRendererTests
{
    [Fact]
    public void T09_JsonUsesVersionedCamelCaseStringEnumsAndRoundTrips()
    {
        var report = Fixture(VerificationOutcome.Failed);
        var json = ReportRenderer.ToJson(report);

        Assert.Contains("\"schemaVersion\":1", json);
        Assert.Contains("\"outcome\":\"failed\"", json);
        Assert.Contains("\"kind\":\"case\"", json);
        Assert.Contains("\"caseId\":\"glc1.example\"", json);
        Assert.Contains("\"coverageFingerprint\":\"fingerprint\"", json);
        var parsed = ReportRenderer.FromJson(json);
        Assert.Equal(report.Outcome, parsed.Outcome);
        Assert.Equal(report.Scope.CaseId, parsed.Scope.CaseId);
        Assert.Equal(report.Laws[0].Counterexample!.StableCaseId, parsed.Laws[0].Counterexample!.StableCaseId);
        Assert.Equal(json, ReportRenderer.ToJson(parsed));
    }

    [Fact]
    public void T09_HumanOutputLabelsFocusAndShowsConcreteFailureAndReproduction()
    {
        var text = ReportRenderer.ToHuman(Fixture(VerificationOutcome.Failed));
        Assert.Contains("Focused case", text);
        Assert.Contains("FAIL", text);
        Assert.Contains("returned false", text);
        Assert.Contains("hp", text);
        Assert.Contains("godot-laws verify --case glc1.example", text);
        Assert.DoesNotContain("full suite passed", text, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(VerificationOutcome.Passed, "PASS")]
    [InlineData(VerificationOutcome.Failed, "FAIL")]
    [InlineData(VerificationOutcome.Incomplete, "INCOMPLETE")]
    [InlineData(VerificationOutcome.Error, "ERROR")]
    public void T09_AllOutcomesRenderWithoutInventingCoverage(VerificationOutcome outcome, string label)
    {
        var report = Fixture(outcome) with { Laws = [], Diagnostics = [new("startup", "setup failed")] };
        var text = ReportRenderer.ToHuman(report);
        Assert.Contains(label, text);
        Assert.Contains("setup failed", text);
    }

    [Fact]
    public void T09_TruncationAndMissingCaseDataAreExplicit()
    {
        var report = Fixture(VerificationOutcome.Failed);
        var text = ReportRenderer.ToHuman(report);
        Assert.Contains("truncated", text, StringComparison.OrdinalIgnoreCase);
        var noCase = report with { Laws = [report.Laws[0] with { Counterexample = null }] };
        Assert.DoesNotContain("Reproduce:", ReportRenderer.ToHuman(noCase));
    }

    [Fact]
    public void T09_MalformedOrWrongVersionJsonIsRejected()
    {
        Assert.ThrowsAny<Exception>(() => ReportRenderer.FromJson("{}"));
        Assert.ThrowsAny<Exception>(() => ReportRenderer.FromJson("not json"));
        var json = ReportRenderer.ToJson(Fixture(VerificationOutcome.Error));
        Assert.ThrowsAny<Exception>(() => ReportRenderer.FromJson(json.Replace("\"schemaVersion\":1", "\"schemaVersion\":2")));
        Assert.ThrowsAny<Exception>(() => ReportRenderer.FromJson(json.Replace("\"outcome\":\"error\"", "\"outcome\":\"unknown\"")));
    }

    [Fact]
    public void MissingNestedLawOutcomeOrCoverageFieldsCannotDefaultToPassed()
    {
        var missingOutcome = JsonNode.Parse(ReportRenderer.ToJson(Fixture(VerificationOutcome.Failed)))!;
        missingOutcome["laws"]![0]!.AsObject().Remove("outcome");
        Assert.ThrowsAny<Exception>(() => ReportRenderer.FromJson(missingOutcome.ToJsonString()));

        var emptyCoverage = JsonNode.Parse(ReportRenderer.ToJson(Fixture(VerificationOutcome.Failed)))!;
        emptyCoverage["laws"]![0]!["coverage"] = new JsonObject();
        Assert.ThrowsAny<Exception>(() => ReportRenderer.FromJson(emptyCoverage.ToJsonString()));
    }

    [Fact]
    public void PassedJsonRequiresActualExhaustedCoverage()
    {
        var valid = Fixture(VerificationOutcome.Passed);
        var falsePass = valid with { Laws = [valid.Laws[0] with { Coverage = new(1, 2, false, false) }] };
        Assert.ThrowsAny<Exception>(() => ReportRenderer.FromJson(ReportRenderer.ToJson(falsePass)));
        var emptyPass = falsePass with { Laws = [], Coverage = new(0, 0, true, true) };
        Assert.ThrowsAny<Exception>(() => ReportRenderer.FromJson(ReportRenderer.ToJson(emptyPass)));
    }

    [Fact]
    public void StartupErrorHasStableJsonAndHumanSnapshotsWithoutTimingMetadata()
    {
        var report = new VerificationReport(1, "test", new(VerificationScopeKind.Suite, []),
            VerificationOutcome.Error, DateTimeOffset.UnixEpoch, TimeSpan.Zero, null, [], null, [],
            new(0, null, false, false), [new("build.failed", "Build failed.")]);
        var node = JsonNode.Parse(ReportRenderer.ToJson(report))!.AsObject();
        node.Remove("startedAt");
        node.Remove("duration");
        Assert.Equal(
            "{\"schemaVersion\":1,\"toolVersion\":\"test\",\"scope\":{\"kind\":\"suite\",\"selectedIdentifiers\":[],\"caseId\":null},\"outcome\":\"error\",\"lawAssembly\":null,\"gameDependencies\":[],\"coverageFingerprint\":null,\"laws\":[],\"coverage\":{\"checkedCases\":0,\"requiredCases\":null,\"selectedScopeExhausted\":false,\"fullSuiteExhausted\":false},\"diagnostics\":[{\"code\":\"build.failed\",\"message\":\"Build failed.\",\"severity\":\"error\",\"lawId\":null}]}",
            node.ToJsonString());
        Assert.Equal("Suite: ERROR — 0 checked cases\nError build.failed: Build failed.\nFull suite exhausted: no\n",
            ReportRenderer.ToHuman(report).Replace("\r\n", "\n", StringComparison.Ordinal));
        Assert.Equal(VerificationOutcome.Error, ReportRenderer.FromJson(ReportRenderer.ToJson(report)).Outcome);
    }

    [Fact]
    public void InterruptedSupervisorPartialReportRoundTripsWithUnknownRequiredCases()
    {
        var law = new LawResult("Game.Laws.Check(System.Int32)", "check", VerificationOutcome.Incomplete,
            new(2, null, false, false), []);
        var report = new VerificationReport(1, WorkerProtocol.ToolVersion, new(VerificationScopeKind.Suite, [law.LawId]),
            VerificationOutcome.Incomplete, DateTimeOffset.UnixEpoch, TimeSpan.FromSeconds(1), null, [], null,
            [law], new(2, null, false, false), [new("SUPERVISION", "Worker deadline expired.")]);
        var parsed = ReportRenderer.FromJson(ReportRenderer.ToJson(report));
        Assert.Equal(VerificationOutcome.Incomplete, parsed.Outcome);
        Assert.Null(parsed.Coverage.RequiredCases);
        Assert.Equal(2, parsed.Coverage.CheckedCases);
    }

    [Fact]
    public void FinishedLawsCanStillHaveIncompleteSupervisorReportAfterFinalHang()
    {
        var law = new LawResult("Game.Laws.Check()", "check", VerificationOutcome.Passed,
            new(1, 1, true, false), []);
        var report = new VerificationReport(1, WorkerProtocol.ToolVersion, new(VerificationScopeKind.Suite, [law.LawId]),
            VerificationOutcome.Incomplete, DateTimeOffset.UnixEpoch, TimeSpan.FromSeconds(1), null, [], null,
            [law], new(1, null, false, false),
            [new("SUPERVISION", "Worker deadline expired.", DiagnosticSeverity.Warning)]);
        var parsed = ReportRenderer.FromJson(ReportRenderer.ToJson(report));
        Assert.Equal(VerificationOutcome.Incomplete, parsed.Outcome);
        Assert.Equal(1, parsed.Coverage.CheckedCases);
        Assert.False(parsed.Coverage.SelectedScopeExhausted);
    }

    [Fact]
    public void UnknownNestedFieldIsRejectedBySchemaV1Parser()
    {
        var node = JsonNode.Parse(ReportRenderer.ToJson(Fixture(VerificationOutcome.Failed)))!;
        node["laws"]![0]!["coverage"]!["unrecognized"] = true;
        Assert.ThrowsAny<Exception>(() => ReportRenderer.FromJson(node.ToJsonString()));
    }

    private static VerificationReport Fixture(VerificationOutcome outcome)
    {
        var address = new CaseAddress(1, "Game.Laws.Check(System.Int32)", "fingerprint", [1], []);
        var example = new Counterexample(address, "glc1.example", "godot-laws verify --case glc1.example",
            [new("hp", new("System.Int32", "1…", true))], [], null, true);
        var law = new LawResult(address.LawId, "check", outcome,
            new(1, 1, true, false), [new("LawFailed", "returned false", LawId: address.LawId)], example);
        return new(1, "test", new(VerificationScopeKind.Case, [address.LawId], "glc1.example"), outcome,
            DateTimeOffset.UnixEpoch, TimeSpan.FromMilliseconds(5), new("Game.Laws", "abc"),
            [new("Game.Core", "def")], "fingerprint", [law], new(1, 1, true, false), []);
    }
}
