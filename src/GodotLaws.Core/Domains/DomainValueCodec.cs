using System.Collections;
using System.Collections.Immutable;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

namespace GodotLaws.Core;

/// <summary>
/// Encodes the supported immutable data shape. Authors remain responsible for deterministic,
/// immutable values; reflection cannot establish purity of getters or provider code.
/// </summary>
public static class DomainValueCodec
{
    public static string Encode(object value, DomainOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(value);
        options ??= new DomainOptions();
        ValidateOptions(options);
        var writer = new Walker(options, options.MaxEncodedLength, false);
        writer.Write(value, 0);
        return writer.Result;
    }

    /// <summary>Stable, bounded diagnostic text. Truncation never changes the canonical encoding.</summary>
    public static string Format(object value, int maxLength = 2_048, DomainOptions? options = null)
    {
        const string marker = "…[truncated]";
        if (maxLength < marker.Length) throw new ArgumentOutOfRangeException(nameof(maxLength), "Display limit must fit the truncation marker.");
        ArgumentNullException.ThrowIfNull(value);
        options ??= new DomainOptions();
        ValidateOptions(options);
        var writer = new Walker(options, maxLength, true);
        try { writer.Write(value, 0); return writer.Result; }
        catch (DisplayTruncatedException)
        {
            var prefix = writer.Result;
            return prefix[..Math.Min(prefix.Length, maxLength - marker.Length)] + marker;
        }
    }

    internal static void ValidateOptions(DomainOptions options)
    {
        if (options.MaxDomainValues < 1 || options.MaxValueDepth < 0 ||
            options.MaxEncodedLength < 1 || options.MaxCollectionElements < 0)
            throw new ArgumentOutOfRangeException(nameof(options), "Domain limits must be positive (depth and collection count may be zero).");
    }

    private sealed class DisplayTruncatedException : Exception;

    private sealed class Walker(DomainOptions options, int maxLength, bool display)
    {
        private readonly StringBuilder _builder = new();
        private readonly HashSet<object> _active = new(ReferenceEqualityComparer.Instance);
        public string Result => _builder.ToString();

        private void Add(string text)
        {
            if ((long)_builder.Length + text.Length > maxLength)
            {
                if (display)
                {
                    _builder.Append(text.AsSpan(0, Math.Max(0, maxLength - _builder.Length)));
                    throw new DisplayTruncatedException();
                }
                throw new DomainException(DomainErrorKind.Incomplete, "Canonical encoding length limit exceeded.");
            }
            _builder.Append(text);
        }

        public void Write(object value, int depth)
        {
            if (depth > options.MaxValueDepth)
                throw new DomainException(DomainErrorKind.Incomplete, "Value depth limit exceeded.");
            var type = value.GetType();
            Add(TypeId(type));
            Add(":");
            if (TryPrimitive(value, type, out var primitive))
            {
                if (display && type.IsEnum && Enum.GetName(type, value) is { } name)
                    Add(name + " (" + primitive + ")");
                else Add(primitive);
                return;
            }

            var tracked = !type.IsValueType;
            if (tracked && !_active.Add(value))
                throw new DomainException(DomainErrorKind.Invalid, "Cyclic value graph.");
            try
            {
                if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(ImmutableArray<>))
                {
                    WriteArray(value, type, depth);
                    return;
                }
                WriteRecord(value, type, depth);
            }
            finally { if (tracked) _active.Remove(value); }
        }

        private void WriteArray(object value, Type type, int depth)
        {
            try
            {
                if ((bool)type.GetProperty("IsDefault")!.GetValue(value)!)
                    throw new DomainException(DomainErrorKind.Invalid, "Default ImmutableArray is unsupported.");
                var count = (int)type.GetProperty("Length")!.GetValue(value)!;
                if (count > options.MaxCollectionElements)
                    throw new DomainException(DomainErrorKind.Incomplete, "Collection element limit exceeded.");
                var item = type.GetProperty("Item")!;
                Add("[");
                for (var i = 0; i < count; i++)
                {
                    if (i > 0) Add(",");
                    var element = item.GetValue(value, new object[] { i });
                    if (element is null) throw new DomainException(DomainErrorKind.Invalid, "Null collection element is unsupported.");
                    Write(element, depth + 1);
                }
                Add("]");
            }
            catch (DisplayTruncatedException) { throw; }
            catch (DomainException) { throw; }
            catch (Exception ex) { throw new DomainException(DomainErrorKind.Invalid, "Cannot read ImmutableArray.", Unwrap(ex)); }
        }

