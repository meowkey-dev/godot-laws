using System.Reflection;

namespace GodotLaws.Core;

/// <summary>Limits for domain setup and canonical value traversal. Exceeding a limit is incomplete verification.</summary>
public sealed record DomainOptions(
    int MaxDomainValues = 10_000,
    int MaxValueDepth = 32,
    int MaxEncodedLength = 65_536,
    int MaxCollectionElements = 10_000);

public enum DomainErrorKind { Invalid, Incomplete }

public sealed class DomainException(DomainErrorKind kind, string message, Exception? innerException = null)
    : Exception(message, innerException)
{
    public DomainErrorKind Kind { get; } = kind;
}

/// <summary>Materialized parameter values in enumeration order, with stable encodings for coverage and duplicate checks.</summary>
public sealed record ParameterDomain(Type ValueType, IReadOnlyList<object> Values, IReadOnlyList<string> CanonicalValues);

public static class DomainResolver
{
    /// <param name="traceActionElements">For a trace action parameter, resolve the element type of IReadOnlyList&lt;T&gt;.</param>
    public static ParameterDomain Resolve(ParameterInfo parameter, bool traceActionElements = false, DomainOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(parameter);
        options ??= new DomainOptions();
        DomainValueCodec.ValidateOptions(options);

        var type = parameter.ParameterType;
        if (traceActionElements)
        {
            if (!type.IsGenericType || type.GetGenericTypeDefinition() != typeof(IReadOnlyList<>))
                throw Invalid("A trace action parameter must be IReadOnlyList<T>.");
            type = type.GetGenericArguments()[0];
        }
        if (type.IsByRef || type.ContainsGenericParameters)
            throw Invalid($"Unsupported domain parameter type {type}.");

        var range = parameter.GetCustomAttribute<IntRangeAttribute>();
        var source = parameter.GetCustomAttribute<FromDomainAttribute>();
        if (range is not null && source is not null)
            throw Invalid("A parameter cannot have both IntRange and FromDomain.");

        IReadOnlyList<object> raw;
        if (source is not null)
            raw = ResolveCustom(type, source.DomainType, options.MaxDomainValues);
        else if (range is not null)
            raw = ResolveRange(type, range, options.MaxDomainValues);
        else if (type == typeof(bool))
            raw = new object[] { false, true };
        else if (type.IsEnum)
            raw = ResolveEnum(type, options.MaxDomainValues);
        else
            throw Invalid($"No finite domain declared for {type}.");

        if (raw.Count == 0)
            throw Invalid("Domain is empty.");
        if (raw.Count > options.MaxDomainValues)
            throw Incomplete("Domain value limit exceeded.");

        var values = new object[raw.Count];
        var encodings = new string[raw.Count];
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < raw.Count; i++)
        {
            object? value;
            try { value = raw[i]; }
            catch (Exception ex) { throw Invalid($"Domain failed reading value {i}.", ex); }
            if (value is null || !type.IsInstanceOfType(value))
                throw Invalid($"Domain value {i} is null or does not match {type}.");
            var encoded = DomainValueCodec.Encode(value, options);
            if (!seen.Add(encoded))
                throw Invalid($"Domain contains a duplicate at index {i}.");
            values[i] = value;
            encodings[i] = encoded;
        }
        return new ParameterDomain(type, Array.AsReadOnly(values), Array.AsReadOnly(encodings));
    }

    private static IReadOnlyList<object> ResolveRange(Type type, IntRangeAttribute range, int limit)
    {
        if (type != typeof(int)) throw Invalid("IntRange requires an int parameter.");
        if (range.Min > range.Max) throw Invalid("IntRange minimum exceeds maximum.");
        var count = (long)range.Max - range.Min + 1;
        if (count > limit) throw Incomplete("Domain value limit exceeded.");
        var result = new object[(int)count];
        for (var i = 0; i < result.Length; i++) result[i] = (int)((long)range.Min + i);
        return result;
    }

    private static IReadOnlyList<object> ResolveEnum(Type type, int limit)
    {
        var distinct = new Dictionary<decimal, object>();
        foreach (var name in Enum.GetNames(type))
        {
            var value = Enum.Parse(type, name);
            var number = Convert.ToDecimal(value, System.Globalization.CultureInfo.InvariantCulture);
            distinct.TryAdd(number, value);
            if (distinct.Count > limit) throw Incomplete("Domain value limit exceeded.");
        }
        return distinct.OrderBy(pair => pair.Key).Select(pair => pair.Value).ToArray();
    }

    private static IReadOnlyList<object> ResolveCustom(Type valueType, Type providerType, int limit)
    {
        if (providerType is null || providerType.IsAbstract || providerType.IsInterface || providerType.ContainsGenericParameters)
            throw Invalid("Domain provider must be a concrete closed type.");
        var contract = typeof(IFiniteDomain<>).MakeGenericType(valueType);
        if (!contract.IsAssignableFrom(providerType))
            throw Invalid($"{providerType} does not implement IFiniteDomain<{valueType}>.");
        var ctor = providerType.GetConstructor(Type.EmptyTypes);
        if (ctor is null) throw Invalid("Domain provider needs a public parameterless constructor.");

        object instance;
        object? supplied;
        try
        {
            instance = ctor.Invoke(null);
            supplied = contract.GetMethod(nameof(IFiniteDomain<int>.GetValues))!.Invoke(instance, null);
        }
        catch (Exception ex)
        {
            throw Invalid("Domain provider threw during construction or GetValues.", Unwrap(ex));
        }
        if (supplied is null) throw Invalid("Domain provider returned null.");
        // The interface promises finite indexed access. Read no more than the configured bound.
        try
        {
            var listContract = typeof(IReadOnlyList<>).MakeGenericType(valueType);
            var count = (int)typeof(IReadOnlyCollection<>).MakeGenericType(valueType).GetProperty("Count")!.GetValue(supplied)!;
            if (count < 0) throw Invalid("Domain provider returned a negative Count.");
            if (count > limit) throw Incomplete("Domain value limit exceeded.");
            var item = listContract.GetProperty("Item")!;
            var result = new object[count];
            for (var i = 0; i < count; i++) result[i] = item.GetValue(supplied, new object[] { i })!;
            return result;
        }
        catch (DomainException) { throw; }
        catch (Exception ex) { throw Invalid("Domain provider threw while materializing values.", Unwrap(ex)); }
    }

    private static Exception Unwrap(Exception ex) => ex is TargetInvocationException { InnerException: not null } tie ? tie.InnerException! : ex;
    private static DomainException Invalid(string message, Exception? inner = null) => new(DomainErrorKind.Invalid, message, inner);
    private static DomainException Incomplete(string message) => new(DomainErrorKind.Incomplete, message);
}
