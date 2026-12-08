using System.Collections.Immutable;
using GodotLaws.Core;

namespace GodotLaws.Core.Tests.Integration;

public sealed class AuthoringIntegrationTests
{
    [Fact]
    public void NestedCollectionFormattingTruncatesInsideMembersWithoutThrowing()
    {
        var value = ImmutableArray.Create(ImmutableArray.Create("first", "second"));
        var full = DomainValueCodec.Encode(value);
        // Exercise boundaries within type names, array structure, and leaf values.
        for (var limit = "…[truncated]".Length; limit < full.Length; limit++)
        {
            var display = DomainValueCodec.Format(value, limit);
            Assert.EndsWith("…[truncated]", display);
            Assert.True(display.Length <= limit);
        }
    }

    [Fact]
    public void DiscoveredAuthoringExamplesResolveTheirDeclaredDomains()
    {
        var discovery = LawDiscovery.Discover([typeof(ContractTests.ExampleLaws)]);
        Assert.True(discovery.IsValid, string.Join("; ", discovery.Diagnostics.Select(x => x.Message)));
        Assert.Equal(2, discovery.Laws.Count);
        foreach (var law in discovery.Laws)
        {
            foreach (var parameter in law.Parameters)
            {
                var domain = DomainResolver.Resolve(parameter.Parameter,
                    law.Kind == DiscoveredLawKind.Trace && parameter.Parameter.Position == 1);
                Assert.Equal(parameter.ValueType, domain.ValueType);
                Assert.NotEmpty(domain.Values);
                Assert.Equal(domain.Values.Count, domain.CanonicalValues.Count);
            }
        }

        var damage = Assert.Single(discovery.Select(nameof(ContractTests.ExampleLaws.DamageNeverHeals)).Laws);
        var domainSizes = damage.Parameters.Select(p => DomainResolver.Resolve(p.Parameter).Values.Count);
        Assert.Equal(10_201, domainSizes.Aggregate(1, (count, size) => count * size));
    }
}
