using GodotLaws.Core;

namespace GodotLaws.Core.Tests.Discovery;

public sealed class LawDiscoveryTests
{
    [Fact]
    public void DiscoversFiniteAndTraceMetadataAndOrdersBySignature()
    {
        var result = LawDiscovery.Discover([typeof(ZLaws), typeof(ALaws)]);

        Assert.True(result.IsValid, string.Join("; ", result.Diagnostics.Select(d => d.Message)));
        Assert.Equal(3, result.Laws.Count);
        Assert.Equal(result.Laws.Select(l => l.Identifier).OrderBy(id => id, StringComparer.Ordinal),
            result.Laws.Select(l => l.Identifier));
        Assert.Equal(DiscoveredLawKind.Finite, result.Laws[0].Kind);
        Assert.Empty(result.Laws[0].Parameters);
        Assert.Equal(DiscoveredLawKind.Trace, result.Laws[1].Kind);
        Assert.Equal(2, result.Laws[1].MaxDepth);
        Assert.Equal(typeof(int), result.Laws[1].Parameters[1].ValueType);
        Assert.Equal(ParameterDomainKind.IntegerRange, result.Laws[1].Parameters[1].DomainKind);
        Assert.Equal(new[] { ParameterDomainKind.Boolean, ParameterDomainKind.Enum, ParameterDomainKind.Custom },
            result.Laws[2].Parameters.Select(p => p.DomainKind));
        Assert.Contains("System.Collections.Generic.IReadOnlyList<System.Int32>", result.Laws[1].Identifier);
    }

    [Fact]
    public void SelectionUsesExactIdentifierOrUnambiguousMethodName()
    {
        var result = LawDiscovery.Discover([typeof(Overloads)]);
        Assert.True(result.IsValid);
        Assert.Equal(2, result.Laws.Count);
        Assert.Equal("AmbiguousSelector", Assert.Single(result.Select("Check").Diagnostics).Code);
        Assert.Equal("NoMatches", Assert.Single(result.Select("Missing").Diagnostics).Code);
        Assert.Equal(result.Laws[0], Assert.Single(result.Select(result.Laws[0].Identifier).Laws));
        Assert.Equal(2, result.Select().Laws.Count);
    }

    [Fact]
    public void InvalidAttributedMethodsAreReportedAndCannotBeSelectedAway()
    {
        var result = LawDiscovery.Discover([typeof(InvalidMethods), typeof(GenericContainer<>), typeof(ALaws)]);

        Assert.False(result.IsValid);
        Assert.Contains(result.Diagnostics, d => d.Identifier!.Contains("Private", StringComparison.Ordinal));
        Assert.Contains(result.Diagnostics, d => d.Identifier!.Contains("Instance", StringComparison.Ordinal));
        Assert.Contains(result.Diagnostics, d => d.Identifier!.Contains("Generic", StringComparison.Ordinal));
        Assert.Contains(result.Diagnostics, d => d.Identifier!.Contains("InGenericContainer", StringComparison.Ordinal));
        Assert.Contains(result.Diagnostics, d => d.Identifier!.Contains("Async", StringComparison.Ordinal));
        Assert.Contains(result.Diagnostics, d => d.Identifier!.Contains("Optional", StringComparison.Ordinal));
        Assert.Contains(result.Diagnostics, d => d.Identifier!.Contains("Ref", StringComparison.Ordinal));
        Assert.Contains(result.Diagnostics, d => d.Identifier!.Contains("Both", StringComparison.Ordinal));
        Assert.Equal("InvalidSuite", Assert.Single(result.Select("Always").Diagnostics).Code);
    }

    [Fact]
    public void InvalidDomainAndTraceMetadataProduceDiagnostics()
    {
        var result = LawDiscovery.Discover([typeof(InvalidDomains)]);

        Assert.False(result.IsValid);
        Assert.Contains(result.Diagnostics, d => d.Message.Contains("conflicting", StringComparison.Ordinal));
        Assert.Contains(result.Diagnostics, d => d.Message.Contains("Min greater", StringComparison.Ordinal));
        Assert.Contains(result.Diagnostics, d => d.Message.Contains("requires a finite domain", StringComparison.Ordinal));
        Assert.Contains(result.Diagnostics, d => d.Message.Contains("IFiniteDomain", StringComparison.Ordinal));
        Assert.Contains(result.Diagnostics, d => d.Message.Contains("exactly two", StringComparison.Ordinal));
        Assert.Contains(result.Diagnostics, d => d.Message.Contains("nonnegative", StringComparison.Ordinal));
    }

