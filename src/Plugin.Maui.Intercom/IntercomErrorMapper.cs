using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Plugin.Maui.Intercom;

/// <summary>
///     A platform-neutral snapshot of an <c>NSError</c>, taken by the iOS implementation so the
///     mapping into <see cref="IntercomException" /> can be tested without a device.
/// </summary>
/// <param name="Description"><c>NSError.LocalizedDescription</c>.</param>
/// <param name="Code"><c>NSError.Code</c>.</param>
/// <param name="Domain"><c>NSError.Domain</c>.</param>
/// <param name="UserInfo">
///     <c>NSError.UserInfo</c>, with every value already converted to a <see cref="string" />,
///     a primitive, or — for a nested <c>NSError</c> such as <c>NSUnderlyingError</c> — another
///     <see cref="NativeErrorInfo" />.
/// </param>
internal sealed record NativeErrorInfo(
    string? Description,
    long Code,
    string? Domain,
    IReadOnlyList<KeyValuePair<string, object?>> UserInfo);

/// <summary>
///     Turns native Intercom failures into <see cref="IntercomException" />s that an error
///     tracker can make sense of on its own.
/// </summary>
/// <remarks>
///     <para>
///         Everything here was read off the shipped SDK binaries, not the documentation:
///     </para>
///     <list type="bullet">
///         <item>
///             Android (19.0.1, <c>Api$3</c>/<c>Api$4</c>): every HTTP failure is
///             <c>new IntercomError(1001, "ERROR - [HTTP " + status + "] - " + reason)</c>, the
///             reason being <c>ErrorStringExtractorKt.extractErrorString</c> over the response
///             body. The status therefore exists only inside the message.
///         </item>
///         <item>
///             iOS (19.14.0): the network layer formats <c>"HTTP Error: %ld %@"</c> (status plus
///             <c>NSHTTPURLResponse.localizedStringForStatusCode:</c>) and the binary carries the
///             <c>userInfo</c> keys <c>kIntercomHTTPStatusCode</c> and <c>kIntercomErrorCode</c>,
///             plus a <c>failWithErrorMessage:recoverySuggestion:errorCode:underlyingError:</c>
///             helper that fills the standard Foundation keys.
///         </item>
///     </list>
///     <para>
///         Credentials never leave this class: keys that name one are dropped, and any value that
///         looks like a JWT or a hex HMAC digest is replaced, in the message as well as in
///         <see cref="Exception.Data" />.
///     </para>
/// </remarks>
internal static partial class IntercomErrorMapper
{
    /// <summary><c>NSLocalizedDescriptionKey</c>.</summary>
    internal const string NSLocalizedDescription = "NSLocalizedDescription";

    /// <summary><c>NSLocalizedFailureReasonErrorKey</c>.</summary>
    internal const string NSLocalizedFailureReason = "NSLocalizedFailureReason";

    /// <summary><c>NSLocalizedRecoverySuggestionErrorKey</c>.</summary>
    internal const string NSLocalizedRecoverySuggestion = "NSLocalizedRecoverySuggestion";

    /// <summary><c>NSUnderlyingErrorKey</c>.</summary>
    internal const string NSUnderlyingError = "NSUnderlyingError";

    /// <summary>The HTTP status key the Intercom iOS SDK puts in <c>userInfo</c>.</summary>
    internal const string IosHttpStatusKey = "kIntercomHTTPStatusCode";

    /// <summary>The longest string value kept in <see cref="Exception.Data" />.</summary>
    internal const int MaxValueLength = 2048;

    private const string Redacted = "[redacted]";
    private const int MaxDepth = 4;

    // Key fragments that name a credential. Matched case-insensitively against the userInfo
    // key; "key" alone is deliberately absent because Foundation spells half its keys
    // "…Key" (NSErrorFailingURLKey).
    private static readonly string[] s_sensitiveKeyFragments =
    [
        "jwt", "token", "hash", "secret", "password", "passwd", "authorization", "cookie",
        "api_key", "apikey", "api-key", "credential", "signature"
    ];

    /// <summary>Maps an Android <c>IntercomError</c> (code and message).</summary>
    /// <param name="errorCode">The native code, or a negative value when the wrapper failed before the SDK did.</param>
    /// <param name="message">The native message.</param>
    public static IntercomException FromAndroid(int errorCode, string? message)
    {
        var text = Redact(string.IsNullOrWhiteSpace(message) ? "The Intercom operation failed." : message);
        int? code = errorCode < 0 ? null : errorCode;
        var status = ParseHttpStatus(text);

        var exception = new IntercomException(text, code) { HttpStatus = status };
        AddCommonData(exception, code, null, status);
        return exception;
    }

