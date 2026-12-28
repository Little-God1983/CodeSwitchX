namespace CodeSwitchX.Chats;

/// <summary>A place in a conversation as the user names it (#517).</summary>
public enum ChatPart
{
    LastAnswer,

    /// <summary>What the chat was told last, by the user, by Raven for them or by another chat.</summary>
    LastRequest,

    /// <summary>The last file that was changed: not one that is still to be, and one that could not be is a failure.</summary>
    LastChange,

    /// <summary>The last step or change that failed.</summary>
    LastFailure,

    LastQuestion,

    /// <summary>The last place where these words stand.</summary>
    Words,
}

/// <summary>Finds the place in a conversation that is meant (#517).</summary>
public static class ChatParts
{
    /// <summary>The newest item that fits; null when none does.</summary>
    /// <param name="items">In the order of the conversation.</param>
    /// <param name="file">For a change or a failure: a part of the file's name, with the folders before it when it names them. A failed step fits by what it is about.</param>
    /// <param name="words">For <see cref="ChatPart.Words"/>: as they stand there, or, when they stand so nowhere, each of them somewhere in the item.</param>
    public static ChatItem? Find(IReadOnlyList<ChatItem> items, ChatPart part, string? file = null, string? words = null) => part switch
    {
        ChatPart.LastAnswer => items.LastOrDefault(i => i is AnswerItem),
        ChatPart.LastRequest => items.LastOrDefault(i => i is PromptItem),
        ChatPart.LastChange => items.LastOrDefault(i => i is ChangeItem { State: StepState.Done } change && IsFile(change.File, file)),
        ChatPart.LastFailure => items.LastOrDefault(i => i switch
        {
            ChangeItem { State: StepState.Failed } change => IsFile(change.File, file),
            StepItem { State: StepState.Failed } step => string.IsNullOrWhiteSpace(file) || Has(step.About, file.Trim()),
            _ => false,
        }),
        ChatPart.LastQuestion => items.LastOrDefault(i => i is AskItem),
        ChatPart.Words => WithWords(items, words),
        _ => null,
    };

    /// <summary>Whether the end of the path, as many parts of it as <paramref name="file"/> has, holds what it says.</summary>
    private static bool IsFile(string path, string? file)
    {
        if (string.IsNullOrWhiteSpace(file))
        {
            return true;
        }

        var said = file.Trim().Replace('\\', '/').Trim('/');
        return Has(string.Join('/', path.Replace('\\', '/').Split('/').TakeLast(said.Split('/').Length)), said);
    }

    private static ChatItem? WithWords(IReadOnlyList<ChatItem> items, string? words)
    {
        string[] each = Split(words ?? "");
        if (each.Length == 0)
        {
            return null;
        }

        var phrase = string.Join(' ', each);
        return items.LastOrDefault(i => Has(string.Join(' ', Split(TextOf(i))), phrase))
            ?? (each.Length > 1 ? items.LastOrDefault(i => TextOf(i) is var text && each.All(word => Has(text, word))) : null);
    }

    private static string TextOf(ChatItem item) => item switch
    {
        PromptItem prompt => prompt.Text,
        AnswerItem answer => answer.Markdown,
        StepItem step => $"{step.About}\n{step.Result}",
        ChangeItem change => string.Join('\n', change.Hunks.SelectMany(h => h.Lines).Select(l => l.Length > 0 ? l[1..] : l).Prepend(change.File)),
        AskItem ask => string.Join('\n', ask.Questions.SelectMany(q => (string?[])[q.Text, .. q.Options, q.Answer])),
        NoteItem note => note.Text,
        _ => "",
    };

    private static string[] Split(string text) => text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    private static bool Has(string text, string part) => text.Contains(part, StringComparison.OrdinalIgnoreCase);
}
