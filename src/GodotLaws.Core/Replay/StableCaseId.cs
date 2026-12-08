using System.Collections.Immutable;
using System.Text;
using System.Text.Json;

namespace GodotLaws.Core;

/// <summary>Canonical, bounded v1 case token. Decoding rejects non-canonical JSON and base64url.</summary>
public static class StableCaseId
{
    public const int MaxLength = 65_536;
    private const string Prefix = "glc1.";
    private sealed record Payload(int V, string L, string F, int[] P, int[] A);

    public static string Encode(CaseAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (address.Version != WorkerProtocol.CaseAddressVersion || string.IsNullOrWhiteSpace(address.LawId) ||
            address.LawId.Length > 4096 || !ValidFingerprint(address.CoverageFingerprint) ||
            address.ParameterIndices.IsDefault || address.ActionIndices.IsDefault ||
            address.ParameterIndices.Any(index => index < 0) || address.ActionIndices.Any(index => index < 0))
            throw new FormatException("Invalid case address.");
        var json = JsonSerializer.Serialize(new Payload(address.Version, address.LawId,
            address.CoverageFingerprint!, address.ParameterIndices.ToArray(), address.ActionIndices.ToArray()));
        var token = Prefix + Convert.ToBase64String(Encoding.UTF8.GetBytes(json)).TrimEnd('=')
            .Replace('+', '-').Replace('/', '_');
        if (token.Length > MaxLength) throw new FormatException("Case ID exceeds its maximum length.");
        return token;
    }

    public static CaseAddress Decode(string token)
    {
        if (token is null || token.Length <= Prefix.Length || token.Length > MaxLength ||
            !token.StartsWith(Prefix, StringComparison.Ordinal) ||
            token.AsSpan(Prefix.Length).IndexOfAnyExcept("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_".AsSpan()) >= 0)
            throw new FormatException("Invalid case ID prefix, characters, or length.");
        try
        {
            var encoded = token[Prefix.Length..].Replace('-', '+').Replace('_', '/');
            var bytes = Convert.FromBase64String(encoded.PadRight((encoded.Length + 3) / 4 * 4, '='));
            var json = new UTF8Encoding(false, true).GetString(bytes);
            var payload = JsonSerializer.Deserialize<Payload>(json) ?? throw new FormatException("Empty case ID payload.");
            if (payload.P is null || payload.A is null)
                throw new FormatException("Missing case indices.");
            var address = new CaseAddress(payload.V, payload.L, payload.F,
                payload.P.ToImmutableArray(), payload.A.ToImmutableArray());
            if (!string.Equals(Encode(address), token, StringComparison.Ordinal))
                throw new FormatException("Non-canonical case ID.");
            return address;
        }
        catch (Exception ex) when (ex is ArgumentException or DecoderFallbackException or JsonException)
        {
            throw new FormatException("Malformed case ID.", ex);
        }
    }

    private static bool ValidFingerprint(string? fingerprint) => fingerprint is { Length: 64 } &&
        fingerprint.All(ch => ch is >= '0' and <= '9' or >= 'a' and <= 'f');
}
