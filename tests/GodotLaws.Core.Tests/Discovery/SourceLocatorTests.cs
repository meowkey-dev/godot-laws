using System.Reflection.Emit;
using System.Reflection;

namespace GodotLaws.Core.Tests.Discovery;

public sealed class SourceLocatorTests
{
    [Fact]
    public void PortablePdbResolvesSourceLine()
    {
        var method = typeof(SourceLocatorTests).GetMethod(nameof(ExampleLaw))!;
        var location = SourceLocator.GetLocation(method);
        Assert.NotNull(location);
        Assert.EndsWith("SourceLocatorTests.cs", location.File);
        Assert.True(location.Line > 0);
    }

    [Fact]
    public void DynamicMethodsWithoutSymbolsRemainUsable()
    {
        var method = new DynamicMethod("NoSource", typeof(bool), Type.EmptyTypes);
        Assert.Null(SourceLocator.GetLocation(method));
    }

    [Fact]
    public void AssemblyWithoutExternalSymbolsDoesNotRequireSourceMetadata()
    {
        var assembly = Assembly.Load(File.ReadAllBytes(typeof(SourceLocator).Assembly.Location));
        var method = assembly.GetType(typeof(SourceLocator).FullName!)!.GetMethod(nameof(SourceLocator.GetLocation))!;
        Assert.Null(SourceLocator.GetLocation(method));
    }

    public static bool ExampleLaw() => true;
}
