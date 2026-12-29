# A draft pull request shows as a draft, and Merge marks it ready first (#528)

Decided by the user on 2026-12-29. One pull request delivers all of it. Where the code does not fit a decision below, stop and report: do not improvise.

## Goal

Today a draft pull request looks like any other in the Yard's pull request list. Its Merge button opens the strip, the merge goes to GitHub, and GitHub
refuses: `Can't merge #153: GraphQL: Pull Request is still a draft (mergePullRequest)`. After this work:

1. A draft pull request's row carries a small "Draft" mark, in the panel's list and in the pill's preview on the tile (both use one template).
2. The merge strip of a draft row says: "It is a draft. Merging marks it ready for review first."
3. One press in the strip marks it ready for review (`gh pr ready`) and then merges it, and pulls where Merge and pull was chosen.
4. A merge that is refused after the pull request was marked ready says so ("It is marked ready now."), and the list is read again, so the mark leaves the row.
5. When marking it ready fails, nothing is merged and the line says why.

## What is so today (read these first)

- `src/CodeSwitchX.Core/GitHub/GitHubItem.cs`: the record `GitHubItem` (a row of either kind) and `RepoActivity.SameItem`, which compares two items field
  by field for "did the preview change".
- `src/CodeSwitchX.Core/GitHub/GitHubReader.cs`: `QueryTemplate` (GraphQL, the preview's five newest; the pull request nodes ask
  `headRefName headRefOid baseRefName isCrossRepository author{login}`), the full list read (`gh pr list … --json
  number,title,url,updatedAt,labels,headRefName,headRefOid,baseRefName,isCrossRepository,author`), and `ParseItem`, which makes an item of a row of either read.
- `src/CodeSwitchX.Core/GitHub/GitHubMerger.cs`: `MergeOutcome` and `GitHubMerger.MergeAsync`, which runs `gh pr merge <n> -R <slug> --merge
  [--match-head-commit <sha>]` through `IGhCli.ListAsAsync` as the reading account, and turns what gh printed into an outcome. `Reason` shortens gh's text.
- `src/CodeSwitchX.UI/Yard/YardGitJobs.cs`: `MergeAsync` runs the merger as the checkout's job and makes the `GitJobOutcome` the panel shows
  ("Can't merge #9: …", "Merged #9."). `Reread: true` makes the open panel read its list again; `ChangedGitHub: true` makes the Yard read the pills again.
- `src/CodeSwitchX.UI/Yard/MergeStrip.cs`: the strip's record. `src/CodeSwitchX.UI/Yard/GitHubPanelViewModel.cs`: `OpenMerge`, `StripFor` (builds the strip),
  `Merge(bool pull)` (starts the job).
- `src/CodeSwitchX.UI/Yard/YardView.xaml`: the style `GitHubRows`, whose item template holds the row's Merge button and the strip under the row.
- `src/CodeSwitchX.UI/App.xaml`: the data template `GitHubRowTemplate` (number, title, then a `WrapPanel` of labels, branch, author, age). It is the row in
  the panel and in the pill's preview.
- Tests: `tests/CodeSwitchX.Core.Tests/GitHub/GitHubReaderTests.cs`, `tests/CodeSwitchX.Core.Tests/GitHub/GitHubMergerTests.cs` (its `FakeGh` gives one
  answer to every run), `tests/CodeSwitchX.UI.Tests/Yard/GitHubListViewModelTests.Merge.cs` (`OpenForMerge`, `MergingJobs`),
  `tests/CodeSwitchX.UI.Tests/Yard/FakeMergeGh.cs` (one `Answer` for every run).
- gh's behaviour, which the decisions build on:
  - `gh pr ready <n> -R <slug>` exits 0 when it marked the pull request ready, and also when it was ready already (it then prints a warning,
    `! Pull request acme/tool#9 is already "ready for review"`).
  - On a closed or merged pull request it exits 1 and prints to stderr:
    `X Pull request acme/tool#9 is closed. Only draft pull requests can be marked as "ready for review"`.
  - `gh pr list --json` and GraphQL's `PullRequest` both know the field `isDraft` (a boolean).

## Decisions

