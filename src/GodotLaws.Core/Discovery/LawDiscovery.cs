using System.Reflection;

namespace GodotLaws.Core;

public enum DiscoveredLawKind { Finite, Trace }

public enum ParameterDomainKind { Boolean, Enum, IntegerRange, Custom }

public sealed record LawParameterDescriptor(
    ParameterInfo Parameter,
    Type ValueType,
    ParameterDomainKind DomainKind,
    IntRangeAttribute? IntegerRange,
    Type? DomainType);

public sealed record LawDescriptor(
    string Identifier,
    string Name,
    DiscoveredLawKind Kind,
    MethodInfo Method,
    IReadOnlyList<LawParameterDescriptor> Parameters,
    int? MaxDepth);

public sealed record DiscoveryDiagnostic(string Code, string Message, string? Identifier = null);

public sealed record DiscoveryResult(
    IReadOnlyList<LawDescriptor> Laws,
    IReadOnlyList<DiscoveryDiagnostic> Diagnostics)
{
    public bool IsValid => Diagnostics.Count == 0;

    // Selection never hides an invalid attributed method elsewhere in the assembly.
    public LawSelectionResult Select(string? selector = null)
    {
        if (!IsValid)
            return new([], [new("InvalidSuite", "The law suite has discovery errors.")]);

        if (selector is null)
            return new(Laws, []);

        var exact = Laws.FirstOrDefault(law => string.Equals(law.Identifier, selector, StringComparison.Ordinal));
        if (exact is not null)
            return new([exact], []);

        var matches = Laws.Where(law => string.Equals(law.Method.Name, selector, StringComparison.Ordinal)).ToArray();
        return matches.Length switch
        {
            0 => new([], [new("NoMatches", $"No law matches '{selector}'.")]),
            1 => new(matches, []),
            _ => new([], [new("AmbiguousSelector", $"'{selector}' matches multiple laws: {string.Join(", ", matches.Select(law => law.Identifier))}.")])
        };
    }
}

public sealed record LawSelectionResult(
    IReadOnlyList<LawDescriptor> Laws,
    IReadOnlyList<DiscoveryDiagnostic> Diagnostics)
{
    public bool IsValid => Diagnostics.Count == 0;
}

public static class LawDiscovery
{
    private const BindingFlags MethodFlags = BindingFlags.Public | BindingFlags.NonPublic |
                                             BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly;

    public static DiscoveryResult Discover(Assembly assembly) => Discover(assembly.GetTypes());

