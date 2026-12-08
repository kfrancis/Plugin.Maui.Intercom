namespace Plugin.Maui.Intercom;

/// <summary>
///     A failure reported by the native Intercom SDK.
/// </summary>
/// <remarks>
///     <para>
///         Carries the native error code, which is the only way to tell the failure modes
///         apart — the Messenger reports nearly all of them to the user as the same generic
///         "something went wrong" screen.
///     </para>
///     <para>
///         On Android the code comes from <c>IntercomError.getErrorCode()</c>; on iOS from
///         <c>NSError.Code</c>, with <see cref="NativeDomain" /> holding <c>NSError.Domain</c>.
///     </para>
///     <para>
///         Exceptions raised from a native failure also copy the code, domain, HTTP status and
///         (on iOS) every non-credential <c>NSError.UserInfo</c> entry into
///         <see cref="Exception.Data" /> under the keys in <see cref="DataKeys" />, with string or
///         primitive values only, so error trackers that record the message and <c>Data</c>
///         see them. The message carries the HTTP status and the server's reason whenever the
///         SDK reports them. Anything that looks like a JWT, a user hash or a bearer credential
///         is redacted from both.
///     </para>
/// </remarks>
public sealed class IntercomException : Exception
{
    /// <summary>Creates an exception with no message.</summary>
    public IntercomException()
    {
    }

    /// <summary>Creates an exception with the given message.</summary>
    /// <param name="message">The error message.</param>
    public IntercomException(string message)
        : base(message)
    {
    }

    /// <summary>Creates an exception with the given message and inner exception.</summary>
    /// <param name="message">The error message.</param>
    /// <param name="innerException">The underlying exception.</param>
    public IntercomException(string message, Exception? innerException)
        : base(message, innerException)
    {
    }

    /// <summary>Creates an exception describing a native Intercom failure.</summary>
    /// <param name="message">The native error message.</param>
    /// <param name="errorCode">The native error code, when the platform reported one.</param>
    /// <param name="nativeDomain">The <c>NSError</c> domain on iOS; <see langword="null" /> on Android.</param>
    /// <param name="innerException">The underlying platform exception, when there was one.</param>
    public IntercomException(
        string message,
        int? errorCode = null,
        string? nativeDomain = null,
        Exception? innerException = null)
        : base(message, innerException)
    {
        ErrorCode = errorCode;
        NativeDomain = nativeDomain;
    }

    /// <summary>
    ///     The native error code, or <see langword="null" /> when the failure did not come
    ///     from the SDK (for example a marshalling error on the way in).
    /// </summary>
    public int? ErrorCode { get; }

    /// <summary>
    ///     The <c>NSError</c> domain on iOS. Always <see langword="null" /> on Android, whose
    ///     <c>IntercomError</c> has no domain concept.
    /// </summary>
    public string? NativeDomain { get; }

    /// <summary>
    ///     The HTTP status of the request Intercom rejected, or <see langword="null" /> when the
    ///     failure did not come from an HTTP response (or the SDK did not report one).
    /// </summary>
    /// <remarks>
    ///     On Android it is parsed from the SDK's <c>"ERROR - [HTTP 400] - …"</c> message — the
    ///     SDK's own error code there is a constant 1001 for every HTTP failure. On iOS it comes
    ///     from the <c>kIntercomHTTPStatusCode</c> <c>userInfo</c> entry, falling back to the
    ///     <c>"HTTP Error: 400 …"</c> description and then to the underlying error.
    /// </remarks>
    public int? HttpStatus { get; init; }

    /// <summary>
    ///     The <see cref="Exception.Data" /> keys an <see cref="IntercomException" /> raised from a
    ///     native failure is filled in under.
    /// </summary>
    public static class DataKeys
    {
        /// <summary><see cref="IntercomException.ErrorCode" />, as an <see cref="int" />.</summary>
        public const string ErrorCode = "Intercom.ErrorCode";

        /// <summary><see cref="IntercomException.NativeDomain" />, as a <see cref="string" /> (iOS only).</summary>
        public const string NativeDomain = "Intercom.NativeDomain";

        /// <summary><see cref="IntercomException.HttpStatus" />, as an <see cref="int" />.</summary>
        public const string HttpStatus = "Intercom.HttpStatus";

        /// <summary>
        ///     Prefix for <c>NSError.UserInfo</c> entries on iOS: <c>Intercom.UserInfo.&lt;key&gt;</c>.
        ///     A nested error (such as <c>NSUnderlyingError</c>) becomes
        ///     <c>Intercom.UserInfo.&lt;key&gt;.Domain</c>, <c>.Code</c>, <c>.Description</c> and
        ///     <c>.UserInfo.&lt;key&gt;</c>.
        /// </summary>
        public const string UserInfoPrefix = "Intercom.UserInfo.";
    }
}
