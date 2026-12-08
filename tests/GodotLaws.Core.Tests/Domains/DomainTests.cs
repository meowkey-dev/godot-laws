using System.Collections.Immutable;
using System.Globalization;
using System.Reflection;
using GodotLaws.Core;

namespace GodotLaws.Core.Tests.Domains;

public class DomainTests
{
    private static ParameterInfo Param(string method, int index = 0) =>
        typeof(Fixtures).GetMethod(method, BindingFlags.Public | BindingFlags.Static)!.GetParameters()[index];

    [Fact]
    public void BuiltInDomainsHaveSpecifiedOrder()
    {
        Assert.Equal(new object[] { false, true }, DomainResolver.Resolve(Param(nameof(Fixtures.Bool))).Values);
        Assert.Equal(new object[] { -2, -1, 0, 1 }, DomainResolver.Resolve(Param(nameof(Fixtures.Range))).Values);
        Assert.Equal(new object[] { Signed.Low, Signed.Alias, Signed.High }, DomainResolver.Resolve(Param(nameof(Fixtures.Enum))).Values);
        Assert.Equal(new object[] { Flags.None, Flags.A, Flags.B }, DomainResolver.Resolve(Param(nameof(Fixtures.Flags))).Values);
        Assert.Equal(new object[] { Unsigned.Zero, Unsigned.High }, DomainResolver.Resolve(Param(nameof(Fixtures.Unsigned))).Values);
    }

    [Fact]
    public void IntegerEndpointsAndHugeRangeAreHandledWithoutOverflow()
    {
        Assert.Equal(new object[] { int.MinValue }, DomainResolver.Resolve(Param(nameof(Fixtures.MinSingleton))).Values);
        Assert.Equal(new object[] { int.MinValue, int.MinValue + 1 }, DomainResolver.Resolve(Param(nameof(Fixtures.MinPair))).Values);
        Assert.Equal(new object[] { int.MaxValue - 1, int.MaxValue }, DomainResolver.Resolve(Param(nameof(Fixtures.MaxPair))).Values);
        Assert.Equal(new object[] { int.MaxValue }, DomainResolver.Resolve(Param(nameof(Fixtures.MaxSingleton))).Values);
        Assert.Equal(DomainErrorKind.Incomplete, Assert.Throws<DomainException>(() =>
            DomainResolver.Resolve(Param(nameof(Fixtures.WholeIntRange)), options: new DomainOptions(MaxDomainValues: 2))).Kind);
        Assert.Equal(DomainErrorKind.Invalid, Assert.Throws<DomainException>(() => DomainResolver.Resolve(Param(nameof(Fixtures.EmptyEnum)))).Kind);
    }

    [Fact]
    public void CustomAndTraceElementDomainsUseProviderOrder()
    {
        Assert.Equal(new object[] { "b", "a" }, DomainResolver.Resolve(Param(nameof(Fixtures.Custom))).Values);
        var trace = DomainResolver.Resolve(Param(nameof(Fixtures.Trace)), traceActionElements: true);
        Assert.Equal(typeof(string), trace.ValueType);
        Assert.Equal(new object[] { "b", "a" }, trace.Values);
    }

    [Fact]
    public void InvalidMetadataAndValuesAreErrors()
    {
        foreach (var method in new[] { nameof(Fixtures.Empty), nameof(Fixtures.Duplicate), nameof(Fixtures.Mismatch), nameof(Fixtures.BadRange), nameof(Fixtures.NoRange), nameof(Fixtures.Throw), nameof(Fixtures.WrongRangeType) })
            Assert.Equal(DomainErrorKind.Invalid, Assert.Throws<DomainException>(() => DomainResolver.Resolve(Param(method))).Kind);
        Assert.Equal(DomainErrorKind.Invalid, Assert.Throws<DomainException>(() => DomainResolver.Resolve(Param(nameof(Fixtures.Custom)), true)).Kind);
        Assert.Equal(DomainErrorKind.Invalid, Assert.Throws<DomainException>(() => DomainResolver.Resolve(Param(nameof(Fixtures.PrivateCtor)))).Kind);
        Assert.Equal(DomainErrorKind.Invalid, Assert.Throws<DomainException>(() => DomainValueCodec.Encode(new Mutable { X = 3 })).Kind);
        Assert.Equal(DomainErrorKind.Invalid, Assert.Throws<DomainException>(() => DomainValueCodec.Encode(new Computed(3))).Kind);
        var cyclic = new Node();
        typeof(Node).GetProperty(nameof(Node.Next))!.SetValue(cyclic, cyclic);
        Assert.Equal(DomainErrorKind.Invalid, Assert.Throws<DomainException>(() => DomainValueCodec.Encode(cyclic)).Kind);
    }

