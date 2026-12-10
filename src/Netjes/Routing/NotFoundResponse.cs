using Microsoft.AspNetCore.Http;
using Netjes.Routing;

namespace Netjes;

/// <summary>An answer from a not-found handler. Return <see langword="null"/> from the handler to pass.</summary>
public sealed class NotFoundResponse
{
    private NotFoundResponse(int statusCode, string? location, bool allowCaching)
    {
        StatusCode = statusCode;
        Location = location;
        AllowCaching = allowCaching;
    }

    internal int StatusCode { get; }
    internal string? Location { get; }
    internal bool AllowCaching { get; }

    /// <summary>
    /// Redirects to a root-relative path or an explicit absolute HTTP(S) URL. Use only a trusted destination.
    /// A document gets a 301, 302 (the default) or 308. A client navigation gets a Netjes redirect payload.
    /// Set <paramref name="allowCaching"/> only for a response that is safe to share between visitors.
    /// </summary>
    public static NotFoundResponse Redirect(
        string location, int statusCode = StatusCodes.Status302Found, bool allowCaching = false)
    {
        ArgumentNullException.ThrowIfNull(location);
        if (statusCode is not (StatusCodes.Status301MovedPermanently or StatusCodes.Status302Found or StatusCodes.Status308PermanentRedirect))
        {
            throw new ArgumentOutOfRangeException(nameof(statusCode), "Use 301, 302 or 308.");
        }

        if (!NotFoundHandlers.IsRedirectLocation(location))
        {
            throw new ArgumentException("Use a root-relative path or an absolute HTTP(S) URL without credentials.", nameof(location));
        }

        return new(statusCode, location, allowCaching);
    }

    /// <summary>Answers with an empty 410 Gone. Set <paramref name="allowCaching"/> only for a shareable response.</summary>
    public static NotFoundResponse Gone(bool allowCaching = false) => new(StatusCodes.Status410Gone, null, allowCaching);
}
