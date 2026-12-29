namespace CodeSwitchX.Chats.Protocol;

/// <summary>Where the app finds the chat host: one pipe per Windows user.</summary>
public static class HostPipe
{
    /// <summary>Set for the chats the host runs: csx-hook leaves their prompts to it.</summary>
    public const string HostedVariable = "CODESWITCHX_HOSTED";

    public static string NameFor(string userSid) => "CodeSwitchX.ChatHost." + userSid;
}