    [Fact]
    public void LimitsAreIncompleteAndExactBoundaryCompletes()
    {
        Assert.Equal(4, DomainResolver.Resolve(Param(nameof(Fixtures.Range)), options: new DomainOptions(MaxDomainValues: 4)).Values.Count);
        Assert.Equal(DomainErrorKind.Incomplete, Assert.Throws<DomainException>(() => DomainResolver.Resolve(Param(nameof(Fixtures.Range)), options: new DomainOptions(MaxDomainValues: 3))).Kind);
        Assert.Equal(DomainErrorKind.Incomplete, Assert.Throws<DomainException>(() => DomainValueCodec.Encode(new Point(1, 2), new DomainOptions(MaxValueDepth: 0))).Kind);
        Assert.Equal(DomainErrorKind.Incomplete, Assert.Throws<DomainException>(() => DomainValueCodec.Encode("abcdef", new DomainOptions(MaxEncodedLength: 5))).Kind);
        Assert.Equal(DomainErrorKind.Incomplete, Assert.Throws<DomainException>(() => DomainValueCodec.Encode(ImmutableArray.Create(1, 2), new DomainOptions(MaxCollectionElements: 1))).Kind);
        Assert.Equal(DomainErrorKind.Invalid, Assert.Throws<DomainException>(() => DomainValueCodec.Encode(default(ImmutableArray<int>))).Kind);
    }

