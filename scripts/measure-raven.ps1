<#
.SYNOPSIS
    Measures what a real brain does with Raven's prompts, and prints a score (#502).

.DESCRIPTION
    Plays made-up cases (tests\CodeSwitchX.UI.Tests\Raven\Measure\MeasureCases*.cs): for each, a real
    headless Claude Code is started as the app starts Raven's brain, with the prompts the code has now,
    and asked what the app would ask it, over a made-up Yard behind the app's own tools. What it calls
    and says is checked. Every turn is one of your plan, and the first line says how many there are.

    Each run is written to artifacts\raven-measure\<time>-<label>.json as it ends, with every text, call and
    check. To compare two states of the prompts, run it on both and give the second run the file of the
    first with -Compare.

    A run that is broken off or killed writes no result. One that is killed also leaves folders behind that
    are named csx-measure-..., in the temp folder and among Claude Code's conversations: a run that starts
    more than 6 hours after they were made deletes them, and names those it cannot.

    Nothing of the CodeSwitchX you use is read or changed. The exit code is 0 when the cases were played,
    whatever the score, and another when the run could not be made, was not whole or no case could be judged.

    A brain tells chats something by their names, and Claude Code sends that to whatever session has the
    name. So no case is played while a Claude Code session on this machine is called as a made-up chat is
    (or nearly so), and a run that such a session comes into is ended. What this cannot see: a cloud or
    Remote Control session of your account, which Claude Code finds by its title too, and a session on this
    machine that has no name yet, which Claude Code finds by the name of its folder. One called like a chat
    of the cases ("Docs pass", "Link check", "Render" ...) could get a line such as "Publish the pages.".

.PARAMETER Cases
    Which cases, by wildcards on their names, several with commas between: "a01*,c*". All by default.

.PARAMETER Runs
    How often each case is played. It passes when more than half of its runs do.

.PARAMETER Parallel
    How many are played at a time.

.PARAMETER Model
    A model id for all of Raven's brains. By default the ones the app starts with.

.PARAMETER Effort
    low, medium, high, xhigh or max. By default the app's.

.PARAMETER Label
    What the run is called, in the name of its file.

.PARAMETER Compare
    The result file of an earlier run.

.PARAMETER NoBuild
    Play what was built last.

.EXAMPLE
    .\scripts\measure-raven.ps1 -Runs 2 -Label baseline
    Every case twice, with the prompts as they are.

.EXAMPLE
    .\scripts\measure-raven.ps1 -Cases "b*,f03*" -Compare artifacts\raven-measure\20261223-090507-baseline.json
    Some cases, beside what an earlier run made of them.
#>
[CmdletBinding()]
param(
    [string[]]$Cases = '*',
    [int]$Runs = 1,
    [int]$Parallel = 4,
    [string]$Model,
    [string]$Effort,
    [string]$Label,
    [string]$Compare,
    [switch]$NoBuild
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$tests = Join-Path $repo 'tests\CodeSwitchX.UI.Tests'

if (-not $NoBuild) {
    dotnet build $tests -nodeReuse:false
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}

# A test takes no arguments: the run reads these (MeasureOptions.cs). Every one is set each time, as it stays in this
# window afterwards, and a parameter left out would be the one of the run before.
$env:RAVEN_MEASURE_CASES = $Cases -join ','
$env:RAVEN_MEASURE_RUNS = $Runs
$env:RAVEN_MEASURE_PARALLEL = $Parallel
$env:RAVEN_MEASURE_MODEL = $Model
$env:RAVEN_MEASURE_EFFORT = $Effort
$env:RAVEN_MEASURE_LABEL = $Label
$env:RAVEN_MEASURE_COMPARE = if ($Compare) { $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Compare) }
$env:RAVEN_MEASURE_OUT = Join-Path $repo 'artifacts\raven-measure'

& (Join-Path $tests 'bin\Debug\net10.0-windows\CodeSwitchX.UI.Tests.exe') --explicit only --filter-class '*RavenMeasureRun' --show-live-output on
exit $LASTEXITCODE
