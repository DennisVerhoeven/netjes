using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Matching;

namespace Netjes.Rendering;

// A required catch-all page and its suffix-constrained image can have equal route precedence. Break that tie
// in favor of the image, without moving the image ahead of an exact app endpoint with higher route precedence.
internal sealed class CatchAllImagePrecedence : MatcherPolicy, IEndpointComparerPolicy
{
    public override int Order => int.MinValue;

    public IComparer<Endpoint> Comparer { get; } = Comparer<Endpoint>.Create(Compare);

    internal static int Compare(Endpoint? left, Endpoint? right) => IsCatchAllImage(right).CompareTo(IsCatchAllImage(left));

    private static bool IsCatchAllImage(Endpoint? endpoint) =>
        endpoint?.Metadata.GetMetadata<GeneratedSocialImages.ImageRoute>()?.HasCatchAll == true;
}
