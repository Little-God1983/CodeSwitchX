using System.Diagnostics;
using System.Globalization;
using CodeSwitchX.Chats.Protocol;
using CodeSwitchX.Tests;

namespace CodeSwitchX.ChatHost.Tests;

/// <summary>A folder with the script FakeClaude plays in Claude Code's place, and what it left there.</summary>
internal sealed class FakeChat : IDisposable
{
    public const string Started = """{"type":"command_lifecycle","command_uuid":"$id","state":"started"}""";
    public const string Running = """{"type":"system","subtype":"session_state_changed","state":"running"}""";
    public const string Idle = """{"type":"system","subtype":"session_state_changed","state":"idle"}""";
    public const string Done = """{"type":"result","subtype":"success"}""";
    public const string Asks = """{"type":"control_request","request_id":"ask-1","request":{"subtype":"can_use_tool","tool_name":"Bash","input":{"command":"lamp"},"tool_use_id":"t-1"}}""";
    public const string Job = """{"type":"system","subtype":"background_tasks_changed","tasks":[{"task_id":"job-1","description":"Watch"}]}""";

    public static readonly string Exe = Path.Combine(AppContext.BaseDirectory, "CodeSwitchX.FakeClaude.exe");

    public FakeChat(params string[] script)
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllLines(Path.Combine(Folder, "script.jsonl"), script);
    }

    public string Id { get; } = Guid.NewGuid().ToString();

    public string Folder { get; } = Path.Combine(Path.GetTempPath(), "csx-chat-" + Guid.NewGuid().ToString("N"));

    public static string Wait(string words) => $$"""{"wait":"{{words}}"}""";

    public static string Writes(string text) =>
        $$$"""{"type":"stream_event","event":{"type":"content_block_delta","delta":{"type":"text_delta","text":"{{{text}}}"}},"parent_tool_use_id":null}""";

    public static string Answers(string text, string id) =>
        $$$"""{"type":"assistant","message":{"role":"assistant","content":[{"type":"text","text":"{{{text}}}"}]},"parent_tool_use_id":null,"uuid":"{{{id}}}"}""";

    public HostMessage Start(string ask, bool resume = false) => new StartChat(ask, Id, Exe, Folder, [], resume, null, null);

    /// <summary>What the fake left in a file, once it is there.</summary>
    public async Task<string[]> LeftAsync(string file)
    {
        await PidAsync();
        return ReadShared(file);
    }

    public async Task<int> PidAsync()
    {
        var file = Path.Combine(Folder, "pid.txt");
        var pid = 0;
        await Patience.Shared.UntilAsync(() =>
        {
            try
            {
                return File.Exists(file) && int.TryParse(File.ReadAllText(file), CultureInfo.InvariantCulture, out pid);
            }
            catch (IOException)
            {
                return false; // held for a moment as it gets its name
            }
        }, "the fake Claude Code never started");
        return pid;
    }

    /// <summary>What it was written to, up to now.</summary>
    public string[] Input() => ReadShared("input.jsonl");

    public static bool IsAlive(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return false;
        }
    }

    public void Dispose()
    {
        for (var i = 0; Directory.Exists(Folder); i++)
        {
            try
            {
                Directory.Delete(Folder, recursive: true);
            }
            catch (Exception ex) when (i < 100 && ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(20); // its process is just ending
            }
        }
    }

    private string[] ReadShared(string file)
    {
        using var stream = new FileStream(Path.Combine(Folder, file), FileMode.OpenOrCreate, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }
}
