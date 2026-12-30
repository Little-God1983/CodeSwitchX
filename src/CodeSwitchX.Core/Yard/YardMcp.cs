namespace CodeSwitchX.Core.Yard;

/// <summary>Where the Yard's MCP tools are served, shared by the server that serves them and the brain that calls them.</summary>
public static class YardMcp
{
    /// <summary>The server's name in <c>mcp.json</c>; Claude Code calls its tools <c>mcp__codeswitchx__…</c>.</summary>
    public const string ServerName = "codeswitchx";

    /// <summary>Where the server listens under the loopback port.</summary>
    public const string Route = "/mcp";

    /// <summary>The header Raven's brain sends with every tool call: <see cref="RavenChat"/>. A caller without it is not Raven.</summary>
    public const string ChatHeader = "X-CodeSwitchX-Chat";

    /// <summary>Raven's one key (#534): the value of <see cref="ChatHeader"/>, by which the app knows whose turn a call is in (<see cref="AskedChats"/>), and what its conversation is kept under.</summary>
    public const string RavenChat = "raven";
}
