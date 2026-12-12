using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Matching;

namespace Netjes.Rendering;

// Two pages can inherit the same generator and match the same PNG URL. The owning page may have
// a different order from its image endpoint. Keep the app's endpoints in normal routing competition.
internal sealed class GeneratedImageOwnership(GeneratedSocialImages images) : MatcherPolicy, IEndpointSelectorPolicy
{
    public override int Order => int.MaxValue;

    public bool AppliesToEndpoints(IReadOnlyList<Endpoint> endpoints) =>
        endpoints.Count(endpoint => endpoint.Metadata.GetMetadata<GeneratedImageEndpoints.Owner>() is not null) > 1;

    public async Task ApplyAsync(HttpContext http, CandidateSet candidates)
    {
        List<int> generated = [];
        string? pagePath = null;
        for (var i = 0; i < candidates.Count; i++)
        {
            if (candidates.IsValidCandidate(i) &&
                candidates[i].Endpoint.Metadata.GetMetadata<GeneratedSocialImages.ImageRoute>() is { } image)
            {
                generated.Add(i);
                pagePath ??= image.PagePathFor(http.Request.Path, out _);
            }
        }

        if (generated.Count < 2 || pagePath is null || await images.FindPageOwnerAsync(http, pagePath) is not { } owner
            || !generated.Any(IsOwned))
        {
            return;
        }

        foreach (var index in generated)
        {
            candidates.SetValidity(index, IsOwned(index));
        }

        bool IsOwned(int index) =>
            ReferenceEquals(candidates[index].Endpoint.Metadata.GetMetadata<GeneratedImageEndpoints.Owner>()?.Page, owner);
    }
}
