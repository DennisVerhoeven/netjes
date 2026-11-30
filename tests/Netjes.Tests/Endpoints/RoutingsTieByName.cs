namespace Microsoft.AspNetCore.Routing.Matching;

/// <summary>
/// An app's own exception with the full name of routing's tie, which is internal to ASP.NET Core: Netjes tells the two
/// apart by assembly too.
/// </summary>
internal sealed class AmbiguousMatchException : Exception;