        private void WriteRecord(object value, Type type, int depth)
        {
            if (!IsRecord(type)) throw new DomainException(DomainErrorKind.Invalid, $"Unsupported value type {type}.");
            if (type.BaseType != (type.IsValueType ? typeof(ValueType) : typeof(object)))
                throw new DomainException(DomainErrorKind.Invalid, "Inherited record state is unsupported.");
            var properties = type.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly)
                .OrderBy(p => p.Name, StringComparer.Ordinal).ToArray();
            var fields = type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
            var backingFields = new FieldInfo[properties.Length];
            foreach (var property in properties)
            {
                if (property.GetIndexParameters().Length != 0 || property.GetMethod is null ||
                    property.SetMethod is { } setter && !setter.ReturnParameter.GetRequiredCustomModifiers().Contains(typeof(IsExternalInit)))
                    throw new DomainException(DomainErrorKind.Invalid, $"Record member {property.Name} is mutable or unreadable.");
                var backing = type.GetField($"<{property.Name}>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
                if (backing is null || !backing.IsDefined(typeof(CompilerGeneratedAttribute)) || !backing.IsInitOnly || backing.FieldType != property.PropertyType)
                    throw new DomainException(DomainErrorKind.Invalid, $"Record member {property.Name} is not a stored property.");
                backingFields[Array.IndexOf(properties, property)] = backing;
            }
            if (fields.Any(f => !backingFields.Contains(f)))
                throw new DomainException(DomainErrorKind.Invalid, "Record has hidden or mutable field state.");
            Add("{");
            for (var i = 0; i < properties.Length; i++)
            {
                if (i > 0) Add(",");
                Add(JsonSerializer.Serialize(properties[i].Name));
                Add("=");
                object? member;
                try { member = backingFields[i].GetValue(value); }
                catch (Exception ex) { throw new DomainException(DomainErrorKind.Invalid, $"Cannot read record member {properties[i].Name}.", Unwrap(ex)); }
                if (member is null) throw new DomainException(DomainErrorKind.Invalid, "Null record member is unsupported.");
                Write(member, depth + 1);
            }
            Add("}");
        }
    }

    private static bool IsRecord(Type type) => type.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
        .Any(m => m.Name is "<Clone>$" or "PrintMembers" && m.DeclaringType == type);

    private static bool TryPrimitive(object value, Type type, out string encoded)
    {
        encoded = "";
        if (type == typeof(string))
        {
            var str = (string)value;
            for (var i = 0; i < str.Length; i++)
            {
                if (char.IsHighSurrogate(str[i]))
                {
                    if (i + 1 >= str.Length || !char.IsLowSurrogate(str[i + 1]))
                        throw new DomainException(DomainErrorKind.Invalid, "Malformed UTF-16 string.");
                    i++;
                }
                else if (char.IsLowSurrogate(str[i]))
                    throw new DomainException(DomainErrorKind.Invalid, "Malformed UTF-16 string.");
            }
            encoded = JsonSerializer.Serialize(str);
            return true;
        }
        if (type == typeof(char)) { encoded = ((int)(char)value).ToString("X4", CultureInfo.InvariantCulture); return true; }
        if (type == typeof(bool)) { encoded = (bool)value ? "true" : "false"; return true; }
        if (type.IsEnum)
        {
            var underlying = Enum.GetUnderlyingType(type);
            encoded = ((IFormattable)Convert.ChangeType(value, underlying, CultureInfo.InvariantCulture)!).ToString(null, CultureInfo.InvariantCulture);
            return true;
        }
        if (type == typeof(float)) { encoded = BitConverter.SingleToUInt32Bits((float)value).ToString("X8", CultureInfo.InvariantCulture); return true; }
        if (type == typeof(double)) { encoded = BitConverter.DoubleToUInt64Bits((double)value).ToString("X16", CultureInfo.InvariantCulture); return true; }
        if (type == typeof(decimal))
        {
            encoded = string.Join("-", decimal.GetBits((decimal)value).Select(x => x.ToString("X8", CultureInfo.InvariantCulture)));
            return true;
        }
        if (type == typeof(byte) || type == typeof(sbyte) || type == typeof(short) || type == typeof(ushort) ||
            type == typeof(int) || type == typeof(uint) || type == typeof(long) || type == typeof(ulong))
        {
            encoded = ((IFormattable)value).ToString(null, CultureInfo.InvariantCulture);
            return true;
        }
        return false;
    }

    private static string TypeId(Type type)
    {
        if (type.IsArray || type.IsPointer || type.IsByRef || type.ContainsGenericParameters)
            throw new DomainException(DomainErrorKind.Invalid, $"Unsupported type {type}.");
        var assembly = type.Assembly.GetName().Name ?? throw new DomainException(DomainErrorKind.Invalid, "Unnamed assembly.");
        if (!type.IsGenericType) return assembly + "/" + type.FullName;
        var definition = type.GetGenericTypeDefinition();
        return assembly + "/" + definition.FullName + "<" + string.Join(",", type.GetGenericArguments().Select(TypeId)) + ">";
    }

    private static Exception Unwrap(Exception ex) => ex is TargetInvocationException { InnerException: not null } tie ? tie.InnerException! : ex;
}