    public static DiscoveryResult Discover(IEnumerable<Type> types)
    {
        ArgumentNullException.ThrowIfNull(types);
        var laws = new List<LawDescriptor>();
        var diagnostics = new List<DiscoveryDiagnostic>();

        foreach (var method in types.Distinct().SelectMany(type => type.GetMethods(MethodFlags)))
        {
            var finite = method.GetCustomAttribute<LawAttribute>();
            var trace = method.GetCustomAttribute<TraceLawAttribute>();
            if (finite is null && trace is null)
                continue;

            var identifier = GetIdentifier(method);
            var errors = new List<string>();
            if (finite is not null && trace is not null)
                errors.Add("A method cannot have both Law and TraceLaw attributes.");
            if (!method.IsPublic || !method.IsStatic)
                errors.Add("Law methods must be public and static.");
            if (method.IsGenericMethod || method.ContainsGenericParameters || method.DeclaringType?.ContainsGenericParameters == true)
                errors.Add("Law methods must be non-generic and declaring types must be closed.");
            if (method.ReturnType != typeof(bool))
                errors.Add("Law methods must return bool synchronously.");

            var name = finite?.Name ?? trace!.Name;
            if (string.IsNullOrWhiteSpace(name))
                errors.Add("Law display names must be nonempty.");
            if (trace is { MaxDepth: < 0 })
                errors.Add("Trace MaxDepth must be nonnegative.");

            var parameters = method.GetParameters();
            if (trace is not null && (parameters.Length != 2 || !TryGetActionType(parameters[1].ParameterType, out _)))
                errors.Add("Trace laws require exactly two parameters; the second must be IReadOnlyList<TAction>.");

            var parameterDescriptors = new List<LawParameterDescriptor>();
            foreach (var parameter in parameters)
            {
                if (parameter.ParameterType.IsByRef || parameter.IsOut || parameter.IsIn || parameter.IsOptional ||
                    parameter.HasDefaultValue || parameter.GetCustomAttribute<ParamArrayAttribute>() is not null)
                    errors.Add($"Parameter '{parameter.Name}' cannot be ref, out, in, optional, or params.");

                var isAction = trace is not null && parameter.Position == 1;
                var valueType = isAction && TryGetActionType(parameter.ParameterType, out var actionType)
                    ? actionType!
                    : parameter.ParameterType;
                var range = parameter.GetCustomAttribute<IntRangeAttribute>();
                var domain = parameter.GetCustomAttribute<FromDomainAttribute>();
                if (range is not null && domain is not null)
                    errors.Add($"Parameter '{parameter.Name}' has conflicting domain attributes.");

                ParameterDomainKind? domainKind = null;
                if (range is not null)
                {
                    if (valueType != typeof(int))
                        errors.Add($"IntRange on '{parameter.Name}' requires an int value.");
                    if (range.Min > range.Max)
                        errors.Add($"IntRange on '{parameter.Name}' has Min greater than Max.");
                    domainKind = ParameterDomainKind.IntegerRange;
                }
                else if (domain is not null)
                {
                    if (!IsValidDomainProvider(domain.DomainType, valueType))
                        errors.Add($"FromDomain on '{parameter.Name}' requires a concrete provider with a public parameterless constructor implementing IFiniteDomain<{FormatType(valueType)}>.");
                    domainKind = ParameterDomainKind.Custom;
                }
                else if (valueType == typeof(bool))
                    domainKind = ParameterDomainKind.Boolean;
                else if (valueType.IsEnum)
                    domainKind = ParameterDomainKind.Enum;
                else
                    errors.Add($"Parameter '{parameter.Name}' requires a finite domain (IntRange for int or FromDomain for a custom provider).");

                if (domainKind is { } kind)
                    parameterDescriptors.Add(new(parameter, valueType, kind, range, domain?.DomainType));
            }

            if (errors.Count == 0)
                laws.Add(new(identifier, name, trace is null ? DiscoveredLawKind.Finite : DiscoveredLawKind.Trace,
                    method, parameterDescriptors, trace?.MaxDepth));
            else
                diagnostics.AddRange(errors.Select(error => new DiscoveryDiagnostic("InvalidLaw", error, identifier)));
        }

        laws.Sort((left, right) => StringComparer.Ordinal.Compare(left.Identifier, right.Identifier));
        foreach (var group in laws.GroupBy(law => law.Identifier, StringComparer.Ordinal).Where(group => group.Skip(1).Any()))
            diagnostics.Add(new("IdentifierCollision", $"Multiple laws have the identifier '{group.Key}'.", group.Key));
        diagnostics.Sort((left, right) =>
        {
            var byId = StringComparer.Ordinal.Compare(left.Identifier, right.Identifier);
            return byId != 0 ? byId : StringComparer.Ordinal.Compare(left.Message, right.Message);
        });
        if (laws.Count == 0 && diagnostics.Count == 0)
            diagnostics.Add(new("EmptySuite", "No attributed laws were discovered."));
        return new(laws, diagnostics);
    }

    public static string GetIdentifier(MethodInfo method)
    {
        ArgumentNullException.ThrowIfNull(method);
        return $"{FormatType(method.DeclaringType!)}.{method.Name}({string.Join(",", method.GetParameters().Select(parameter => FormatType(parameter.ParameterType)))})";
    }

    private static bool TryGetActionType(Type type, out Type? actionType)
    {
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IReadOnlyList<>))
        {
            actionType = type.GetGenericArguments()[0];
            return true;
        }
        actionType = null;
        return false;
    }

    private static bool IsValidDomainProvider(Type? provider, Type valueType)
    {
        if (provider is null || provider.IsAbstract || provider.IsInterface || provider.ContainsGenericParameters ||
            (!provider.IsClass && !provider.IsValueType))
            return false;
        if (provider.GetConstructor(Type.EmptyTypes) is null)
            return false;
        return provider.GetInterfaces().Any(contract => contract.IsGenericType &&
            contract.GetGenericTypeDefinition() == typeof(IFiniteDomain<>) &&
            contract.GetGenericArguments()[0] == valueType);
    }

    private static string FormatType(Type type)
    {
        if (type.IsGenericParameter)
            return type.Name;
        if (type.IsByRef)
            return $"{FormatType(type.GetElementType()!)}&";
        if (type.IsPointer)
            return $"{FormatType(type.GetElementType()!)}*";
        if (type.IsArray)
            return $"{FormatType(type.GetElementType()!)}[{new string(',', type.GetArrayRank() - 1)}]";
        var names = new Stack<Type>();
        for (var current = type; current is not null; current = current.DeclaringType)
            names.Push(current);
        var arguments = type.IsGenericType ? type.GetGenericArguments() : Type.EmptyTypes;
        var argumentIndex = 0;
        var parts = new List<string>();
        while (names.TryPop(out var current))
        {
            var tick = current.Name.IndexOf('`');
            var name = tick < 0 ? current.Name : current.Name[..tick];
            var arity = tick < 0 ? 0 : int.Parse(current.Name[(tick + 1)..], System.Globalization.CultureInfo.InvariantCulture);
            if (arity > 0)
            {
                name += "<" + string.Join(",", arguments.Skip(argumentIndex).Take(arity).Select(FormatType)) + ">";
                argumentIndex += arity;
            }
            parts.Add(name);
        }
        return (type.Namespace is null ? "" : type.Namespace + ".") + string.Join(".", parts);
    }
}
