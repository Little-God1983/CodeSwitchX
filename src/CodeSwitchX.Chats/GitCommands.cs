using System.Text;
using System.Text.RegularExpressions;

namespace CodeSwitchX.Chats;

/// <summary>
/// The branches a command line has git make, change to or push (#539): a chat that stays in its own folder and works in a worktree beside it names its branch there alone. By the words, not by
/// what came of them. A name that holds a variable is given as it stands: no branch has it, so whoever looks for it finds that not all is known.
/// </summary>
internal static partial class GitCommands
{
    /// <summary>The options before git's own command that take the next word with them.</summary>
    private static readonly string[] GlobalWithValue = ["-C", "-c", "--git-dir", "--work-tree", "--namespace"];

    private const string Heads = "refs/heads/";

    /// <summary>What may stand before a command in a script.</summary>
    private static readonly string[] Leading = ["if", "then", "else", "elif", "while", "do", "!", "{", "time", "sudo", "exec"];

    /// <param name="isFolder">Whether a word names a folder where the command ran: git checkout puts that back then.</param>
    public static IEnumerable<string> BranchesIn(string commandLine, Func<string, bool> isFolder)
    {
        // A stray quote (the "week's" of a text for a file, "don't" in a comment) hides what comes after it, so each line is read by itself too. That may name one too many, which is none anywhere.
        var lines = commandLine.Contains('\n') ? commandLine.Split('\n').Select(l => l.TrimEnd('\r', ' ', '\\', '`')) : [];
        foreach (var words in lines.Prepend(commandLine).SelectMany(Commands))
        {
            var first = words.FindIndex(w => !Leading.Contains(w) && !Assignment().IsMatch(w));
            if (first < 0 || !Git().IsMatch(words[first]))
            {
                continue;
            }

            var at = first + 1;
            while (at < words.Count && words[at].StartsWith('-'))
            {
                at += GlobalWithValue.Contains(words[at]) ? 2 : 1;
            }

            if (at >= words.Count)
            {
                continue;
            }

            var arguments = words[(at + 1)..];
            var named = words[at] switch
            {
                "switch" => Switched(arguments),
                "checkout" => CheckedOut(arguments, isFolder),
                "worktree" when arguments is ["add", ..] => Added(arguments[1..]),
                "push" => Pushed(arguments),
                _ => [],
            };
            foreach (var branch in named.Where(IsBranch))
            {
                yield return branch;
            }
        }
    }

    private static List<string> Switched(List<string> arguments)
    {
        var (options, values, words) = Sort(arguments, "-c", "-C", "--create", "--force-create", "--orphan");
        return values.Count > 0 ? values : options.Exists(o => o is "-d" or "--detach") ? [] : words[..Math.Min(1, words.Count)];
    }

    /// <summary>Without an option, one word alone may be a branch, and one with a dot is taken for a file.</summary>
    private static List<string> CheckedOut(List<string> arguments, Func<string, bool> isFolder)
    {
        var (options, values, words) = Sort(arguments, "-b", "-B", "--orphan");
        return values.Count > 0 ? values : options.Exists(o => o is "-d" or "--detach" or "--") || words.Count != 1 || words[0].Contains('.') || isFolder(words[0]) ? [] : words;
    }

    /// <summary>git worktree add [-b new] path [branch]: with neither, the branch is named like the folder.</summary>
    private static List<string> Added(List<string> arguments)
    {
        var (options, values, words) = Sort(arguments, "-b", "-B", "--orphan");
        return values.Count > 0 ? values
            : options.Exists(o => o is "-d" or "--detach") || words.Count == 0 ? []
            : [words.Count > 1 ? words[1] : words[0].TrimEnd('/', '\\').Split('/', '\\')[^1]];
    }

    private static List<string> Pushed(List<string> arguments)
    {
        var (options, _, words) = Sort(arguments, "-o", "--push-option", "--repo", "--receive-pack", "--exec");
        return options.Exists(o => o is "-d" or "--delete") ? [] : [.. words.Skip(1).Where(w => !w.StartsWith(':')).Select(w => w.TrimStart('+').Split(':')[^1]).Select(w => w.StartsWith(Heads, StringComparison.Ordinal) ? w[Heads.Length..] : w)];
    }

