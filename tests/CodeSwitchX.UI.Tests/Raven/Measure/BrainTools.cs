using System.Reflection;
using CodeSwitchX.Ingest.Mcp;
using ModelContextProtocol.Server;

namespace CodeSwitchX.UI.Tests.Raven.Measure;

/// <summary>The tools a brain of Raven's has: the app's, as their classes offer them, and Claude Code's own to tell a chat something.</summary>
internal static class BrainTools
{
    public const string Send = "SendMessage";

    /// <summary>
    /// What a check calls one thing a brain ordered with tell_chat (#535): of an order for two chats each is judged by itself (<see cref="OrderedCalls"/>).
    /// </summary>
    public const string Order = "order";

    /// <summary>Each tool of the app's server, and whether it only looks, as it is marked there: by that mark the server refuses the others, too.</summary>
    private static readonly Dictionary<string, bool> OnlyLooking = typeof(YardTools).Assembly.GetTypes()
        .SelectMany(t => t.GetMethods()).Select(m => m.GetCustomAttribute<McpServerToolAttribute>()).OfType<McpServerToolAttribute>()
        .ToDictionary(t => t.Name!, t => t.ReadOnly, StringComparer.Ordinal);

    /// <summary>The names of the app's tools.</summary>
    public static IReadOnlyCollection<string> Offered => OnlyLooking.Keys;

    /// <summary>The tool changes nothing. False for one the app does not offer.</summary>
    public static bool OnlyLooks(string tool) => OnlyLooking.GetValueOrDefault(tool);
}
