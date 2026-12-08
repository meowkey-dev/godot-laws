namespace GodotLaws.Core;

[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class LawAttribute(string name) : Attribute
{
    public string Name { get; } = name;
}

[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class TraceLawAttribute(string name) : Attribute
{
    public string Name { get; } = name;
    public int MaxDepth { get; set; }
}

[AttributeUsage(AttributeTargets.Parameter)]
public sealed class IntRangeAttribute(int min, int max) : Attribute
{
    public int Min { get; } = min;
    public int Max { get; } = max;
}

[AttributeUsage(AttributeTargets.Parameter)]
public sealed class FromDomainAttribute(Type domainType) : Attribute
{
    public Type DomainType { get; } = domainType;
}

public interface IFiniteDomain<T>
{
    IReadOnlyList<T> GetValues();
}