    [Fact]
    public void CanonicalEncodingIsCultureIndependentAndUsesStoredMemberOrder()
    {
        var value = new Shape(ImmutableArray.Create(new Point(1, -2)), "é\n");
        var before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            var a = DomainValueCodec.Encode(value);
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("ar-EG");
            Assert.Equal(a, DomainValueCodec.Encode(value));
            var strange = (CultureInfo)CultureInfo.GetCultureInfo("en-US").Clone();
            strange.NumberFormat.NegativeSign = "NEG";
            CultureInfo.CurrentCulture = strange;
            Assert.EndsWith(":-9223372036854775808", DomainValueCodec.Encode(Signed.Low));
            Assert.Contains("\"Items\"=", a);
            Assert.True(a.IndexOf("\"Items\"=", StringComparison.Ordinal) < a.IndexOf("\"Name\"=", StringComparison.Ordinal));
            Assert.DoesNotContain("Version=", a);
        }
        finally { CultureInfo.CurrentCulture = before; }
    }

    [Fact]
    public void DisplayTruncationIsExplicit()
    {
        var full = DomainValueCodec.Encode(new string('x', 200));
        Assert.Equal(full, DomainValueCodec.Format(new string('x', 200), 300));
        Assert.EndsWith("…[truncated]", DomainValueCodec.Format(new string('x', 200), 40));
        Assert.Equal(40, DomainValueCodec.Format(new string('x', 200), 40).Length);
        Assert.EndsWith("…[truncated]", DomainValueCodec.Format(new string('x', 200), 40, new DomainOptions(MaxEncodedLength: 2)));
        Assert.EndsWith("…[truncated]", DomainValueCodec.Format(new Shape(ImmutableArray.Create(new Point(1, 2), new Point(3, 4)), "long name"), 60));
        Assert.Throws<ArgumentOutOfRangeException>(() => DomainValueCodec.Format("x", 2));
    }

    [Fact]
    public void MalformedStringsAndHiddenStateAreRejected()
    {
        Assert.Equal(DomainErrorKind.Invalid, Assert.Throws<DomainException>(() => DomainValueCodec.Encode("\uD800")).Kind);
        Assert.Equal(DomainErrorKind.Invalid, Assert.Throws<DomainException>(() => DomainValueCodec.Encode("\uDC00")).Kind);
        Assert.Equal(DomainErrorKind.Invalid, Assert.Throws<DomainException>(() => DomainValueCodec.Encode(new Hidden(1))).Kind);
        Assert.Equal(DomainErrorKind.Invalid, Assert.Throws<DomainException>(() => DomainValueCodec.Encode(new Derived(1, 2))).Kind);
        Assert.Equal(DomainErrorKind.Invalid, Assert.Throws<DomainException>(() => DomainResolver.Resolve(Param(nameof(Fixtures.NegativeCount)))).Kind);
    }

    public enum Signed : long { Low = long.MinValue, Alias = 0, Middle = 0, High = long.MaxValue }
    [Flags] public enum Flags { None = 0, A = 1, AliasA = 1, B = 2 }
    public enum Unsigned : ulong { High = ulong.MaxValue, Zero = 0, Alias = 0 }
    public enum Nothing { }
    private sealed record Point(int X, int Y);
    private sealed record Shape(ImmutableArray<Point> Items, string Name);
    private sealed record Mutable { public int X { get; set; } }
    private sealed record Computed(int X) { public int Double => X * 2; }
    private sealed record Node { public Node? Next { get; init; } }
    private sealed record Hidden(int X) { private readonly int _hidden = 2; public int HiddenValue() => _hidden; }
    private record Base(int X);
    private sealed record Derived(int X, int Y) : Base(X);

    public sealed class Strings : IFiniteDomain<string> { public IReadOnlyList<string> GetValues() => new[] { "b", "a" }; }
    public sealed class Empty : IFiniteDomain<string> { public IReadOnlyList<string> GetValues() => Array.Empty<string>(); }
    public sealed class Duplicate : IFiniteDomain<string> { public IReadOnlyList<string> GetValues() => new[] { "a", "a" }; }
    public sealed class Thrower : IFiniteDomain<string> { public IReadOnlyList<string> GetValues() => throw new InvalidOperationException("boom"); }
    public sealed class Negative : IFiniteDomain<string> { public IReadOnlyList<string> GetValues() => new NegativeList(); }
    public sealed class PrivateConstructor : IFiniteDomain<string>
    {
        private PrivateConstructor() { }
        public IReadOnlyList<string> GetValues() => new[] { "a" };
    }
    private sealed class NegativeList : IReadOnlyList<string>
    {
        public int Count => -1;
        public string this[int index] => "x";
        public IEnumerator<string> GetEnumerator() => throw new NotSupportedException();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    public static class Fixtures
    {
        public static void Bool(bool value) { }
        public static void Range([IntRange(-2, 1)] int value) { }
        public static void Enum(Signed value) { }
        public static void Flags(Flags value) { }
        public static void Unsigned(Unsigned value) { }
        public static void EmptyEnum(Nothing value) { }
        public static void MinSingleton([IntRange(int.MinValue, int.MinValue)] int value) { }
        public static void MinPair([IntRange(int.MinValue, int.MinValue + 1)] int value) { }
        public static void MaxPair([IntRange(int.MaxValue - 1, int.MaxValue)] int value) { }
        public static void MaxSingleton([IntRange(int.MaxValue, int.MaxValue)] int value) { }
        public static void WholeIntRange([IntRange(int.MinValue, int.MaxValue)] int value) { }
        public static void Custom([FromDomain(typeof(Strings))] string value) { }
        public static void Trace([FromDomain(typeof(Strings))] IReadOnlyList<string> actions) { }
        public static void Empty([FromDomain(typeof(Empty))] string value) { }
        public static void Duplicate([FromDomain(typeof(Duplicate))] string value) { }
        public static void Mismatch([FromDomain(typeof(Strings))] int value) { }
        public static void BadRange([IntRange(2, 1)] int value) { }
        public static void NoRange(int value) { }
        public static void Throw([FromDomain(typeof(Thrower))] string value) { }
        public static void WrongRangeType([IntRange(1, 2)] long value) { }
        public static void NegativeCount([FromDomain(typeof(Negative))] string value) { }
        public static void PrivateCtor([FromDomain(typeof(PrivateConstructor))] string value) { }
    }
}