**D1. `GitHubItem` gets `bool IsDraft = false` as its last parameter**, with a `<param>` line as the others have ("Pull requests only: it is a draft, which
GitHub does not merge until it is marked ready (#528)."). `RepoActivity.SameItem` compares it. Reason: a default keeps every existing construction compiling,
and a pull request that turns ready must count as a change of the preview, or the tile keeps the old mark.

**D2. Both reads ask for `isDraft`.** In `QueryTemplate` the pull request nodes become `… baseRefName isCrossRepository isDraft author{login} …`; the list
read's `--json` becomes `number,title,url,updatedAt,labels,headRefName,headRefOid,baseRefName,isCrossRepository,isDraft,author`. `ParseItem` reads it as it
reads `isCrossRepository`: `row.TryGetProperty("isDraft", out var d) && d.ValueKind == JsonValueKind.True`. A missing or odd value is "no draft", never a
skipped row. Reason: the row then offers the plain merge, and GitHub's own refusal still says what is wrong.

**D3. `GitHubMerger.MergeAsync` gets `bool markReady`, placed before the `CancellationToken`:**
`MergeAsync(GitHubRepo repo, string account, int number, string baseBranch, string? headSha, bool markReady, CancellationToken ct)`. Every caller passes it
(the tests pass `false` where they do today's merge). Reason: the token stays last, as everywhere in the repo.

With `markReady`, before the merge it runs `["pr", "ready", "<number>", "-R", repo.Slug]` through `_gh.ListAsAsync(account, …)`, as the merge does (the
long timeout: a write that is killed midway is the worse case). Then:

| `gh pr ready` came to | What happens |
|---|---|
| exit 0 (`Output` is not null) | The merge runs. The outcome it comes to carries `MadeReady: true`, whatever it is. |
| timed out | No merge. `new MergeOutcome(false, "it is a draft, and gh took too long to mark it ready. Check the pull request on GitHub.")` |
| failed, and stderr or stdout contains `is closed` (ordinal, ignoring case) | The merge runs all the same, `MadeReady` stays false. Reason: a row that was merged or closed elsewhere since the read; the merge's own answer says which ("was already merged" is handled there and makes the row leave). |
| failed otherwise | No merge. `new MergeOutcome(false, $"it is a draft, and marking it ready failed: {why}")`, where `why` is `Reason(ErrorOutput, baseBranch) ?? Reason(FailureOutput, baseBranch) ?? "is gh signed in?"`, as the merge works out its own reason. |

`MergeOutcome` gets `bool MadeReady = false` as its last parameter, with a `<param>` line ("It was a draft, and was marked ready for review on the way
(#528): it stays ready when the merge is then refused."). Keep today's body of `MergeAsync` as it is in a private method and set `MadeReady` on what it
returns (`outcome with { MadeReady = true }`), so that no return of the merge can forget it. Update the class's summary: it now also marks a draft ready.

**D4. `YardGitJobs.MergeAsync` gets `bool markReady = false` as its last parameter** and hands it to the merger. Its outcomes change in three places:

- Not merged: the message is `$"Can't merge #{number}: {merge.Text}{ready}{unknown}"`, where `ready` is `" It is marked ready now."` when
  `merge.MadeReady`, and `unknown` is today's `notPulled` part. `ChangedGitHub` and `Reread` become `merge.Unknown || merge.Moved || markReady`. Reason: once
  a draft was sent to be marked ready, the row's mark may be wrong, whatever came of it.
- Queued: add `Reread: markReady`, for the same reason (the row stays, its mark must go).
- Merged: nothing changes; the row leaves.

The running text stays "Merging #9…".

**D5. `MergeStrip` gets `string? DraftLine = null` as its last parameter**, with a `<param>` line. `StripFor` sets it to
`"It is a draft. Merging marks it ready for review first."` when `row.Item.IsDraft`, and to null otherwise. The buttons keep their texts ("Merge and pull",
"Merge only", "Merge"). `Merge(bool pull)` passes `markReady: strip.DraftLine is not null`. Reason: the merge does what the strip the user looked at said,
not what a list read since says; marking a pull request ready that is ready by now does nothing.

In `YardView.xaml`, the strip shows `DraftLine` in a `TextBlock` of its own between the question and the checkout line: `TextWrapping="Wrap"`,
`Margin="0,2,0,0"`, collapsed when null (`Converter={StaticResource NullToCollapsed}`), full opacity (it is the line that matters).

**D6. The "Draft" mark is the first child of the `WrapPanel` in `GitHubRowTemplate` (`App.xaml`), before the labels:** a `Border` shaped as the labels are
(`CornerRadius="8" Padding="6,0,6,1" Margin="0,0,4,2" BorderThickness="1"`), `BorderBrush="#6E7681"`, no background, holding a `TextBlock` with
`Text="Draft" FontSize="11" Foreground="#B0B0B0"`. `Visibility="{Binding Item.IsDraft, Converter={StaticResource BoolVisible}}"`. Add a short XAML comment
with the issue number. Reason: grey as GitHub shows a draft, and in the template both the panel and the preview use.

**D7. Nothing else changes.** Not Raven's tools (`YardInsightTools`), not `PullRequestState`, not the row's Merge button or its tooltip, not
`docs/review/decisions.md`, no new package, no way to turn a pull request back into a draft.

**D8 (review round 1). A merge that GitHub refuses as a draft reads the list again.** A row that was ready when the list was read, and was turned into a
draft since, is sent without `markReady` and refused with "Pull Request is still a draft". `MergeOutcome` gets `bool Draft = false` (last parameter, with a
`<param>` line). The merge's own part of `GitHubMerger` (`MergeNowAsync`) recognises `still a draft` in what gh printed (ordinal, ignoring case), before the
general reason, and returns `new MergeOutcome(false, "it is a draft now. Merge again, and it is marked ready first.", Draft: true)`. In
`YardGitJobs.MergeAsync` the re-read becomes `merge.Unknown || merge.Moved || merge.Draft || markReady`. Reason: without the re-read the row never gets its
mark, and every further press is refused the same way until the panel is closed.

**D9 (review round 1). A draft whose branch moved is not marked ready.** With `markReady` and a `headSha`, `GitHubMerger.MergeAsync` first reads the head:
`["pr", "view", "<number>", "-R", repo.Slug, "--json", "headRefOid"]` through `_gh.AnswerAsAsync` (a single read, the short timeout). When the answer is
JSON with a string `headRefOid` that differs from `headSha`, it returns the outcome a moved head has today (`Moved: true`, the same text, taken from one
constant) and runs neither `pr ready` nor the merge. A read that fails, times out or cannot be parsed changes nothing: `pr ready` and the merge run, and
the merge's own `--match-head-commit` still guards the merge. Without a `headSha`, and without `markReady`, there is no such read. Reason: a draft is the
pull request a chat is most likely still pushing to; marking it ready at a commit nobody looked at may call reviewers and start checks for nothing.

**D10 (review round 2). The read before `pr ready` also asks whether the pull request is still open, and it is made for every draft.** It replaces
D9's read: with `markReady`, with or without a `headSha`, `["pr", "view", "<number>", "-R", repo.Slug, "--json", "headRefOid,state"]` through
`_gh.AnswerAsAsync`. In this order:

1. `state` is `MERGED` or `CLOSED` (ordinal, ignoring case): neither the head check nor `pr ready` runs; the merge runs, and its own answer says what the
   pull request is ("was already merged" makes the row leave and the pull follow, as for a row that is no draft). `MadeReady` stays false.
2. Otherwise, with a `headSha` and a `headRefOid` that differs: the moved outcome of D9.
3. Otherwise, and for a read that fails or cannot be parsed: `pr ready`, then the merge, as before.

Reason: a draft that a chat pushed to, marked ready and merged since the read has a moved head too; the head check alone said "Can't merge … it changed"
and pulled nothing, where a row that is no draft says "was merged already" and pulls.

Three smaller points of the same round:

- When `pr ready` said `is closed` (the read of D10 failed, so D3's row is reached) and the merge then answers as a draft (`outcome.Draft`), the text is
  the ready step's own reason (`Reason(ready.ErrorOutput, …) ?? Reason(ready.FailureOutput, …)`), not "Merge again, and it is marked ready first", which
  was just refused.
- When `pr ready` fails with GitHub's `Something went wrong while executing your query` (take the phrase from one constant shared with the merge's test of
  it), nothing is merged and the text is "it is a draft, and GitHub had a problem on its side while marking it ready. Merge again." No time, no request id,
  as for the merge (#469).
- The "Draft" mark's `Border` in `GitHubRowTemplate` gets `VerticalAlignment="Top"`: in the outer `WrapPanel` it stretched to the height of labels that
  wrap to two lines.
- The `<param>` line of `MergeOutcome.Draft` covers both of its cases: refused as a draft the row did not show, and refused as a draft right after it was
  marked ready.

## Tasks

Work test-first: write the tests of a task, see them fail for the right reason, then the code. Commit after each task on `feature/draft-pull-requests`
with a message in the repo's style, ending in `(#528)`, for example `feat: the pull request list reads whether one is a draft (#528)`. Do not push.

### Task 1: the reads know a draft (Core)

Depends on nothing.

- `GitHubItem.cs`: D1. `GitHubReader.cs`: D2.
- `GitHubReaderTests.cs`:
  - the test that pins the list read's arguments (it holds the `--json` string) gets the new string;
  - the test that checks the GraphQL query for `baseRefName isCrossRepository` checks `baseRefName isCrossRepository isDraft`;
  - new: a list row with `"isDraft":true` gives `IsDraft`, one with `false` and one without the field give no draft, and none is skipped;
  - new: a GraphQL preview node with `"isDraft":true` gives `IsDraft`;
  - new: two `RepoActivity` that differ only in one pull request's `IsDraft` are not `SameAs` each other.

Check: `dotnet test --project tests/CodeSwitchX.Core.Tests --filter-class "*GitHubReaderTests"` passes, with the new tests in the count.

### Task 2: the merger marks a draft ready first (Core)

Depends on nothing.

- `GitHubMerger.cs`: D3.
- `GitHubMergerTests.cs`: `FakeGh` takes one or more answers (`params GhAnswer[]`): each run takes the next, the last one is given again. Every existing call
  of `MergeAsync` gets `false` for `markReady`. New tests:
  - a draft is marked ready as the reading account and then merged: the runs are `["pr", "ready", "405", "-R", "acme/tool"]` and then the merge, both as
    `"reader"`; the outcome is `new MergeOutcome(true, MadeReady: true)`;
  - a draft whose merge is then refused (conflict text) has `MadeReady` true and the conflict's reason;
  - marking ready fails (`ErrorOutput: "GraphQL: Resource not accessible by integration (markPullRequestReadyForReview)\n"`): one run only, not merged, the
    text starts with "it is a draft, and marking it ready failed: " and holds gh's reason, `MadeReady` false;
  - marking ready runs out of time: one run only, the text of D3, `Unknown` false;
  - a pull request closed since (`ErrorOutput: "X Pull request acme/tool#9 is closed. Only draft pull requests can be marked as \"ready for review\"\n"`)
    is still sent to merge, and a merge that answers "was already merged" comes to `new MergeOutcome(true, AlreadyMerged: true)`;
  - without `markReady` nothing is marked ready (one run, the merge).
- `YardGitJobs.cs`: only what makes it compile (`markReady: false` handed through comes in task 3).

Check: `dotnet test --project tests/CodeSwitchX.Core.Tests --filter-class "*GitHubMergerTests"` passes; `dotnet build CodeSwitchX.slnx` is green.

### Task 3: the job and the strip (UI)

Depends on tasks 1 and 2.

- `YardGitJobs.cs`: D4. `MergeStrip.cs` and `GitHubPanelViewModel.cs`: D5 (the code part).
- `FakeMergeGh.cs`: a second property `ReadyAnswer` (default `new(string.Empty)`), given when the run's arguments start with `pr`, `ready`; `Answer` stays
  the merge's. `Runs` keeps every run.
- `GitHubListViewModelTests.Merge.cs`: `OpenForMerge` gets `bool draft = false` and sets `IsDraft` on the pull request. New tests:
  - the strip of a draft has the `DraftLine` of D5; the existing test that compares a whole `MergeStrip` keeps proving it is null otherwise;
  - merging a draft from the strip runs `pr ready` and then `pr merge`, both as the account, and the panel says "Merged #9.";
  - merging a pull request that is no draft runs no `pr ready`;
  - a draft whose merge is refused for a conflict: the line is "Can't merge #9: it has conflicts with main. It is marked ready now.", it is shown as failed,
    and the list is read again (follow `A_merge_that_may_have_gone_through_reads_the_list_again_and_a_merged_row_leaves` for how a second read is seen);
  - at the job's level (follow `A_merge_that_ran_out_of_time_still_ends_as_a_merge_job`): marking ready failed gives an outcome that did not merge, with
    `Reread` and `ChangedGitHub` true; a queued draft gives `Reread` true.

Check: `dotnet test --project tests/CodeSwitchX.UI.Tests --filter-class "*GitHubListViewModelTests"` passes.

### Task 4: the mark and the strip's line on screen (XAML)

Depends on task 3.

- `App.xaml`: D6. `YardView.xaml`: the `DraftLine` text block of D5.
- No render test is asked for. Check every binding path by hand against `GitHubRow` and `MergeStrip` (WPF does not report a wrong path).

Check: `dotnet build CodeSwitchX.slnx` is green (XAML errors show only there), then the whole suite: `dotnet test --solution CodeSwitchX.slnx`.

### Task 5: what review round 1 found

Depends on tasks 1 to 4.

- `GitHubMerger.cs`, `YardGitJobs.cs`: D8 and D9.
- `GitHubMergerTests.cs`: a merge refused with `GraphQL: Pull Request is still a draft (mergePullRequest)` gives the outcome of D8; with `markReady` and a
  head: a moved head gives one run (the read) and `Moved`, the same head gives read, ready, merge in that order, a read that fails or answers no JSON goes
  on to ready and merge; no head, or no `markReady`, gives no read.
- `FakeMergeGh.cs`: a `ViewAnswer` for runs that start with `pr`, `view`; its default is a failed read (`new(null)`), so the tests that exist go on as before.
- `GitHubListViewModelTests.Merge.cs`:
  - a row that is no draft, refused as a draft: the line is "Can't merge #9: it is a draft now. Merge again, and it is marked ready first.", the list is
    read again, the row then is a draft and the strip opened on it has the draft line;
  - the strip's word holds (D5): a strip opened on a draft still runs `pr ready` after a list read brought the row as ready, and a strip opened on a ready
    row runs none after a list read brought it as a draft;
  - Merge and pull on a draft that goes through: `pr ready`, `pr merge`, then the pull, and the line says both;
  - a draft marked ready whose merge ran out of time, with a pull asked for: "Can't merge #9: gh took too long. Check the pull request on GitHub. It is
    marked ready now. Nothing was pulled."

Check: the three test classes pass, `dotnet build CodeSwitchX.slnx` is green.

### Task 6: what review round 2 found

Depends on task 5.

- `GitHubMerger.cs`: D10 and its three smaller points. `App.xaml`: the mark's `VerticalAlignment`.
- `GitHubMergerTests.cs`: the read's arguments are the new ones; a draft that is `MERGED` at another head runs the read and the merge only, and a merge
  answering "was already merged" comes to `new MergeOutcome(true, AlreadyMerged: true)`; a `CLOSED` one likewise goes to the merge without `pr ready`; an
  `OPEN` one at the same head runs read, ready, merge; a draft without a `headSha` is read too, and an open one is marked ready and merged; `pr ready`
  saying `is closed` followed by a merge refused as a draft gives the ready step's reason and `Draft` true; `pr ready` failing with GitHub's server error
  gives the text above with no time and no id, and one run after the read.
- `GitHubListViewModelTests.Merge.cs`: Merge and pull on a draft row that was merged elsewhere at another head (the fake's `ViewAnswer` says `MERGED` and a
  new head, the merge says "was already merged"): the line starts "#9 was merged already", the pull runs, no `pr ready` ran.
- The tests that pinned D9's read (arguments, "no read without a head") follow D10.

Check: the three test classes pass, `dotnet build CodeSwitchX.slnx` is green, then the whole suite.

## Out of scope

Everything in D7. The on-screen check of the mark and of a real draft's merge is done by the session that wrote this plan, after the report.