    /// <summary>The options, the values of those that take one, and the other words.</summary>
    private static (List<string> Options, List<string> Values, List<string> Words) Sort(List<string> arguments, params string[] withValue)
    {
        List<string> options = [], values = [], words = [];
        for (var i = 0; i < arguments.Count; i++)
        {
            var argument = arguments[i];
            if (!argument.StartsWith('-') || argument == "-")
            {
                words.Add(argument);
            }
            else if ((withValue.Contains(argument) || EndsWithOneOf(argument, withValue)) && i + 1 < arguments.Count)
            {
                values.Add(arguments[++i]);
            }
            else if (argument.IndexOf('=') is var equals and > 0 && withValue.Contains(argument[..equals]))
            {
                values.Add(argument[(equals + 1)..]);
            }
            else
            {
                options.Add(argument);
            }
        }

        return (options, values, words);
    }

    /// <summary>"-qb": short options in one word, the last of which takes the next word.</summary>
    private static bool EndsWithOneOf(string argument, string[] withValue) =>
        argument.Length > 2 && argument[1] != '-' && argument.Skip(1).All(char.IsAsciiLetter) && withValue.Contains("-" + argument[^1]);

    /// <summary>Not a commit, a place in the history, a tag, or a branch as the remote has it: git is on no branch then.</summary>
    private static bool IsBranch(string name) => name.Length > 0 && !NoBranch().IsMatch(name);

    /// <summary>The words of each command of a line or script, without their quotes and without what is written to files.</summary>
    private static IEnumerable<List<string>> Commands(string commandLine)
    {
        List<string> words = [];
        var word = new StringBuilder();
        var inWord = false;
        char? quote = null;
        for (var i = 0; i <= commandLine.Length; i++)
        {
            var c = i < commandLine.Length ? commandLine[i] : '\n';
            if (quote is not null && i < commandLine.Length)
            {
                if (c == quote)
                {
                    quote = null;
                }
                else if (c == '\\' && quote == '"' && i + 1 < commandLine.Length && commandLine[i + 1] == '"')
                {
                    word.Append(commandLine[++i]);
                }
                else
                {
                    word.Append(c);
                }

                continue;
            }

            if (c == '#' && !inWord)
            {
                i = (commandLine.IndexOf('\n', i) is var end and >= 0 ? end : commandLine.Length) - 1; // a comment, to the end of the line
                continue;
            }

            if (c is '"' or '\'')
            {
                (quote, inWord) = (c, true);
                continue;
            }

            if (c is '\\' or '`' && NextLineAt(commandLine, i + 1) is { } next)
            {
                i = next - 1; // the command goes on in the next line
                continue;
            }

            var ends = c is ';' or '&' or '|' or '\n' or '(' or ')';
            if (!ends && !char.IsWhiteSpace(c))
            {
                word.Append(c);
                inWord = true;
                continue;
            }

            if (inWord)
            {
                words.Add(word.ToString());
                word.Clear();
                inWord = false;
            }

            if (ends)
            {
                yield return WithoutRedirections(words);
                words = [];
            }
        }
    }

    private static int? NextLineAt(string text, int at) =>
        at < text.Length && text[at] == '\n' ? at + 1 : at + 1 < text.Length && text[at] == '\r' && text[at + 1] == '\n' ? at + 2 : null;

    private static List<string> WithoutRedirections(List<string> words)
    {
        List<string> kept = [];
        for (var i = 0; i < words.Count; i++)
        {
            if (!Redirection().IsMatch(words[i]))
            {
                kept.Add(words[i]);
            }
            else if (words[i][^1] is '>' or '<')
            {
                i++; // the file is the next word
            }
        }

        return kept;
    }

    [GeneratedRegex(@"^\w+=")]
    private static partial Regex Assignment();

    [GeneratedRegex(@"(^|[/\\])git(\.exe)?$", RegexOptions.IgnoreCase)]
    private static partial Regex Git();

    [GeneratedRegex(@"^\d*[<>]")]
    private static partial Regex Redirection();

    [GeneratedRegex(@"^(-|@.*|HEAD|[0-9a-f]{7,40}|v?\d+(\.\d+)+.*|origin/.*|refs/.*|.*[~^].*)$")]
    private static partial Regex NoBranch();
}
