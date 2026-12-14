namespace CodeSwitchX.UI.Settings;

/// <summary>The pages of the Settings window: every setting is on exactly one of them.</summary>
public enum SettingsPage
{
    Voice,
    Sounds,
    Listening,
    Brain,
    Shortcuts,
    Yard,
    GitHub,
    ClaudeCode,
    Usage,
    Privacy,
}

/// <summary>A page as the sidebar lists it.</summary>
/// <param name="Group">The heading it is listed under: Raven, or CodeSwitchX.</param>
/// <param name="Icon">A Segoe Fluent Icons glyph.</param>
/// <param name="Subtitle">One line under the page's title.</param>
/// <param name="Keywords">What the settings on it are called, for the search box.</param>
public sealed record SettingsPageItem(SettingsPage Page, string Group, string Title, string Icon, string Subtitle, IReadOnlyList<string> Keywords)
{
    /// <summary>Whether the search finds the page: by its title or a setting on it. A blank search finds every page.</summary>
    public bool Matches(string? search) =>
        string.IsNullOrWhiteSpace(search)
        || Title.Contains(search.Trim(), StringComparison.OrdinalIgnoreCase)
        || Keywords.Any(k => k.Contains(search.Trim(), StringComparison.OrdinalIgnoreCase));

    public static IReadOnlyList<SettingsPageItem> All { get; } =
    [
        new(SettingsPage.Voice, "Raven", "Voice", "", "How Raven speaks. Pick an engine, hear its voices and install it right here, and the speaker it talks on.",
            ["engine", "Kokoro", "Qwen3-TTS", "voice", "install", "sample", "speaker", "speakers", "headphones", "audio output", "output", "speak chat news", "text only",
                "pause between messages", "gap", "catch-up", "catch up", "switch chats"]),
        new(SettingsPage.Sounds, "Raven", "Sounds", "\uE8D6", "The short sounds chats make, and how loud they and Raven's voice are.",
            ["sound", "sounds", "chime", "volume", "loud", "how loud", "louder", "quiet", "quieter", "softer", "beep", "sound volume", "voice volume",
                "start sound", "finish sound", "question sound", "permission sound", "fail sound", "name sound", "marimba", "kalimba", "bell",
                "knock", "pluck", "add sound", "own sound", "my sounds", "your sounds", "wav", "mp3"]),
        new(SettingsPage.Listening, "Raven", "Listening", "", "How Raven hears you: the microphone and the speech-to-text model.",
            ["microphone", "mic", "level", "speech to text", "Whisper", "download", "talk over", "barge in"]),
        new(SettingsPage.Brain, "Raven", "Brain & chats", "", "The model Raven thinks with, and what the chats it starts run with.",
            ["model", "brain", "effort", "model names", "alias", "new chats", "Opus", "Sonnet", "Haiku", "Fable"]),
        new(SettingsPage.Shortcuts, "Raven", "Shortcuts", "\uE765", "Keys that switch Raven's chat from anywhere, VS Code too.",
            ["hotkey", "shortcut", "keys", "chat", "switch", "F12", "previous", "next", "taken"]),
        new(SettingsPage.Yard, "CodeSwitchX", "Yard", "\uF0E2", "Which chats a workspace's tile shows, and where stable builds go.",
            ["tile", "chats", "tabs", "closed chat", "keep a closed chat", "idle", "hide a chat that has been idle", "ended", "most chats on a tile", "more",
                "compact", "compaction", "idle compaction", "cache", "prompt cache", "summary",
                "stable build", "stable builds folder", "install folder", "drive", "STABLE_VERSION_ROOT"]),
        new(SettingsPage.GitHub, "CodeSwitchX", "GitHub", "\uE774", "Which browser opens the issues and pull requests of each account.",
            ["GitHub", "issues", "pull requests", "PR", "browser", "account", "Firefox", "Edge", "Chrome"]),
        new(SettingsPage.ClaudeCode, "CodeSwitchX", "Claude Code", "", "The hooks that let every Claude Code session report its state.",
            ["hooks", "install", "remove", "settings file", "relay", "csx-hook"]),
        new(SettingsPage.Usage, "CodeSwitchX", "Usage", "", "A reminder line for the tokens of the 5-hour window.",
            ["budget", "tokens", "5-hour", "telemetry"]),
        new(SettingsPage.Privacy, "CodeSwitchX", "Privacy & data", "", "What CodeSwitchX keeps, and where.",
            ["payloads", "privacy", "data folder", "logs", "database"]),
    ];
}

/// <summary>One choice of a setting picked from a list: what is stored, and how the list words it.</summary>
public sealed record SettingChoice(int Value, string Label);
