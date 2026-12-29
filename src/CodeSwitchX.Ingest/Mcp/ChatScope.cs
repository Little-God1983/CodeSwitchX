using CodeSwitchX.Core.Yard;
using Microsoft.AspNetCore.Http;

namespace CodeSwitchX.Ingest.Mcp;

/// <summary>Who a tool call comes from, by <see cref="YardMcp.ChatHeader"/>: Raven, which is one for every project (#534), or a caller that is not Raven.</summary>
/// <param name="IsRaven">Raven's brain: what acts is refused outside its user's question (#193).</param>
/// <param name="Unknown">A header was sent that is not Raven's: refused what acts, always.</param>
public sealed record ChatScope(bool IsRaven, bool Unknown = false)
{
    public static readonly ChatScope None = new(false);

    public static readonly ChatScope Raven = new(true);

    /// <summary>What the caller sends as <see cref="YardMcp.ChatHeader"/>, by which <see cref="AskedChats"/> knows it; null for a caller that is not Raven.</summary>
    public string? Key => IsRaven ? YardMcp.RavenChat : null;

    public static ChatScope Of(HttpContext? context) => context?.Request.Headers[YardMcp.ChatHeader].ToString() switch
    {
        null or "" => None,
        YardMcp.RavenChat => Raven,
        _ => new ChatScope(false, Unknown: true),
    };
}
