using System.Security.Cryptography;
using System.Text;

namespace GodotLaws.Core;

/// <summary>Suite-wide protected-input and canonical-domain fingerprint, independent of executed binaries.</summary>
public static class CoverageFingerprint
{
    public const int AlgorithmVersion = 1;

    public static string Create(IEnumerable<LawDescriptor> laws,
        IReadOnlyDictionary<string, ParameterDomain[]> domains, ReplayContext? context = null)
    {
        ArgumentNullException.ThrowIfNull(laws);
        ArgumentNullException.ThrowIfNull(domains);
        var inputs = context is null ? [] : context.ProtectedInputs.IsDefault
            ? throw new ArgumentException("Protected inputs cannot be a default array.", nameof(context))
            : context.ProtectedInputs.ToArray();
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, new UTF8Encoding(false, true), true);
        Write(writer, "GodotLaws.Coverage.v1");
        var paths = new HashSet<string>(StringComparer.Ordinal);
        if (inputs.Any(input => input is null))
            throw new ArgumentException("Protected inputs cannot contain null entries.", nameof(context));
        foreach (var input in inputs.OrderBy(input => input.Path, StringComparer.Ordinal))
        {
            ValidatePath(input.Path);
            if (!paths.Add(input.Path)) throw new ArgumentException($"Duplicate protected path '{input.Path}'.", nameof(context));
            Write(writer, input.Path);
            Write(writer, NormalizeHash(input.Sha256));
        }
        writer.Write(-1);
        foreach (var law in laws.OrderBy(law => law.Identifier, StringComparer.Ordinal))
        {
            Write(writer, law.Identifier);
            writer.Write((byte)law.Kind);
            writer.Write(law.MaxDepth ?? -1);
            if (!domains.TryGetValue(law.Identifier, out var parameters))
                throw new ArgumentException($"Missing domains for {law.Identifier}.", nameof(domains));
            writer.Write(parameters.Length);
            foreach (var domain in parameters)
            {
                writer.Write(domain.CanonicalValues.Count);
                foreach (var value in domain.CanonicalValues) Write(writer, value);
            }
        }
        writer.Flush();
        return Convert.ToHexString(SHA256.HashData(stream.ToArray())).ToLowerInvariant();
    }

    private static void Write(BinaryWriter writer, string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        writer.Write(bytes.Length);
        writer.Write(bytes);
    }

    private static void ValidatePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.StartsWith('/') || path.Contains('\\') ||
            path.Contains(':'))
            throw new ArgumentException($"Protected input path must be normalized and relative: '{path}'.");
        var parts = path.Split('/');
        var seenName = false;
        foreach (var part in parts)
        {
            if (part is "" or "." || part == ".." && seenName)
                throw new ArgumentException($"Protected input path must be normalized and relative: '{path}'.");
            if (part != "..") seenName = true;
        }
        if (!seenName)
            throw new ArgumentException($"Protected input path must name a file: '{path}'.");
    }

    private static string NormalizeHash(string hash)
    {
        if (hash is null || hash.Length != 64 || !hash.All(Uri.IsHexDigit))
            throw new ArgumentException("Protected input hash must be 64 hexadecimal characters.");
        return hash.ToLowerInvariant();
    }
}