    /// <summary>Maps an iOS <c>NSError</c> snapshot.</summary>
    public static IntercomException FromApple(NativeErrorInfo? error)
    {
        if (error is null)
        {
            return new IntercomException("The Intercom operation failed and reported no error.");
        }

        var status = FindHttpStatus(error, 0);
        var code = (int)Math.Clamp(error.Code, int.MinValue, int.MaxValue);

        var exception = new IntercomException(BuildMessage(error, status), code, error.Domain)
        {
            HttpStatus = status
        };
        AddCommonData(exception, code, error.Domain, status);
        AddUserInfo(exception.Data, IntercomException.DataKeys.UserInfoPrefix, error, 0);
        return exception;
    }

    /// <summary>
    ///     Replaces anything in <paramref name="text" /> that looks like a JWT or a hex
    ///     HMAC-SHA256 digest.
    /// </summary>
    public static string Redact(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text;
        }

        text = JwtPattern().Replace(text, Redacted);
        text = HexDigestPattern().Replace(text, Redacted);
        text = BearerPattern().Replace(text, "$1" + Redacted);
        return text;
    }

    /// <summary>Whether a <c>userInfo</c> key names a credential.</summary>
    public static bool IsSensitiveKey(string key)
    {
        foreach (var fragment in s_sensitiveKeyFragments)
        {
            if (key.Contains(fragment, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Reads the HTTP status out of Android's <c>"ERROR - [HTTP 400] - …"</c> or iOS's <c>"HTTP Error: 400 …"</c>.</summary>
    public static int? ParseHttpStatus(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        var match = HttpStatusPattern().Match(text);
        return match.Success ? int.Parse(match.Groups["status"].Value, CultureInfo.InvariantCulture) : null;
    }

    /// <summary>
    ///     Pulls the server's reason out of an Intercom error body, the way Android's
    ///     <c>extractErrorString</c> does: <c>error</c> (string, object with <c>message</c>, or
    ///     array), else <c>errors</c> (array of strings or objects with <c>message</c>).
    /// </summary>
    public static string? TryExtractServerReason(string? body)
    {
        if (string.IsNullOrWhiteSpace(body) || body.TrimStart() is not ['{', ..])
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (root.ValueKind is not JsonValueKind.Object)
            {
                return null;
            }

            if (root.TryGetProperty("error", out var error))
            {
                return FromElement(error);
            }

            if (root.TryGetProperty("errors", out var errors))
            {
                return FromElement(errors);
            }

            return root.TryGetProperty("message", out var message) ? FromElement(message) : null;
        }
        catch (JsonException)
        {
            return null;
        }

        static string? FromElement(JsonElement element) => element.ValueKind switch
        {
            JsonValueKind.String => element.GetString(),
            JsonValueKind.Object => element.TryGetProperty("message", out var m) && m.ValueKind is JsonValueKind.String
                ? m.GetString()
                : null,
            JsonValueKind.Array => string.Join(" - ", element.EnumerateArray()
                .Select(FromElement)
                .Where(s => !string.IsNullOrWhiteSpace(s))) is { Length: > 0 } joined
                ? joined
                : null,
            _ => null
        };
    }

    private static string BuildMessage(NativeErrorInfo error, int? status)
    {
        var description = Clean(error.Description) ?? "The Intercom operation failed.";
        var builder = new StringBuilder();

        // Match Android's shape: the status first, whenever the description does not already
        // carry it ("HTTP Error: 400 bad request" does).
        if (status is { } s && ParseHttpStatus(description) != s)
        {
            builder.Append("[HTTP ").Append(s.ToString(CultureInfo.InvariantCulture)).Append("] ");
        }

        builder.Append(description);

        var seen = new HashSet<string>(StringComparer.Ordinal) { description };
        foreach (var detail in Details(error, 0))
        {
            if (seen.Add(detail))
            {
                builder.Append(" - ").Append(detail);
            }
        }

        return Redact(builder.ToString());
    }

    // Failure reason, recovery suggestion, any server reason found in a string value, then the
    // same for the underlying error chain.
    private static IEnumerable<string> Details(NativeErrorInfo error, int depth)
    {
        if (StringValue(error, NSLocalizedFailureReason) is { } reason)
        {
            yield return reason;
        }

        if (StringValue(error, NSLocalizedRecoverySuggestion) is { } suggestion)
        {
            yield return suggestion;
        }

        foreach (var (key, value) in error.UserInfo)
        {
            if (value is string body && !IsSensitiveKey(key) && TryExtractServerReason(body) is { } server
                && Clean(server) is { } cleanServer)
            {
                yield return cleanServer;
            }
        }

        if (depth < MaxDepth && Underlying(error) is { } underlying)
        {
            var head = Clean(underlying.Description);
            var prefix = $"caused by {underlying.Domain ?? "error"} {underlying.Code.ToString(CultureInfo.InvariantCulture)}";
            yield return head is null ? prefix : $"{prefix}: {head}";

            foreach (var detail in Details(underlying, depth + 1))
            {
                yield return detail;
            }
        }
    }

    private static int? FindHttpStatus(NativeErrorInfo error, int depth)
    {
        foreach (var (key, value) in error.UserInfo)
        {
            if (string.Equals(key, IosHttpStatusKey, StringComparison.Ordinal) && AsStatus(value) is { } fromKey)
            {
                return fromKey;
            }
        }

        if (ParseHttpStatus(error.Description) is { } fromText)
        {
            return fromText;
        }

        return depth < MaxDepth && Underlying(error) is { } underlying ? FindHttpStatus(underlying, depth + 1) : null;

        static int? AsStatus(object? value) => value switch
        {
            int i when i is >= 100 and <= 599 => i,
            long l when l is >= 100 and <= 599 => (int)l,
            double d when d is >= 100 and <= 599 => (int)d,
            string s when int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var p) && p is >= 100 and <= 599 => p,
            _ => null
        };
    }

    private static void AddCommonData(IntercomException exception, int? code, string? domain, int? status)
    {
        if (code is { } c)
        {
            exception.Data[IntercomException.DataKeys.ErrorCode] = c;
        }

        if (!string.IsNullOrEmpty(domain))
        {
            exception.Data[IntercomException.DataKeys.NativeDomain] = domain;
        }

        if (status is { } s)
        {
            exception.Data[IntercomException.DataKeys.HttpStatus] = s;
        }
    }

    private static void AddUserInfo(System.Collections.IDictionary data, string prefix, NativeErrorInfo error, int depth)
    {
        foreach (var (key, value) in error.UserInfo)
        {
            if (IsSensitiveKey(key))
            {
                continue;
            }

            if (value is NativeErrorInfo nested)
            {
                if (depth >= MaxDepth)
                {
                    continue;
                }

                var nestedPrefix = prefix + key + ".";
                if (nested.Domain is { Length: > 0 } nestedDomain)
                {
                    data[nestedPrefix + "Domain"] = nestedDomain;
                }

                data[nestedPrefix + "Code"] = nested.Code;
                if (Clean(nested.Description) is { } nestedDescription)
                {
                    data[nestedPrefix + "Description"] = Truncate(nestedDescription);
                }

                AddUserInfo(data, nestedPrefix + "UserInfo.", nested, depth + 1);
                continue;
            }

            if (Primitive(value) is { } primitive)
            {
                data[prefix + key] = primitive;
            }
        }
    }

    private static object? Primitive(object? value) => value switch
    {
        null => null,
        string s => Truncate(Redact(s)),
        bool or int or long or double or float or short or byte or uint or ulong or decimal => value,
        _ => Truncate(Redact(Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty))
    };

    private static NativeErrorInfo? Underlying(NativeErrorInfo error)
    {
        foreach (var (key, value) in error.UserInfo)
        {
            if (string.Equals(key, NSUnderlyingError, StringComparison.Ordinal) && value is NativeErrorInfo nested)
            {
                return nested;
            }
        }

        return null;
    }

    private static string? StringValue(NativeErrorInfo error, string key)
    {
        foreach (var (k, value) in error.UserInfo)
        {
            if (string.Equals(k, key, StringComparison.Ordinal) && value is string s)
            {
                return Clean(s);
            }
        }

        return null;
    }

    private static string? Clean(string? text) =>
        string.IsNullOrWhiteSpace(text) ? null : Truncate(Redact(text.Trim()));

    private static string Truncate(string text) =>
        text.Length <= MaxValueLength ? text : string.Concat(text.AsSpan(0, MaxValueLength), "…");

    // Three Base64Url segments, the first starting with the encoding of '{"' — every JWT header.
    [GeneratedRegex(@"eyJ[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+\.[A-Za-z0-9_-]*")]
    private static partial Regex JwtPattern();

    // An HMAC-SHA256 digest (user_hash) is 64 hex characters; anything 32+ is treated alike.
    [GeneratedRegex(@"(?<![A-Za-z0-9])[A-Fa-f0-9]{32,}(?![A-Za-z0-9])")]
    private static partial Regex HexDigestPattern();

    [GeneratedRegex(@"(?i)\b((?:Bearer|Basic)\s+)[A-Za-z0-9._~+/=-]{8,}")]
    private static partial Regex BearerPattern();

    [GeneratedRegex(@"(?:\[HTTP\s+|HTTP Error:\s*)(?<status>[1-5]\d\d)\b")]
    private static partial Regex HttpStatusPattern();
}