    [Fact]
    public void EmptySuiteIsAnError()
    {
        var result = LawDiscovery.Discover([typeof(Empty)]);
        Assert.Empty(result.Laws);
        Assert.Equal("EmptySuite", Assert.Single(result.Diagnostics).Code);
    }

    [Fact]
    public void NestedGenericIdentifiersUseTheClosedTypeArguments()
    {
        var method = typeof(GenericOuter<int>.Nested<bool>).GetMethod("Check")!;
        Assert.Equal(
            "GodotLaws.Core.Tests.Discovery.LawDiscoveryTests.GenericOuter<System.Int32>.Nested<System.Boolean>.Check(System.Int32)",
            LawDiscovery.GetIdentifier(method));
    }

    public static class ALaws
    {
        [Law("always")]
        public static bool Always() => true;

        [TraceLaw("bounded", MaxDepth = 2)]
        public static bool Bounded([FromDomain(typeof(IntDomain))] int initial,
            [IntRange(0, 2)] IReadOnlyList<int> actions) => true;
    }

    public static class ZLaws
    {
        [Law("mixed")]
        public static bool Mixed(bool enabled, DayOfWeek day, [FromDomain(typeof(IntDomain))] int value) => true;
    }

    public static class Overloads
    {
        [Law("boolean")]
        public static bool Check(bool value) => true;

        [Law("integer")]
        public static bool Check([IntRange(0, 1)] int value) => true;
    }

    public sealed class IntDomain : IFiniteDomain<int>
    {
        public IReadOnlyList<int> GetValues() => [1, 2];
    }

    public sealed class WrongDomain : IFiniteDomain<bool>
    {
        public IReadOnlyList<bool> GetValues() => [false, true];
    }

    public sealed class NoPublicConstructor(int value) : IFiniteDomain<int>
    {
        public IReadOnlyList<int> GetValues() => [value];
    }

    public struct ImplicitConstructorDomain : IFiniteDomain<int>
    {
        public IReadOnlyList<int> GetValues() => [1];
    }

    public class GenericOuter<T>
    {
        public class Nested<U>
        {
            public static bool Check(int value) => true;
        }
    }

    public sealed class InvalidMethods
    {
        [Law("private")]
        private static bool Private() => true;

        [Law("instance")]
        public bool Instance() => true;

        [Law("generic")]
        public static bool Generic<T>() => true;

        [Law("async")]
        public static async Task<bool> Async()
        {
            await Task.Yield();
            return true;
        }

        [Law("optional")]
        public static bool Optional(bool value = true) => true;

        [Law("by reference")]
        public static bool Ref(ref bool value) => true;

        [Law("finite")]
        [TraceLaw("trace", MaxDepth = 1)]
        public static bool Both() => true;
    }

    public static class GenericContainer<T>
    {
        [Law("generic declaring type")]
        public static bool InGenericContainer() => true;
    }

    public static class InvalidDomains
    {
        [Law("conflict")]
        public static bool Conflict([IntRange(0, 1), FromDomain(typeof(IntDomain))] int value) => true;

        [Law("reversed")]
        public static bool Reversed([IntRange(2, 1)] int value) => true;

        [Law("missing")]
        public static bool Missing(int value) => true;

        [Law("mismatch")]
        public static bool Mismatch([FromDomain(typeof(WrongDomain))] int value) => true;

        [Law("constructor")]
        public static bool Constructor([FromDomain(typeof(NoPublicConstructor))] int value) => true;

        [Law("implicit struct constructor")]
        public static bool ImplicitStructConstructor([FromDomain(typeof(ImplicitConstructorDomain))] int value) => true;

        [TraceLaw("shape", MaxDepth = 1)]
        public static bool Shape(bool initial, int action) => true;

        [TraceLaw("depth", MaxDepth = -1)]
        public static bool Depth(bool initial, IReadOnlyList<bool> actions) => true;
    }

    public static class Empty
    {
        public static bool Ordinary() => true;
    }
}
