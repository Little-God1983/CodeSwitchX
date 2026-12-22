using CodeSwitchX.Core.Yard;
using ModelContextProtocol;

namespace CodeSwitchX.Ingest.Mcp;

/// <summary>How a tool finds the workspace it is about: by the name the user gave it, or as the window of the Raven chat it is called from. What is not found is an error in words the brain can repeat.</summary>
internal static class YardLookup
{
    /// <summary>The window of the Raven chat the call comes from; null in chat 0, the Yard. One gone from the Yard is an error that says so.</summary>
    public static async Task<YardWorkspace?> WindowAsync(IYardDirectory yard, ChatScope? scope, CancellationToken ct) => scope?.WorkspaceId is { } id
        ? (await yard.WorkspacesAsync(ct).ConfigureAwait(false)).FirstOrDefault(w => w.Id == id)
            ?? throw new McpException("The window of the chat the user is in is not on the Yard any more. Ask which workspace they mean.")
        : null;

    /// <summary>The one workspace a name means; more than one equally good is a question back, none an error.</summary>
    public static async Task<WorkspaceMatch> OneWorkspaceAsync(IYardDirectory yard, string? name, CancellationToken ct)
    {
        var workspaces = await yard.WorkspacesAsync(ct).ConfigureAwait(false);
        var best = WorkspaceMatcher.Best(WorkspaceMatcher.Find(name ?? "", workspaces));
        return best switch
        {
            [var one] => one,
            [] => throw new McpException($"No workspace matches '{name}'. list_workspaces lists them all."),
            _ => throw new McpException($"'{name}' fits {string.Join(" and ", best.Select(m => m.Workspace.Name))} equally. Ask the user which one."),
        };
    }
}
