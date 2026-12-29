namespace CodeSwitchX.Chats.Protocol;

/// <summary>Where the app finds the chat host: one pipe per Windows user.</summary>
public static class HostPipe
{
    public static string NameFor(string userSid) => "CodeSwitchX.ChatHost." + userSid;
}
