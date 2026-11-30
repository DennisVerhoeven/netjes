using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.DependencyInjection;

namespace Netjes.Routing;

/// <summary>The authorization that endpoint conventions add, for what carries conventions without being an endpoint.</summary>
internal static class ConventionAuthorization
{
    /// <summary>
    /// Whether the user passes the authorization <paramref name="conventions"/> and <paramref name="finallyConventions"/>
    /// add (<c>RequireAuthorization(...)</c> and the like), evaluated the way the authorization middleware would for an
    /// endpoint carrying them. Conventions that add none refuse nobody: the fallback policy is for endpoints.
    /// </summary>
    public static async Task<bool> AuthorizesAsync(
        HttpContext http,
        IServiceProvider services,
        IReadOnlyList<Action<EndpointBuilder>> conventions,
        IReadOnlyList<Action<EndpointBuilder>> finallyConventions)
    {
        var metadata = MetadataOf(services, conventions.Concat(finallyConventions));
        return !AsksForAuthorization(metadata) || await AuthorizesAsync(http, metadata);
    }

    /// <summary>
    /// Whether an endpoint carrying <paramref name="metadata"/> asks for authorization of its own, as the authorization
    /// middleware reads it: an <see cref="IAuthorizeData"/>, an <see cref="AuthorizationPolicy"/>, or requirements its
    /// metadata states (<see cref="IAuthorizationRequirementData"/>). One that asks for none gets only the fallback policy.
    /// </summary>
    public static bool AsksForAuthorization(IEnumerable<object> metadata) =>
        metadata.Any(m => m is IAuthorizeData or AuthorizationPolicy or IAuthorizationRequirementData);

    /// <summary>The metadata <paramref name="conventions"/> give an endpoint, in their order.</summary>
    public static IReadOnlyList<object> MetadataOf(IServiceProvider services, IEnumerable<Action<EndpointBuilder>> conventions)
    {
        var probe = new RouteEndpointBuilder(null, RoutePatternFactory.Parse("/"), 0) { ApplicationServices = services };
        foreach (var convention in conventions)
        {
            convention(probe);
        }

        return [.. probe.Metadata];
    }

    /// <summary>
    /// Whether the user passes the authorization that an endpoint carrying <paramref name="metadata"/> asks for, evaluated
    /// the way the authorization middleware would: its <see cref="IAuthorizeData"/> and <see cref="AuthorizationPolicy"/>,
    /// else the fallback policy, joined by the requirements its metadata states
    /// (<see cref="IAuthorizationRequirementData"/>), unless it allows anonymous users, through the app's
    /// <see cref="IPolicyEvaluator"/>: against the user the policy's schemes authenticate, else the request's.
    /// </summary>
    public static async Task<bool> AuthorizesAsync(HttpContext http, IEnumerable<object> metadata)
    {
        var items = metadata as IReadOnlyCollection<object> ?? [.. metadata];
        if (items.OfType<IAllowAnonymous>().Any())
        {
            return true;
        }

        if (await PolicyOfAsync(http, items) is not { } policy)
        {
            return true;
        }

        // Through the app's policy evaluator, as the middleware does: it authenticates the schemes the policy names, merged
        // as there, and puts the user they give on the request while the handlers run, which some read there. The
        // request's own user is back once the policy is decided.
        var requestUser = http.User;
        try
        {
            if (policy.AuthenticationSchemes.Count == 0 && http.Features.Get<IAuthenticationFeature>() is null
                && await DefaultSchemeUserAsync(http) is { } signedIn)
            {
                // The authentication middleware has not run for this request (a page's 413, an unsupported locale's 404, a
                // status from a middleware ahead of it): judge the user it would have put on the request.
                http.User = signedIn;
            }

            var evaluator = http.RequestServices.GetService<IPolicyEvaluator>()
                ?? new PolicyEvaluator(http.RequestServices.GetRequiredService<IAuthorizationService>());
            var authenticated = await evaluator.AuthenticateAsync(policy, http);
            return (await evaluator.AuthorizeAsync(policy, authenticated, http, http)).Succeeded;
        }
        finally
        {
            http.User = requestUser;
        }
    }

    /// <summary>
    /// Puts on the request the user the authorization middleware puts there for an endpoint carrying
    /// <paramref name="metadata"/>, before it decides: the app's <see cref="IPolicyEvaluator"/> authenticates the schemes
    /// the endpoint's policy names and merges the users they give, and that user stays on the request for the rest of it,
    /// as after the middleware. An <see cref="IAllowAnonymous"/> does not keep the middleware from it. A policy that names
    /// no scheme, or no policy, leaves the request's user as it is.
    /// </summary>
    public static async Task AuthenticateAsync(HttpContext http, IEnumerable<object> metadata)
    {
        if (await PolicyOfAsync(http, metadata as IReadOnlyCollection<object> ?? [.. metadata]) is not { } policy)
        {
            return;
        }

        var evaluator = http.RequestServices.GetService<IPolicyEvaluator>()
            ?? new PolicyEvaluator(http.RequestServices.GetRequiredService<IAuthorizationService>());
        var authenticated = await evaluator.AuthenticateAsync(policy, http);
        if (authenticated.Succeeded && http.Features.Get<IAuthenticateResultFeature>() is { } result)
        {
            // As the middleware records it, for what reads the request's authentication after it.
            result.AuthenticateResult = authenticated;
        }
    }

