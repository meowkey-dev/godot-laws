using System.Text.Json;
using System.Text.Json.Nodes;
using GodotLaws.Core;
namespace GodotLaws.Core.Tests.Planning;
public sealed class InspectionRendererTests
{
    private static CoverageInspectionReport Plan() => CoverageInspector.Inspect([typeof(CoverageInspectionTests.Valid)], new(100, 100, 3, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(1), 100, 2048, 16, 100, 8192));
    [Fact]
    public void ReadyRoundtripsAsInspectionNeverVerification()
    {
        var plan = Plan();
        var json = InspectionRenderer.ToJson(plan);
        var copy = InspectionRenderer.FromJson(json);
        Assert.Equal(plan.RequiredCases, copy.RequiredCases);
        Assert.Equal("coverageInspection", copy.Kind);
        Assert.Contains("\"ready\"", json);
        Assert.Contains("\"lawsExecuted\": false", json);
        Assert.DoesNotContain("\"outcome\"", json);
        Assert.Contains("No laws executed", InspectionRenderer.ToHuman(plan));
        Assert.Throws<JsonException>(() => ReportRenderer.FromJson(json));
    }
    [Theory]
    [InlineData("status", "passed")]
    [InlineData("kind", "verification")]
    [InlineData("lawsExecuted", true)]
    [InlineData("exceedsTotalCases", true)]
    [InlineData("requiredCases", 999)]
    public void ForgedInspectionShapeRejected(string property, object value)
    {
        var json = JsonNode.Parse(InspectionRenderer.ToJson(Plan()))!;
        json[property] = JsonSerializer.SerializeToNode(value);
        Assert.Throws<JsonException>(() => InspectionRenderer.FromJson(json.ToJsonString()));
    }
    [Fact]
    public void MissingLimitsOrNumericEnumRejected()
    {
        var json = JsonNode.Parse(InspectionRenderer.ToJson(Plan()))!;
        json.AsObject().Remove("limits");
        Assert.Throws<JsonException>(() => InspectionRenderer.FromJson(json.ToJsonString()));
        json = JsonNode.Parse(InspectionRenderer.ToJson(Plan()))!;
        json["status"] = 0;
        Assert.Throws<JsonException>(() => InspectionRenderer.FromJson(json.ToJsonString()));
    }
    [Fact]
    public void IncompleteCannotContainErrorSeverityOrBlankSelectors()
    {
        var plan = Plan() with { Status = InspectionStatus.Incomplete, Laws = [], RequiredCases = null,
            Diagnostics = [new Diagnostic("SetupInterrupted", "Interrupted", DiagnosticSeverity.Warning)] };
        var json = JsonNode.Parse(InspectionRenderer.ToJson(plan))!;
        json["diagnostics"]![0]!["severity"] = "error";
        Assert.Throws<JsonException>(() => InspectionRenderer.FromJson(json.ToJsonString()));
        json = JsonNode.Parse(InspectionRenderer.ToJson(plan))!;
        json["scope"]!["selectedIdentifiers"] = new JsonArray("");
        Assert.Throws<JsonException>(() => InspectionRenderer.FromJson(json.ToJsonString()));
    }

    [Fact]
    public void TamperedLawArithmeticAndMissingRequiredWarningAreRejected()
    {
        var json = JsonNode.Parse(InspectionRenderer.ToJson(Plan()))!;
        json["laws"]![0]!["requiredCases"] = 400;
        Assert.Throws<JsonException>(() => InspectionRenderer.FromJson(json.ToJsonString()));
        var overflowing = CoverageInspector.Inspect([typeof(CoverageInspectionTests.Huge)], Plan().Limits);
        json = JsonNode.Parse(InspectionRenderer.ToJson(overflowing))!;
        json["diagnostics"] = new JsonArray();
        Assert.Throws<JsonException>(() => InspectionRenderer.FromJson(json.ToJsonString()));
    }
    [Fact]
    public void SpuriousBudgetWarningCannotContradictCounts()
    {
        var json = JsonNode.Parse(InspectionRenderer.ToJson(Plan()))!;
        json["diagnostics"]!.AsArray().Add(JsonNode.Parse("{\"code\":\"TotalCasesLimit\",\"message\":\"over budget\",\"severity\":\"warning\",\"lawId\":null}"));
        Assert.Throws<JsonException>(() => InspectionRenderer.FromJson(json.ToJsonString()));
    }
}
