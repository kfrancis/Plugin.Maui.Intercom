namespace Plugin.Maui.Intercom.Tests;

/// <summary>
///     The device-free half of native error conversion. The inputs mirror what the shipped SDKs
///     produce, read off the binaries: Android 19.0.1 formats every HTTP failure as
///     <c>IntercomError(1001, "ERROR - [HTTP &lt;status&gt;] - &lt;reason&gt;")</c>; iOS 19.14.0 formats
///     <c>"HTTP Error: %ld %@"</c> and carries <c>kIntercomHTTPStatusCode</c> in <c>userInfo</c>.
/// </summary>
public sealed class IntercomErrorMapperTests
{
    // A syntactically valid HS256 token; the signature is junk, which does not matter here.
    private const string Jwt =
        "eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9.eyJ1c2VyX2lkIjoidXNlci0xMjMifQ.c2lnbmF0dXJlLWJ5dGVzLWhlcmU";

    private const string UserHash = "3f1c2a9b8e7d6c5b4a3f2e1d0c9b8a7f6e5d4c3b2a1f0e9d8c7b6a5f4e3d2c1b";

    // ── Android ─────────────────────────────────────────────────────────────

    [Test]
    [Arguments("ERROR - [HTTP 401] - Identity Verification check failed: HMAC is required", 401)]
    [Arguments("ERROR - [HTTP 400] - user_id from the intercom_user_jwt payload does not match provided user_id", 400)]
    [Arguments("Fetching Help Center collections failed", null)]
    public async Task AndroidStatusIsParsedFromTheMessage(string message, int? status)
    {
        var exception = IntercomErrorMapper.FromAndroid(1001, message);

        await Assert.That(exception.HttpStatus).IsEqualTo(status);
        await Assert.That(exception.ErrorCode).IsEqualTo(1001);
        await Assert.That(exception.Message).IsEqualTo(message);
        await Assert.That(exception.Data[IntercomException.DataKeys.ErrorCode]).IsEqualTo(1001);
        await Assert.That(exception.Data.Contains(IntercomException.DataKeys.HttpStatus)).IsEqualTo(status is not null);
        await Assert.That(exception.NativeDomain).IsNull();
    }

    [Test]
    public async Task AndroidWrapperFailureHasNoCode()
    {
        var exception = IntercomErrorMapper.FromAndroid(-1, null);

        await Assert.That(exception.ErrorCode).IsNull();
        await Assert.That(exception.Message).IsEqualTo("The Intercom operation failed.");
        await Assert.That(exception.Data.Count).IsEqualTo(0);
    }

    [Test]
    public async Task AndroidMessageIsRedacted()
    {
        var exception = IntercomErrorMapper.FromAndroid(1001, $"ERROR - [HTTP 400] - bad token {Jwt}");

        await Assert.That(exception.Message).DoesNotContain(Jwt);
        await Assert.That(exception.Message).Contains("[redacted]");
        await Assert.That(exception.HttpStatus).IsEqualTo(400);
    }

    // ── iOS ─────────────────────────────────────────────────────────────────

    [Test]
    public async Task NullErrorStillProducesAnException()
    {
        var exception = IntercomErrorMapper.FromApple(null);

        await Assert.That(exception.Message).IsEqualTo("The Intercom operation failed and reported no error.");
        await Assert.That(exception.ErrorCode).IsNull();
    }

    [Test]
    public async Task IosDescriptionAlreadyCarryingTheStatusIsNotPrefixed()
    {
        var exception = IntercomErrorMapper.FromApple(Error(
            "HTTP Error: 400 bad request", 400, "io.intercom.ios.error.network",
            ("kIntercomHTTPStatusCode", 400L)));

        await Assert.That(exception.Message).IsEqualTo("HTTP Error: 400 bad request");
        await Assert.That(exception.HttpStatus).IsEqualTo(400);
        await Assert.That(exception.ErrorCode).IsEqualTo(400);
        await Assert.That(exception.NativeDomain).IsEqualTo("io.intercom.ios.error.network");
        await Assert.That(exception.Data[IntercomException.DataKeys.HttpStatus]).IsEqualTo(400);
        await Assert.That(exception.Data[IntercomException.DataKeys.NativeDomain]).IsEqualTo("io.intercom.ios.error.network");
        await Assert.That(exception.Data["Intercom.UserInfo.kIntercomHTTPStatusCode"]).IsEqualTo(400L);
    }

    [Test]
    public async Task IosWrapperErrorSurfacesReasonSuggestionAndUnderlyingStatus()
    {
        var underlying = Error(
            "HTTP Error: 400 bad request", 400, "io.intercom.ios.error.network",
            ("kIntercomHTTPStatusCode", 400L),
            ("body", """{"type":"error.list","errors":[{"code":"parameter_invalid","message":"user_id from the intercom_user_jwt payload does not match provided user_id"}]}"""));
        var exception = IntercomErrorMapper.FromApple(Error(
            "Failed to register user", 1001, "IntercomSDKErrorDomain",
            ("NSLocalizedRecoverySuggestion", "identity verification is not setup correctly"),
            ("NSUnderlyingError", underlying)));

        await Assert.That(exception.HttpStatus).IsEqualTo(400);
        await Assert.That(exception.Message).StartsWith("[HTTP 400] Failed to register user");
        await Assert.That(exception.Message).Contains("identity verification is not setup correctly");
        await Assert.That(exception.Message).Contains("caused by io.intercom.ios.error.network 400: HTTP Error: 400 bad request");
        await Assert.That(exception.Message).Contains("user_id from the intercom_user_jwt payload does not match provided user_id");

        await Assert.That(exception.Data["Intercom.UserInfo.NSUnderlyingError.Domain"]).IsEqualTo("io.intercom.ios.error.network");
        await Assert.That(exception.Data["Intercom.UserInfo.NSUnderlyingError.Code"]).IsEqualTo(400L);
        await Assert.That(exception.Data["Intercom.UserInfo.NSUnderlyingError.UserInfo.kIntercomHTTPStatusCode"]).IsEqualTo(400L);
        await Assert.That(exception.Data["Intercom.UserInfo.NSLocalizedRecoverySuggestion"])
            .IsEqualTo("identity verification is not setup correctly");
    }

