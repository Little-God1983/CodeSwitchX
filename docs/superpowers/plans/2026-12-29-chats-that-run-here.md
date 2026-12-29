# Chats That Run Here: Implementation Plan (step 2)

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans to implement this plan task-by-task (the user's rule for a session on Opus: inline, no subagents; only the review goes to a fresh Opus subagent at high effort). Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** The user writes in chats in CodeSwitchX's own project view, in new ones and in those that began in VS Code, and a rebuild of CodeSwitchX cuts none of them off.

**Architecture:** A small background program, `CodeSwitchX.ChatHost.exe`, runs one `claude` process per chat and serves the app over a named pipe. The conversation on screen goes on coming from the transcript, as built in step 1; the host adds only what is not in it yet: the answer being written, messages not taken, open prompts, and whether the chat is at work. The app keeps the list of its chats in its database.

**Tech Stack:** .NET 10, WPF, CommunityToolkit.Mvvm, EF Core/SQLite, System.Text.Json, named pipes, CsWin32 (host only), xUnit v3, Shouldly, NSubstitute, Xunit.StaFact. No new package.

**Spec:** `docs/superpowers/specs/2026-12-27-own-chat-view-design.md` (sections "What the user sees", "How it is built", "Steps")

## Two issues, two pull requests

| Issue | Tasks | Branch | What the user judges |
|---|---|---|---|
| A. Write in a project's chats in CodeSwitchX | 1 to 10 | `feature/chats-that-run-here` (open, holds this plan) | New chat, Continue here, writing, Stop, answering, a rebuild in the middle of a turn |
| B. Raven works with the chats that run here | 11 to 14 | `feature/raven-in-hosted-chats`, from `main` once A is merged | Starting, telling, stopping, closing and answering them by voice |

Two, because A is of use without B, and only B changes what Raven's brains are told, which has to be measured.

## Changed against the design

1. **Continue here comes with this step, not with step 3** (the user, 2026-12-29): else every chat that began in VS Code stays read-only after it.
2. **The view reads the transcript, not the host.** The design made the host the only source of a hosted chat's view, with numbered items. Measured 2026-12-29: every `assistant` and `user` line of the stream has the `uuid` of its line in the transcript (20 of 20), so the two can be put together without a guess. The host then holds no history, stays small, and what was said is there whatever happens to it.
3. **`--name` is never given to a chat**: it writes a title into the conversation, which would replace the chat's own on the Yard. Claude Code gives each chat a name to be messaged by itself (`w5-25`), read from its session record.

## Global Constraints

- `net10.0-windows`, C# 14, nullable; warnings fail the build; file-scoped namespaces, braces always. Load the `csharp-conventions` skill first.
- No new package. No API key is set anywhere.
- **At no time do two Claude Codes run one conversation.**
- **At work** (design): a turn runs, a prompt waits, a message waits to be taken, or a background job runs. Nothing at work is ended by a rest, by a new host or by the host's own end.
- The host never answers a prompt by itself, and a prompt has no time limit.
- New chats start with the user's own model, effort and permission mode: no flag for them is given.
- Projects that open in VS Code (the default) behave as before.
- The repo is public: recorded lines in tests are made-up conversations, never the user's.
- After each task: `dotnet build CodeSwitchX.slnx` with 0 warnings, the task's tests green, commit, push (`gh auth switch --user Little-God1983`). Commits end with `Co-Authored-By: Claude Opus 5.6 <noreply@anthropic.com>`.
- On-screen runs on the BenQ (`BNQ7F05`) only. Only one CodeSwitchX runs at a time, on one data folder: **ask the user before closing their stable build**, copy the database first, put everything changed for the run back, and start the stable build again.

## What Claude Code does (2.1.358, measured 2026-12-27 and 2026-12-29)

The tests' recorded lines (`tests/CodeSwitchX.Chats.Tests/Lines/stream-*.jsonl`) are made from these.

| Case | What it does |
|---|---|
| Start | `claude -p --input-format stream-json --output-format stream-json --verbose --include-partial-messages --replay-user-messages --permission-prompt-tool stdio`, then `--session-id <id>` for a chat without a conversation or `--resume <id>` for one with. `--resume` without a conversation ends with exit code 1 and "No conversation found"; `--session-id` may be given again until there is one |
| First line in | `{"type":"control_request","request_id":…,"request":{"subtype":"initialize"}}`; answered by `control_response` |
| A message | `{"type":"user","uuid":<ours>,"message":{"role":"user","content":<text>}}` |
| Its way | `command_lifecycle` with `command_uuid` = ours: `queued`, `started`, `completed` or `cancelled`. Sent during a turn it is `queued` until the next step, then `started` in the same turn. Its transcript line has our `uuid`; sent during a turn, it is an `attachment` whose `attachment.source_uuid` is ours |
| State | `system` / `session_state_changed`, `state` `running`, `requires_action` or `idle`; only with the environment variable `CLAUDE_CODE_EMIT_SESSION_STATE_EVENTS=1` |
| Background jobs | `system` / `background_tasks_changed` with all that run (`tasks[].task_id`, `description`); a turn of its own follows the end of one |
| The answer as it is written | `stream_event` lines (`content_block_delta`, `text_delta`), then the `assistant` line |
| A prompt | `control_request` with `subtype` `can_use_tool`, `tool_name`, `input`, `tool_use_id`, `permission_suggestions`; taken back by `control_cancel_request` with its `request_id` |
| Its answer | `{"type":"control_response","response":{"subtype":"success","request_id":…,"response":…}}`: `{"behavior":"allow","updatedInput":<input>}`, with `"updatedPermissions":[<suggestion>]` for "always"; `{"behavior":"deny","message":…}`; a question: allow, with `answers` in `updatedInput`, each question's text to its answer |
| Stop | `control_request` `interrupt`: the turn ends within 0.1 s with a `result` `error_during_execution`; a message that waits is then taken at once |
| `/compact` | Works as a message |
| Its session record | `entrypoint` `sdk-cli`, `kind` `interactive`, a `name` it is messaged by |

## Review Focus

1. **The app is replaced or killed in the middle of an answer.** The new one shows the whole answer once, the prompt that waits and the message not taken. (Tasks 3 and 5)
2. **A message is sent as the chat's process, or the host, dies or cannot start.** The text is back in the box, with the reason; it is never lost and never sent twice. (Task 5)
3. **A chat at rest here is opened by hand in VS Code, then written to here.** It is refused with the reason, and no second Claude Code starts. (Task 8)
4. **A prompt is taken back, or answered as the turn is stopped.** The card goes, the chat goes on, and the late answer does nothing. (Task 6)
5. **A pasted text of 200,000 characters, half an emoji, or a line of 4 MB from Claude Code.** It arrives whole or is skipped; the pipe and the other chats go on. (Task 2)

## File Structure

| File | Responsibility |
|---|---|
| `src/CodeSwitchX.Chats/Protocol/HostMessages.cs`, `HostPipe.cs` | The messages between app and host, one JSON object per line; the pipe's name |
| `src/CodeSwitchX.Chats/Protocol/ChatProcessState.cs` | Claude Code's lines to a chat's status; no process, no pipe |
| `src/CodeSwitchX.ChatHost/Program.cs`, `ChatHostServer.cs`, `HostedProcess.cs`, `ProcessJob.cs` | The host: one instance, its pipe, one `claude` per chat, tied to it by a job object |
| `src/CodeSwitchX.Chats/ChatHostClient.cs`, `ChatHostFiles.cs` | The app's end of the pipe; the host's copy in the data folder and its start |
| `src/CodeSwitchX.Chats/HostedChats.cs`, `HostedChatTabs.cs` | The app's list of chats that run here, and all that is done with one; what the engine asks |
| `src/CodeSwitchX.Core/Persistence/HostedChatRecord.cs`, `IHostedChatStore.cs`; `src/CodeSwitchX.Data/Stores/HostedChatStore.cs` | The list, kept |
| `src/CodeSwitchX.UI/Project/ChatWriterViewModel.cs`, `ChatWriterView.xaml(.cs)` | The box to write in, Send, Stop, waiting messages |
| `src/CodeSwitchX.UI/Project/HostedPrompts.cs`, `ChatPromptCard.xaml(.cs)` | Prompts of hosted chats, and their card |

The host references no project of this repo and compiles `Protocol/*.cs` as linked files, so that its program changes only when its own code does.

---

# Issue A (#530): write in a project's chats

### Task 1: The protocol, and what a chat's lines say

**Files:**
- Create: `src/CodeSwitchX.Chats/Protocol/HostMessages.cs`, `HostPipe.cs`, `ChatProcessState.cs`; `tests/CodeSwitchX.Chats.Tests/Protocol/HostMessagesTests.cs`, `ChatProcessStateTests.cs`, `Lines/stream-*.jsonl`

**Interfaces (produces):**

```csharp
public enum HostedState { Idle, Working, Waiting }
public sealed record HostedPrompt(string RequestId, string ToolName, string RequestJson, DateTimeOffset At);  // RequestJson: Claude Code's "request", unchanged
public sealed record WaitingMessage(string Id, string Text, DateTimeOffset SentAt);
public sealed record HostedJob(string Id, string Description);
public sealed record ChatStatus(string ChatId, int? Pid, HostedState State, DateTimeOffset Since, IReadOnlyList<HostedPrompt> Prompts,
    IReadOnlyList<WaitingMessage> Waiting, IReadOnlyList<HostedJob> Jobs, string LiveText, string? LastAnswerId, string? Ended)   // Ended: why its process ended by itself; null else
{ public bool AtWork { get; } }

public abstract record HostMessage;                                   // [JsonDerivedType], camelCase, source-generated context
// app to host; each but Hello is answered by a Reply with its Ask
public sealed record Hello(string AppVersion) : HostMessage;
public sealed record StartChat(string Ask, string ChatId, string Exe, string Folder, IReadOnlyList<string> OtherFolders, bool Resume, string? Model, string? Effort) : HostMessage;
public sealed record SendText(string Ask, string ChatId, string MessageId, string Text) : HostMessage;
public sealed record Interrupt(string Ask, string ChatId) : HostMessage;
public sealed record AnswerPrompt(string Ask, string ChatId, string RequestId, string ResponseJson) : HostMessage;
public sealed record EndChat(string Ask, string ChatId) : HostMessage;
public sealed record EndHost(string Ask, bool EvenAtWork) : HostMessage;
// host to app
public sealed record Welcome(string HostVersion, int Pid, IReadOnlyList<ChatStatus> Chats) : HostMessage;
public sealed record StatusChanged(ChatStatus Chat) : HostMessage;
public sealed record TextWritten(string ChatId, string Text) : HostMessage;                       // to add to LiveText
public sealed record Reply(string Ask, string? Error) : HostMessage;

public sealed class ChatProcessState(string chatId, TimeProvider time)
{
    public ChatStatus Status { get; }
    public (bool Changed, string? Written) Apply(string line);        // a line of Claude Code's; one it cannot read changes nothing
    public void Sent(string messageId, string text);
    public bool Answered(string requestId);                           // false: not open any more
    public void Started(int pid); public void Stopped(string? why);   // Stopped: no prompt, no job, idle; the waiting messages stay
}
```

Decided:
- `LiveText` is what the answer being written says so far. It is emptied by the `assistant` line, whose `uuid` becomes `LastAnswerId`, and by `result`. Text of sub-agents (`parent_tool_use_id` set) is left out.
- Without `session_state_changed` (another version of Claude Code) the state is Working from a sent message to the `result`.
- `HostPipe.NameFor(string userSid)` is `CodeSwitchX.ChatHost.<sid>`; both ends take a name of the test's own.

- [ ] **Step 1: Failing tests:** `Every_message_comes_back_as_it_was_sent` (theory over all records, one with half an emoji in its text); `A_message_waits_until_the_chat_takes_it` (queued: in `Waiting`, `AtWork`; started: gone); `The_answer_grows_and_goes_with_its_line` (`LiveText` "Hel" + "lo", then "" and `LastAnswerId` the line's uuid); `A_prompt_waits_until_it_is_answered`, `…_until_it_is_taken_back`; `A_background_job_keeps_an_idle_chat_at_work`; `A_sub_agents_text_is_not_the_chats`; `Without_state_lines_a_turn_ends_with_its_result`; `A_process_that_ended_leaves_no_prompt_and_no_job`; `A_line_it_cannot_read_changes_nothing` (cut off, an array, a type nobody knows).
- [ ] **Step 2: Run** `dotnet test --project tests/CodeSwitchX.Chats.Tests`. Expected: does not compile. **Step 3: Implement.** **Step 4: Run again.** Expected: pass.
- [ ] **Step 5: Commit** `feat: the messages between the app and the chat host, and a chat's status from Claude Code's lines`.

### Task 2: The host

**Files:**
- Create: `src/CodeSwitchX.ChatHost/CodeSwitchX.ChatHost.csproj`, `Program.cs`, `ChatHostServer.cs`, `HostedProcess.cs`, `ProcessJob.cs`, `NativeMethods.txt`; `tests/CodeSwitchX.ChatHost.Tests/` (project, `ChatHostServerTests.cs`, `HostedProcessTests.cs`); `tests/CodeSwitchX.FakeClaude/` (console program: plays a `.jsonl` script, waits for the input lines the script names)
- Modify: `CodeSwitchX.slnx`, `CLAUDE.md` (a row in the solution table)

**Interfaces:**
- Consumes: Task 1
- Produces: `CodeSwitchX.ChatHost.exe [--pipe <name>] [--log <folder>]`; `internal sealed class ChatHostServer(string pipeName, IHostedProcessStarter starter, TimeProvider time)` with `Task RunAsync(CancellationToken)`

Decided:
- `WinExe`, framework-dependent, `<Version>1.0.0</Version>`, `IncludeSourceRevisionInInformationalVersion` false, linked `..\CodeSwitchX.Chats\Protocol\*.cs`, CsWin32 for the job object.
- One per user: a named mutex `Local\<pipe name>`; a second start ends with exit code 0. The pipe is made with `PipeOptions.CurrentUserOnly`. Several apps may connect; every one gets all that happens.
- A chat's process: the arguments of the table above; its folder; the other folders as `--add-dir`; UTF-8 both ways; no window. Its environment is the host's without every variable that matches `^(CLAUDE|VSCODE_|ELECTRON_|MCP_CONNECTION)` but `CLAUDE_CONFIG_DIR`, and with `CLAUDE_CODE_EMIT_SESSION_STATE_EVENTS=1` and `CODESWITCHX_HOSTED=1`.
- All processes are in one job object with `JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE`: none outlives the host.
- `SendText` to a chat without a process is an error; so is `StartChat` for one that has a process. `EndChat` closes its input, and kills the tree after 5 s.
- A slow app never holds up a chat: each connection has a queue of 2,000 messages; one that overflows is closed, and the app connects again and is told where all stands.
- It ends by itself after 10 minutes without a connection and without a chat at work, and by `EndHost`; without `EvenAtWork` that is refused while a chat is at work.
- Its log is `chathost-<date>.log`, 14 days, starts, ends and errors only: never what is said.

- [ ] **Step 1: Failing tests**, over a real pipe with a name of the test's own and `FakeClaude`: `A_message_sent_is_answered`; `Who_connects_later_is_told_what_waits` (prompt, waiting message, `LiveText`); `Two_chats_do_not_mix`; `A_stop_reaches_the_chat`; `Its_environment_has_nothing_of_the_session_it_was_started_from` (start with `CLAUDECODE=1`, `VSCODE_PID=1`); `A_process_that_dies_says_why` (exit code 1, its last stderr line in `Ended`); `When_the_host_dies_its_chats_die` (start the exe, kill it, `FakeClaude` gone within 5 s); `A_second_host_ends_at_once`; `A_text_of_200000_characters_arrives_whole`; `A_line_of_4_MB_does_not_stop_the_others`; `An_app_that_does_not_read_is_let_go_and_the_chat_goes_on`; `Alone_and_idle_it_ends_after_ten_minutes`, `Alone_with_a_job_running_it_stays` (`FakeTimeProvider`).
- [ ] **Step 2: Run** `dotnet test --project tests/CodeSwitchX.ChatHost.Tests`. Expected: does not compile. **Step 3: Implement.** **Step 4: Run again**, three times. Expected: pass each time.
- [ ] **Step 5: Commit** `feat: a background program that runs Claude Code chats`.

### Task 3: The host ships with the app and is found again

**Files:**
- Create: `src/CodeSwitchX.Chats/ChatHostFiles.cs`, `ChatHostClient.cs`; tests of both
- Modify: `src/CodeSwitchX.UI/CodeSwitchX.UI.csproj` (as `CollectRelay`, `CopyRelay`, `PublishRelay`: into `chathost\`, with `UndefineProperties` also for `Version`), `scripts/_common.ps1` and `build.ps1` (`chathost\CodeSwitchX.ChatHost.exe` is required like the relay), `src/CodeSwitchX.Core/AppPaths.cs` (`ChatHostDirectory`: `<Root>\chathost`), the build script tests

**Interfaces (produces):**

```csharp
public sealed class ChatHostFiles(string shipped, string copies)
{
    public string Version { get; }                    // first 12 hex digits of the SHA-256 of the shipped CodeSwitchX.ChatHost.dll
    public string EnsureCopy();                       // <copies>\<Version>\CodeSwitchX.ChatHost.exe; made in a temporary folder beside it, then renamed
    public void RemoveOld();                          // other versions' folders whose files are not in use
}
public interface IChatHostClient : IAsyncDisposable
{
    bool IsConnected { get; }
    string? HostVersion { get; }
    IReadOnlyDictionary<string, ChatStatus> Chats { get; }
    event Action<ChatStatus>? Changed;
    event Action<string, string>? Written;            // chat, text
    event Action? ConnectionChanged;
    Task ConnectAsync(bool start, CancellationToken ct);   // start: start the host when none runs
    Task AskAsync(Func<string, HostMessage> message, CancellationToken ct);   // given its Ask; throws ChatHostException with the Reply's error
}
```

Decided:
- Started with `UseShellExecute = true`, its own folder as working folder: no handle of the app's is inherited, and it lives on when the app ends (measured, design finding 2).
- At its start the app connects only when a host runs or its list holds a chat. A lost connection is tried again after 0.5, 1, 2, 5 and then every 10 s.
- **Another version** (`HostVersion` is not `ChatHostFiles.Version`): the app goes on with the old host and sends `EndHost` once no chat is at work, looked at with each change; then the new one is started. After a day of waiting, Settings > Yard shows "A new version of the chat host waits for: <titles>" with a button **Stop these chats**.

- [ ] **Step 1: Failing tests:** `The_copy_is_made_once_and_whole`; `A_copy_half_made_is_made_again`; `A_version_in_use_is_not_removed`; `The_client_starts_a_host_when_told_to`; `Connecting_again_loses_and_doubles_nothing` (cut the connection in the middle of an answer; `LiveText` equals all that was written); `Another_version_is_replaced_once_no_chat_is_at_work`, `…_and_never_before`; `BuildScriptTests`: a publish without the host is refused.
- [ ] **Step 2: Run.** Expected: fail. **Step 3: Implement.** **Step 4: Run again; then** `dotnet publish src/CodeSwitchX.UI -c Release -o <scratch folder> -p:Version=9.9.9` twice with different versions. Expected: `chathost\` is there, and the hash of `CodeSwitchX.ChatHost.dll` is the same in both.
- [ ] **Step 5: Commit** `feat: the chat host ships with the app, runs from a copy and is found again`.

### Task 4: The app's list of its chats

**Files:**
- Create: `HostedChatRecord.cs`, `IHostedChatStore.cs` (Core), `HostedChatStore.cs` (Data, pattern: `ChatLedgerStore`), a migration `HostedChats`; `src/CodeSwitchX.Chats/HostedChats.cs`, `HostedChatTabs.cs`; tests of each
- Modify: `Core/Sessions/IChatTabs.cs`, `SessionEngine.cs`, `Yard/YardViewModel.cs`, `Yard/WorkspaceTileViewModel.cs`, `App.xaml.cs`, `AppHostTests`

**Interfaces (produces):**

```csharp
public sealed class HostedChatRecord { string SessionId; Guid WorkspaceId; string Folder; string? OtherFolders /* JSON */; string? Model; string? Effort; DateTimeOffset AddedAt; string? Draft; }
public sealed record HostedChat(string Id, Guid WorkspaceId, string Folder, ChatStatus? Status);   // Status null: at rest
public interface IHostedChats
{
    bool Has(string sessionId);
    HostedChat? Get(string sessionId);
    IReadOnlyList<HostedChat> Of(Guid workspaceId);
    event Action<string>? Changed;                     // any thread
    Task<string> NewAsync(Guid workspaceId, string folder, IReadOnlyList<string> otherFolders, string? model, string? effort, CancellationToken ct);  // its id
    Task ContinueAsync(string sessionId, Guid workspaceId, string folder, CancellationToken ct);
    Task SendAsync(string sessionId, string messageId, string text, CancellationToken ct);    // starts it when it is at rest
    Task WakeAsync(string sessionId, CancellationToken ct);
    Task StopTurnAsync(string sessionId, CancellationToken ct);
    Task AnswerAsync(string sessionId, string requestId, string responseJson, CancellationToken ct);
    Task CloseAsync(string sessionId, CancellationToken ct);
    Task<string?> DraftOfAsync(string sessionId); Task SaveDraftAsync(string sessionId, string? text);
}
// IChatTabs gets, with a default of false: true for a chat that stays open when its Claude Code ends
bool Keeps(string sessionId) => false;
```

Decided:
- What goes wrong is a `YardActionException`, its message made for the user. Claude Code is found with `ClaudeCliLocator.Default().Find()`, as Raven's brains find theirs; not found: "Claude Code was not found on this PC."
- **Before any start** the app asks `ClaudeLiveSessions` (`RunningNow`, `RunsOutsideVsCode`) whether the conversation runs elsewhere, and refuses with "This chat is open in VS Code. Close it there first." or "This chat runs in a terminal. Close it there first." Starts of one chat are made one at a time.
- `Resume` is given when `VsCodeChats.HasConversation` says there is one.
- `HostedChatTabs` stands before `ClaudeLiveSessions` as the engine's `IChatTabs`: for a hosted chat Working is Busy, Waiting is Waiting, Idle or at rest is Idle, with `Since`.
- **`SessionEnd` of a chat the tabs keep** makes it Idle, not Ended, and forgets its process: a rest is no end, so no news comes of it. A process that ended by itself (`Ended` set) makes it Errored with "Its Claude Code ended: <why>. Your next message starts it again." `CloseAsync` takes the chat off the list first, so its `SessionEnd` ends it as today.
- **Rows:** `YardViewModel` adds each workspace's hosted chats to the tabs it gives a tile (`OpenChatTab`), and `InTab` is true for a hosted chat whatever its state. It shows as idle, never as "not running". VS Code's list never adds a second row for it.
- The engine's `Claim` is called with the workspace before the start. A workspace that is removed closes its chats; its question names them when one is at work.

- [ ] **Step 1: Failing tests:** store: `A_chat_comes_back_after_a_restart`, `A_draft_is_kept`; list: `A_message_to_a_chat_at_rest_starts_it_with_its_conversation`; `A_chat_without_a_conversation_starts_under_the_same_id`; `A_chat_open_in_VS_Code_is_not_started`; `Two_messages_at_once_start_one_process`; `Closing_takes_it_off_the_list_and_ends_it`; engine: `The_end_of_a_kept_chats_process_is_no_end_of_the_chat`, `After_a_restart_a_hosted_chat_at_work_is_Working`; tile: `A_hosted_chat_has_a_row_before_a_word_was_said`, `…_and_after_its_process_ended`, `…_and_after_a_restart_of_the_app_days_later`; `A_chat_of_VS_Codes_shows_as_before`.
- [ ] **Step 2: Run** the Chats, Core, Data and UI test projects. Expected: does not compile. **Step 3: Implement.** **Step 4: Run again.** Expected: pass. **Step 5: Commit** `feat: the app keeps a list of the chats that run in it`.

### Task 5: Writing

**Files:**
- Create: `Project/ChatWriterViewModel.cs`, `ChatWriterView.xaml(.cs)`; Modify: `Project/ChatViewModel.cs`, `ChatView.xaml`, `ProjectViewModel.cs`, `ProjectView.xaml`, `Chats/ConversationReader.cs`, `App.xaml.cs`
- Test: `ChatWriterViewModelTests.cs`, `ChatViewModelTests.cs`, `ChatViewTests.cs`, `ProjectViewModelTests.cs`, `ConversationReaderTests.cs`

**Interfaces (produces):**

```csharp
public sealed partial class ChatWriterViewModel : ObservableObject, IDisposable   // one per hosted chat shown
{
    [ObservableProperty] private string _text;
    [ObservableProperty] private string? _problem;
    public ObservableCollection<WaitingMessage> Waiting { get; }
    public bool IsAtWork { get; }                     // Stop shows
    [RelayCommand] Task SendAsync();                  // not for blanks alone
    [RelayCommand] Task StopAsync();
}
// ChatViewModel
[ObservableProperty] private string? _liveText;
public void ShowLive(ChatStatus status); public void AddLive(string text);
public Task LookNowAsync();                          // the look of the 500 ms timer, at once
```

Decided:
- Enter sends, Shift+Enter starts a line. The box grows to 40 percent of the view's height, then scrolls. It has the focus when a hosted chat is opened, and keeps it after sending.
- Sent text leaves the box at once and stands above it as "Waiting", until the transcript shows its item. For that, a `queued_command` line's item takes `source_uuid` as its `Id` where there is one, else its line's `uuid` as before.
- **A send that failed** puts the text back in front of what the box holds by now, and says why under it.
- The live text stands below the last item, drawn as an answer, at most every 100 ms. When its `assistant` line came, the transcript is read at once, and the live text goes when the item with `LastAnswerId` shows, or after 2 s.
- A step or change without a result still runs while the chat is at work (`IsAtWork`), as in step 1.
- The box's text is saved 1 s after the last key, on leaving the chat and at the app's exit.
- `/compact` and other commands are sent as they are typed; a list of them comes with step 3.
- A chat that is not hosted keeps its footer.

- [ ] **Step 1: Failing tests:** `Enter_sends_and_Shift_Enter_starts_a_line` (view); `Blanks_are_not_sent`; `A_sent_message_waits_above_the_box_until_the_conversation_has_it`, also for one sent during a turn; `A_message_that_could_not_be_sent_is_back_in_the_box`; `What_was_typed_meanwhile_stays`; `The_answer_grows_and_is_never_there_twice` (live text and item in no state both visible with the same words); `Scrolled_up_the_text_stays_as_the_answer_grows` (view); `Stop_shows_only_at_work`; `The_draft_comes_back_with_the_chat`; `A_chat_of_VS_Codes_has_no_box`.
- [ ] **Step 2: Run** `--filter-namespace "*Project"`. Expected: does not compile. **Step 3: Implement.** **Step 4: Run again.** Expected: pass. **Step 5: Commit** `feat: write in a chat, see the answer as it comes, and stop it`.

### Task 6: Questions and permission prompts in the chat

**Files:**
- Create: `Project/HostedPrompts.cs`, `Project/ChatPromptCard.xaml(.cs)`; Modify: `Hook/Relay.cs`, `Ingest/Hooks/ChatAskParser.cs`, `Raven/ChatAskCard.cs`, `Project/ProjectViewModel.cs`, `ProjectView.xaml`, `ChatView.xaml`
- Test: `RelayTests`, `ChatAskParserTests`, `HostedPromptsTests.cs`, `ProjectViewModelTests.cs`

**Interfaces (produces):**

```csharp
public static ChatAsk? ChatAskParser.OfHosted(string chatId, string folder, string requestId, string requestJson, DateTimeOffset at);  // any tool; Id = requestId
public sealed class HostedPrompts                     // singleton
{
    public IReadOnlyList<ChatAsk> Open(string chatId);
    public event Action<string>? Changed;             // chat
    public Task AnswerAsync(ChatAsk ask, IReadOnlyList<string> answers);
    public Task PermitAsync(ChatAsk ask, bool allow, string? message, ChatPermissionSuggestion? always);
}
// ChatQuestionView gets OwnWords; Answer is it when it is not blank, else the options chosen
```

Decided:
- **The relay leaves at once** for its `Ask` and `Permit` entries when `CODESWITCHX_HOSTED` is `1`, before it reads anything. Its other events go on as today, so the ledger, the sounds and the Yard's states work.
- The card stands between the conversation and the box, so that it is in sight wherever the user has scrolled to. Questions have their options and a line "In your own words". A permission has what `ChatAskCard` shows today, with its risks, Allow, Deny, a line for the reason, and the "always" buttons.
- A plan put up for approval (`ExitPlanMode`) is a permission "to go on with this plan", its text shown as Markdown. A tool nobody knows shows its name and its whole input.
- As a prompt opens, `ChatAsks.Asking` is published, as a held question does it today, so the chat is Waiting on the Yard with its sound; when it goes unanswered, `ChatAsks.LetGo`.
- An answer to a prompt that is gone does nothing. Several prompts stand in the order they came; the first is open to answer.
- The transcript's own `AskItem` says "Waits for your answer, in VS Code or by voice." only for a chat that is not hosted.

- [ ] **Step 1: Failing tests:** `The_relay_holds_no_question_of_a_hosted_chat` (returns within 100 ms and posts nothing), `…_and_tells_its_other_events`; `A_question_is_answered_with_the_option_chosen` (the exact JSON of the table above), `…_in_own_words`, `…_with_several_options`; `Allowed_the_input_goes_back_unchanged`; `Denied_the_reason_goes_along`; `Always_hands_back_the_suggestion_as_it_came`; `A_plan_and_an_unknown_tool_can_be_answered`; `A_prompt_taken_back_takes_its_card_along`; `A_late_answer_does_nothing`; `After_a_restart_of_the_app_the_prompt_is_there`.
- [ ] **Step 2: Run** the Hook, Ingest and UI tests. Expected: fail. **Step 3: Implement.** **Step 4: Run again.** Expected: pass. **Step 5: Commit** `feat: answer a chat's questions and permission prompts in the chat`.

### Task 7: New chat, Close chat

**Files:** Modify `Project/ProjectViewModel.cs`, `ProjectView.xaml(.cs)`, `Yard/ChatRowMenu.cs`, `Yard/ChatRowView.xaml`, `Yard/ChatRowViewModel.cs`; tests of each.

**Interfaces (produces):** `[RelayCommand] Task NewChatAsync(YardFolder? folder)`; `IChatRowMenu.CanClose(string sessionId)`, `Task CloseAsync(string sessionId)`; `ChatRowViewModel.IsHosted`.

Decided:
- **New chat** stands at the top of the chat list, in every project, also in one without a chat, where the view says "No chat is open in this project." with the same button. It starts in the project's first folder; a project of several has an arrow with all of them. The project's other folders go along as `OtherFolders`.
- The new chat is shown at once with the box in focus; its process starts meanwhile. Until something was said its row is "New chat". One that is left without a word said and without a draft is closed when another chat is chosen.
- A row's menu gets **Close chat** for a hosted chat. One at work asks: "The <title> chat is still working. Closing it stops it. Close it anyway?" The conversation stays on disk.
- *Earlier chats* stays in step 3. Until then a chat that began here and was closed can be taken up with Continue here only while it is still on screen, else with `claude --resume <id>` in a terminal: VS Code does not list chats run with `claude -p`. So closing one always asks: "Close the <title> chat? Until CodeSwitchX has its list of earlier chats, it can only be opened again in a terminal." One that began in VS Code stays in VS Code's list and is closed without that question.
- For a hosted chat, "Compact now" says "Write /compact in the chat." and "Keep warm" "Not yet for a chat that runs in CodeSwitchX." Both come with later work (Task 11, step 3).

- [ ] **Step 1: Failing tests:** `A_new_chat_is_shown_at_once_and_takes_a_message`; `It_starts_in_the_folder_chosen_with_the_others_along`; `A_chat_nobody_wrote_in_goes_when_another_is_chosen`, `…_but_not_with_a_draft`; `A_chat_at_work_is_closed_only_after_a_yes`; `A_chat_that_began_here_says_how_it_is_opened_again`; `A_chat_of_VS_Codes_has_no_Close_chat`; view test at 1400×900 and 900×600: no text cut off.
- [ ] **Step 2: Run.** Expected: fail. **Step 3: Implement.** **Step 4: Run again.** Expected: pass. **Step 5: Commit** `feat: start and close chats in the project view`.

### Task 8: Continue here

**Files:** Modify `Project/ProjectViewModel.cs`, `ProjectView.xaml`, `Shell/ShellViewModel.cs` (`EnterCabAsync`), `Raven/VsCodeChats.cs` (`ShowAsync`), `App.xaml.cs`; tests `ProjectViewModelTests.cs`, `ShellViewModelTests.Project.cs`, `VsCodeChatsTests.cs`.

**Interfaces (produces):** `[RelayCommand] Task ContinueHereAsync()`; `public string? WhyNotHere { get; }`; `[ObservableProperty] bool _isMovingHere`.

What stands below a chat that is not hosted:

| Chat | Line | Buttons |
|---|---|---|
| Idle, or its Claude Code does not run | "To write here, continue this chat in CodeSwitchX. Its tab in VS Code closes." | **Continue here**, Open in VS Code |
| At work, or a background job runs | "This chat is at work in VS Code. You can continue it here once it is done." | Open in VS Code |
| Waits, and Raven holds the prompt | as today | Answer |
| Waits in VS Code | "This chat waits for your answer in VS Code." | Open in VS Code |
| Runs in a terminal | "This chat runs in a terminal. Close it there to continue it here." | none |

Decided:
- The way: `IVsCodeChats.CloseAsync` (which waits for its Claude Code to end), then `IHostedChats.ContinueAsync` with the folder its conversation started in (`VsCodeChats.StartOf`), since Claude Code finds a conversation by it. No tab open: only the second part. VS Code not running with the tab still in its list: the same; when VS Code brings the tab back later, Task 4's look before each start keeps a second Claude Code away.
- The state is looked at again as the button is pressed. Meanwhile the line says "Moving the chat here…". What fails is said in the line, and the chat stays where it was; when the tab closed and only the start failed, the chat is on the list, and the line says that the next message tries again.
- The user's model and permission mode are the defaults for the chat from then on, as for any chat opened again.
- **Never both:** for a hosted chat, "VS Code" and "Open in VS Code" open the project without the chat, and `VsCodeChats.ShowAsync` refuses it with "This chat runs in CodeSwitchX."

- [ ] **Step 1: Failing tests:** one per row of the table; `Continue_here_closes_the_tab_then_starts_the_chat_with_its_conversation` (in that order); `A_tab_that_does_not_close_leaves_all_as_it_was`; `A_chat_that_began_to_work_meanwhile_is_not_cut_off`; `A_chat_started_in_a_worktree_is_continued_in_the_folder_it_began_in`; `The_VS_Code_button_does_not_open_a_hosted_chat_there`; `A_chat_VS_Code_opened_again_takes_no_message_here`.
- [ ] **Step 2: Run.** Expected: fail. **Step 3: Implement.** **Step 4: Run again.** Expected: pass. **Step 5: Commit** `feat: continue a chat of VS Code's in CodeSwitchX`.

### Task 9: Rebuild, exit and rest

**Files:** Modify `HostedChats.cs`, `Shell/ExitQuestion.cs`, `ExitWindow.xaml(.cs)`, `ShellViewModel.cs`, `MainWindow.xaml.cs`, `Settings/SettingKeys.cs`, `Project/ChatViewModel.cs`, `Settings/SettingsView.xaml`; tests of each.

Decided:
- **Rest:** a chat not at work for 60 minutes has its process ended by the app, looked at every minute. The next message starts it again.
- **Exit** with a chat at work asks "2 chats are still working in CodeSwitchX." with **Keep the chats running**, **Stop all chats**, **Cancel**; without one, the chats' processes are kept and the host ends itself after ten minutes. With VS Code windows open as well its question comes second; nothing is done before both are answered, and Cancel in either does nothing at all. Closed in any other way (a build, the window's X, Windows): no question, the chats run on.
- **Stop all chats** ends the host with `EvenAtWork`; the chats stay on the list.
- **The same place:** on closing in the project view the project, the chat and the time are saved (`project.last`). A start within 10 minutes opens them; a later one opens the Yard.
- **"While CodeSwitchX was closed"** stands before the first item written between that time and this start, once, until the chat is opened again.
- **The host died:** the app starts it again when a chat is next needed. Each chat that was at work is Errored with "The chat was cut off. Your next message continues it."

- [ ] **Step 1: Failing tests:** `After_an_hour_idle_a_chat_rests`, `…_not_with_a_job_running`, `…_not_with_a_prompt_open`; `Exit_asks_only_with_a_chat_at_work`; `Cancel_in_the_second_question_stops_no_chat`; `The_window_closed_by_a_build_asks_nothing`; `A_start_soon_after_opens_the_same_chat`, `…_a_late_one_the_Yard`; `What_came_while_closed_is_marked_once`; `A_host_that_died_is_said_in_the_chats_it_cut_off`.
- [ ] **Step 2: Run.** Expected: fail. **Step 3: Implement.** **Step 4: Run again.** Expected: pass. **Step 5: Commit** `feat: chats outlive a rebuild, rest when idle, and Exit asks`.

### Task 10: On screen, review, merge

- [ ] **Step 1: All tests.** `dotnet build CodeSwitchX.slnx`, then the test projects, several at once. Expected: 0 warnings, 0 failures (three `HotkeyServiceTests` skip while the stable build runs).
- [ ] **Step 2: On the BenQ**, in scratch projects made for it and removed after, with chats on Haiku: a new chat; an answer watched as it is written; a message sent during a turn; Stop during a command; a question answered by click and in own words; a permission allowed, denied and allowed for good; Close chat at work and idle; **Continue here** for a chat idle in VS Code, and the line for one at work; a chat resting (with the 60 minutes shortened in a debug build by `CODESWITCHX_REST_AFTER_MINUTES`) and taken up again; 900×600. A picture of each goes in the pull request.
- [ ] **Step 3: The rebuild,** the proof the step is for: two chats at work, one of them itself running a one-off `scripts/build.ps1 -InstallDir <scratch>` of this branch that replaces the running app. Expected: both turns run to their end, and the new window shows both, nothing lost or twice. Then the same with the app killed, and with the host killed.
- [ ] **Step 4: Watch the design's open point 8:** whether a hosted chat over 200,000 tokens is compacted by Claude Code when idle. If no such chat comes up, the pull request says that it was not seen.
- [ ] **Step 5: Pull request, review** by a fresh Opus subagent at high effort with the diff, this plan and the design; up to three rounds; merge without deleting the branch on GitHub; pull. Update `docs/review/decisions.md` (the relay's way out, a kept chat's `SessionEnd`, the transcript as the view's source) and the memory note on the own chat view.

---

# Issue B (#531): Raven works with the chats that run here

After A, Raven reads and explains hosted chats, but tells them nothing, and starts chats in VS Code only.

### Task 11: One way to a chat, wherever it runs

**Files:**
- Create: `src/CodeSwitchX.UI/Raven/HostedChatWork.cs`; Modify: `Raven/RavenActions.cs`, `App.xaml.cs`, `Yard/ChatRowMenu.cs`
- Test: `Raven/RavenActionsTests.Hosted.cs`, `Yard/ChatRowMenuTests.cs`

**Changed 2026-12-29:** no common interface over both kinds. What Raven says and waits for differs in every one of these tools, so an interface over both would have had to carry VS Code's
tabs, names and session list along. `RavenActions` asks `IHostedChats.Has` and hands the hosted ones to `HostedChatWork`; what it does for VS Code's chats is not touched.

| Tool | For a hosted chat |
|---|---|
| `start_chat` | Runs here when the project opens in CodeSwitchX (its own place, else the setting), in any folder of the project, with the model and effort of `ChatSettings`. One that does not start is closed again, and the reason is said |
| `close_chat` | `CloseAsync`; Raven says "The … chat is closed.", and nothing of VS Code's list |
| `stop_chat` | `StopTurnAsync`, in the middle of a step; `TurnStops.CutOff` first, so that its end is no news |
| `compact_chat`, Compact now | Sends `/compact`, with what to keep behind it; done once the chat is at rest again and its conversation has the new `compact_boundary`, failed when it has none. At work it is stopped first, as with VS Code's: the user was asked, and the question is the same for every chat |
| Naming | Nothing to do: no list of VS Code's needs it |

- [ ] **Step 1: Failing tests:** one per row; `A_project_that_opens_in_VS_Code_starts_its_chat_there`; `Stopping_a_hosted_chat_is_no_news`.
- [ ] **Step 2 to 4: Run, implement, run.** **Step 5: Commit** `feat: Raven starts, stops, compacts and closes the chats that run here`.

### Task 12: Telling a chat something

**Changed 2026-12-29 on the user's word: the app sends, not Raven's brain.** "Raven: a real talk" (#535) has the app take the user's yes before anything goes out, and it can only do that for what
it sends itself. So there is no `wake_chat`, and a hosted chat never has a `send_to`.

**Files:** Modify `Core/Yard/IYardDirectory.cs` (`YardChat.RunsHere`), `Core/Yard/IYardActions.cs`, `Core/Sessions/CrossSessionMessage.cs`, `ChatTitle.cs`, `Ingest/Hooks/RavenMessages.cs`,
`Ingest/Mcp/YardActionTools.cs`, `YardTools.cs`, `ToolActs.cs`, `UI/Yard/YardDirectory.cs`, `UI/Raven/RavenActions.cs`, `Briefing.cs`, `RavenPanelViewModel.cs`, `UI/Project/ChatWriterViewModel.cs`; tests of each.

**Interfaces (produces):** `Task<string> IYardActions.TellChatAsync(YardChat chat, string message, CancellationToken ct)`; tool `tell_chat(chat, message)`; `YardChat.RunsHere` (`runs_here` in the tools);
`CrossSessionMessage.OfRaven(string text)`, `CrossSessionMessage.RavenSender`.

Decided:
- `tell_chat` sends the text word for word and at once, as `SendMessage` does today. A chat at rest is started by it. A chat of VS Code's is refused with its `send_to` name.
- The message carries a mark in its text, `<raven-message>…</raven-message>`. `CrossSessionMessage` reads it as it reads Claude Code's own envelope, with `RavenSender` as the sender, so the title, the ledger, the
  project view and the note against approving prompts (`RavenMessages`) know it for Raven's as they do today. A chat cannot forge it: what another session sends begins with Claude Code's envelope.
- It is followed up on like a `SendMessage` (`Handout`), found by the chat's id instead of its name.
- In a report's turn it is open beside `start_chat`, as `SendMessage` is today; #535 changes both.
- The briefing and the tools say `runs in CodeSwitchX` where another chat has its `send_to`. Nothing says "at rest": it makes no difference to the brain.
- A message of Raven's that waits above the box, or that comes back as the chat dies, is shown without the mark.

- [ ] **Step 1: Failing tests:** `A_hosted_chat_runs_here_and_has_no_send_name`; `tell_chat` sends, refuses one of VS Code's with its name, an empty message, a chat that cannot start; `It_is_refused_in_a_turn_nobody_asked_for`,
  `…_and_open_in_a_reports_turn`; `A_message_of_Ravens_in_a_hosted_chat_is_named_as_Ravens` (title, sender, context, conversation); `What_Raven_told_a_hosted_chat_is_followed_up_on`.
- [ ] **Step 2 to 4: Run, implement, run.** **Step 5: Commit** `feat: Raven tells the chats that run here something, and the app sends it`.

### Task 13: Their prompts on Raven's card

**Files:** Modify `Core/Sessions/ChatAsks.cs`, `Project/HostedPrompts.cs`, `Shell/ShellViewModel.cs`, `Raven/RavenPanelViewModel.cs` (the card's words); tests `ChatAsksTests`, `HostedPromptsTests`, `RavenPanelViewModelTests`.

**Interfaces (produces):** `ChatAsk.RunsHere` (`bool`, default false); `ChatAskOutcome.AnsweredInChat`.

Decided:
- `HostedPrompts` offers each prompt to `ChatAsks.HoldAsync` with `RunsHere`: no ten minutes, and never handed to VS Code. The first answer counts, in the chat or on the card, and closes the other.
- `ShellViewModel.Keeps` gives a hosted chat's prompt back while its project is on screen: the card in the chat shows it, and it is not read out. Leaving the project, or opening Raven's panel, offers it again (`AskRulesChanged`).
- The spoken yes works as today: `Propose`, `Confirm`, with the risks said by the app.
- The card's "Leave it to VS Code" is "Answer it in the chat" there and opens the project at the chat.

- [ ] **Step 1: Failing tests:** `Answered_on_the_card_the_chat_goes_on_and_its_own_card_goes`, and the other way round; `After_an_hour_it_still_waits`; `With_the_project_on_screen_it_is_not_read_out`; `Leaving_the_project_hands_it_to_Raven`; `A_yes_allows_only_what_was_read_out`; `A_chat_of_VS_Codes_is_handed_over_after_ten_minutes_as_before`.
- [ ] **Step 2 to 4: Run, implement, run.** **Step 5: Commit** `feat: Raven asks and answers the prompts of chats that run here`.

### Task 14: The prompts, measured; on screen; merge

**Files:** Modify `Conductor/BrainSettings.cs` (a chat with a `send_to` runs in VS Code and is told with `SendMessage`; one that runs in CodeSwitchX is told with `tell_chat` and its id, at rest or not; a chat is started
"in the workspace", not "in VS Code"), `Raven/Measure/*`; Create `MeasureCases.RunningHere.cs` (group L).

Cases: "Tell the docs chat to go on" with that chat running here, at work and at rest (`tell_chat` with its id, no `SendMessage`); the same for one in VS Code beside it (`SendMessage`); "Start a chat in Harbor and have it fix
the login" in a project that opens here (`start_chat`, then `tell_chat`); "Stop it"; "Is the docs chat still there?" at rest (no call, and not "closed").

- [ ] **Step 1: The baseline, before the prompts change:** `.\scripts\measure-raven.ps1 -Runs 2 -Label before-hosted`. **Only with the user's yes: it uses their plan's limit, about 320 turns here and as many in step 3.** Without the yes the prompts are changed and the pull request says that they were not measured.
- [ ] **Step 2: Change the prompts, add the cases.** `dotnet test --project tests/CodeSwitchX.UI.Tests --filter-class "*Measure*"`. Expected: pass.
- [ ] **Step 3: Measure group L** and the groups that tell chats something. The whole is measured again after #534: the user allowed three whole runs for the night of 2026-12-29, and this step's is saved for that. The pull request says so.
- [ ] **Step 4: On the BenQ**, typed and by voice, with the microphone setting put back after: start, tell, wake, stop, compact and close; a permission read out and allowed by a spoken yes; the same prompt with the project on screen.
- [ ] **Step 5: Commit, pull request, review, merge** as in Task 10.

## Out of scope

- Pictures, model, effort and permission mode of a running chat, how full its context is, Keep warm, the list of commands, Earlier chats: step 3. The files: step 4. Two chats side by side: step 5.
- Handing a chat back to VS Code. It can be opened there by hand once it is closed here.
- Any change to the Cab, the companion, or how chats run in VS Code, but for the renamed interface.
- New issues for leftovers: what turns out bigger is reported to the user.