    /// <summary>
    /// The user the authentication and authorization middleware would put on the request for an endpoint carrying
    /// <paramref name="metadata"/>, for a response that starts before they ran: the default authenticate scheme's user,
    /// then, when the endpoint asks for authorization, the user the app's <see cref="IPolicyEvaluator"/> authenticates
    /// for its policy (the schemes it names, merged). The request's own user is back afterwards. A scheme that throws
    /// throws here, as in the middleware.
    /// </summary>
    public static async Task<ClaimsPrincipal> UserAsync(HttpContext http, IEnumerable<object> metadata)
    {
        var requestUser = http.User;
        try
        {
            if (await DefaultSchemeAsync(http) is { } scheme
                && await http.AuthenticateAsync(scheme.Name) is { Succeeded: true, Principal: { } signedIn })
            {
                http.User = signedIn;
            }

            if (await PolicyOfAsync(http, metadata as IReadOnlyCollection<object> ?? [.. metadata]) is { } policy)
            {
                var evaluator = http.RequestServices.GetService<IPolicyEvaluator>()
                    ?? new PolicyEvaluator(http.RequestServices.GetRequiredService<IAuthorizationService>());
                if (await evaluator.AuthenticateAsync(policy, http) is { Succeeded: true, Principal: { } authenticated })
                {
                    // As the middleware records a success, which puts its user on the request.
                    http.User = authenticated;
                }
            }

            return http.User;
        }
        finally
        {
            http.User = requestUser;
        }
    }

    /// <summary>
    /// The policy the authorization middleware builds for an endpoint carrying <paramref name="items"/>: its
    /// <see cref="IAuthorizeData"/> and <see cref="AuthorizationPolicy"/>, else the fallback policy, joined by the
    /// requirements its metadata states (<see cref="IAuthorizationRequirementData"/>); null when it asks for none and the
    /// app has no fallback policy.
    /// </summary>
    private static async Task<AuthorizationPolicy?> PolicyOfAsync(HttpContext http, IReadOnlyCollection<object> items)
    {
        var data = items.OfType<IAuthorizeData>().ToList();
        var policies = items.OfType<AuthorizationPolicy>().ToList();
        var requirements = items.OfType<IAuthorizationRequirementData>().SelectMany(r => r.GetRequirements()).ToList();
        // Without authorization services nothing is authorized, and only an endpoint that asks for none can be served.
        var provider = data.Count == 0 && policies.Count == 0 && requirements.Count == 0
            ? http.RequestServices.GetService<IAuthorizationPolicyProvider>()
            : http.RequestServices.GetRequiredService<IAuthorizationPolicyProvider>();
        if (provider is null)
        {
            return null;
        }

        var policy = await AuthorizationPolicy.CombineAsync(provider, data, policies);
        if (requirements.Count > 0)
        {
            // As the middleware does: the stated requirements join the policy, or stand alone.
            var stated = new AuthorizationPolicyBuilder().AddRequirements([.. requirements]).Build();
            policy = policy is null ? stated : AuthorizationPolicy.Combine(policy, stated);
        }

        return policy;
    }

    /// <summary>
    /// The user the default authenticate scheme signs in, as <c>UseAuthentication()</c> finds them; null when it signs in
    /// nobody, or fails.
    /// </summary>
    private static async Task<ClaimsPrincipal?> DefaultSchemeUserAsync(HttpContext http)
    {
        if (await DefaultSchemeAsync(http) is not { } scheme)
        {
            return null;
        }

        try
        {
            return await http.AuthenticateAsync(scheme.Name) is { Succeeded: true, Principal: { } principal }
                ? principal
                : null;
        }
        catch (Exception) when (!http.RequestAborted.IsCancellationRequested)
        {
            // UseAuthentication() fails the same way on the requests that reach it. This one keeps the page it is answered
            // with, for a visitor without a user, as when that middleware throws ahead of the page's error page.
            return null;
        }
    }

    /// <summary>The default authenticate scheme, which <c>UseAuthentication()</c> runs; null without one.</summary>
    private static async Task<AuthenticationScheme?> DefaultSchemeAsync(HttpContext http) =>
        http.RequestServices.GetService<IAuthenticationSchemeProvider>() is { } schemes
            ? await schemes.GetDefaultAuthenticateSchemeAsync()
            : null;
}