    [Test]
    public async Task IosStatusFallsBackToTheDescription()
    {
        var exception = IntercomErrorMapper.FromApple(Error("HTTP Error: 401 unauthorized", 401, "io.intercom.ios.error.network"));

        await Assert.That(exception.HttpStatus).IsEqualTo(401);
    }

    [Test]
    public async Task IosFailureReasonIsAppendedOnce()
    {
        var exception = IntercomErrorMapper.FromApple(Error(
            "Failed to update user", 7, "IntercomSDKErrorDomain",
            ("NSLocalizedFailureReason", "Failed to update user"),
            ("NSLocalizedRecoverySuggestion", "requires a user to be logged in.")));

        await Assert.That(exception.Message).IsEqualTo("Failed to update user - requires a user to be logged in.");
        await Assert.That(exception.HttpStatus).IsNull();
    }

    [Test]
    public async Task IosCredentialsNeverReachMessageOrData()
    {
        var exception = IntercomErrorMapper.FromApple(Error(
            $"HTTP Error: 400 bad request {Jwt}", 400, "io.intercom.ios.error.network",
            ("intercom_user_jwt", Jwt),
            ("user_hash", UserHash),
            ("Authorization", "Basic dXNlcjpwYXNzd29yZA=="),
            ("NSLocalizedFailureReason", $"rejected hash {UserHash}"),
            ("NSErrorFailingURLStringKey", $"https://api.example/messenger?jwt={Jwt}"),
            ("headers", "Authorization: Bearer abcdefghijklmnop"),
            ("NSUnderlyingError", Error($"nested {Jwt}", 1, "x", ("token", "secret-token-value")))));

        var everything = string.Join("\n", exception.Data.Keys.Cast<object>()
            .Select(k => $"{k}={exception.Data[k]}")
            .Append(exception.Message));

        await Assert.That(everything).DoesNotContain(Jwt);
        await Assert.That(everything).DoesNotContain(UserHash);
        await Assert.That(everything).DoesNotContain("dXNlcjpwYXNzd29yZA==");
        await Assert.That(everything).DoesNotContain("abcdefghijklmnop");
        await Assert.That(everything).DoesNotContain("secret-token-value");
        await Assert.That(exception.Data.Contains("Intercom.UserInfo.intercom_user_jwt")).IsFalse();
        await Assert.That(exception.Data.Contains("Intercom.UserInfo.user_hash")).IsFalse();
        await Assert.That(exception.Data.Contains("Intercom.UserInfo.Authorization")).IsFalse();
        // A non-credential key survives, with its value redacted.
        await Assert.That(exception.Data.Contains("Intercom.UserInfo.NSErrorFailingURLStringKey")).IsTrue();
    }

    [Test]
    public async Task DataHoldsOnlyStringsAndPrimitives()
    {
        var exception = IntercomErrorMapper.FromApple(Error(
            "HTTP Error: 500 internal server error", 500, "io.intercom.ios.error.network",
            ("kIntercomHTTPStatusCode", 500L),
            ("retryable", true),
            ("elapsed", 1.5),
            ("NSUnderlyingError", Error("timeout", -1001, "NSURLErrorDomain"))));

        foreach (var value in exception.Data.Values)
        {
            await Assert.That(value is string or int or long or double or bool).IsTrue();
        }
    }

    [Test]
    public async Task LongValuesAreTruncated()
    {
        var exception = IntercomErrorMapper.FromApple(Error(
            "x", 1, "d", ("body", new string('z', IntercomErrorMapper.MaxValueLength * 2))));

        var body = (string)exception.Data["Intercom.UserInfo.body"]!;
        await Assert.That(body.Length).IsEqualTo(IntercomErrorMapper.MaxValueLength + 1);
    }

    // ── Helpers ─────────────────────────────────────────────────────────────

    [Test]
    [Arguments("""{"error":"bad"}""", "bad")]
    [Arguments("""{"error":{"type":"x","message":"nope"}}""", "nope")]
    [Arguments("""{"errors":[{"message":"a"},{"message":"b"}]}""", "a - b")]
    [Arguments("""{"errors":["a"]}""", "a")]
    [Arguments("""{"other":1}""", null)]
    [Arguments("not json", null)]
    [Arguments("{ broken", null)]
    public async Task ServerReasonFollowsAndroidsExtractor(string body, string? expected) =>
        await Assert.That(IntercomErrorMapper.TryExtractServerReason(body)).IsEqualTo(expected);

    [Test]
    [Arguments("NSErrorFailingURLKey", false)]
    [Arguments("NSLocalizedDescription", false)]
    [Arguments("kIntercomHTTPStatusCode", false)]
    [Arguments("intercom_user_jwt", true)]
    [Arguments("userHash", true)]
    [Arguments("X-Api-Key", true)]
    [Arguments("access_token", true)]
    public async Task SensitiveKeys(string key, bool sensitive) =>
        await Assert.That(IntercomErrorMapper.IsSensitiveKey(key)).IsEqualTo(sensitive);

    private static NativeErrorInfo Error(string description, long code, string domain, params (string Key, object? Value)[] userInfo) =>
        new(description, code, domain, [.. userInfo.Select(e => new KeyValuePair<string, object?>(e.Key, e.Value))]);
}
