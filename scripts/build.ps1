<#
.SYNOPSIS
    Builds CodeSwitchX in Release and installs it as the next stable version.

.DESCRIPTION
    Bumps the version, publishes the app (with relay\csx-hook.exe and
    chathost\CodeSwitchX.ChatHost.exe beside it) into a folder named after it under E:\StableVersion (CodeSwitchX-0.1.0.3), points E:\StableVersion\CodeSwitchX at it - the
    fixed path the Start Menu entry and any taskbar pin open - and then commits the bump and pushes
    main. Older versions stay beside the new one; delete them by hand when you like.

    A running stable CodeSwitchX is closed once the new version is published, the way its own window
    closes, so it hands its hosted VS Code windows back to the desktop. CodeSwitchX runs one instance
    per user, so the old one would otherwise keep answering every start. If it was running, the new
    version is started straight away. A build that fails leaves the running one alone.

    That only happens from a clean main that is level with origin. On any other branch the script
    stops before building anything; give it -InstallDir for a build that goes somewhere else.

    E:\StableVersion is the default. A PC without that drive names another folder in the user environment
    variable STABLE_VERSION_ROOT, which CodeSwitchX sets under Settings > Yard.

.PARAMETER Part
    Which part of the version to increase: major, minor, patch or build. Defaults to build, the
    everyday "another build of the same release" case: 0.1.0 -> 0.1.0.1 -> 0.1.0.2. A release
    bump zeroes everything to its right and drops the fourth part: 0.1.0.2 -Part minor -> 0.2.0.

.PARAMETER NoBump
    Build the latest main under the version it has: no new version, no commit, no push. Every check
    stays. When that version is installed already, the build goes into the next free folder beside it
    (CodeSwitchX-0.1.0.3-2) and becomes the current one. The Yard's Build button uses this unless its
    box is ticked.

.PARAMETER InstallRoot
    Where the versioned folders and the current link go. Defaults to the folder STABLE_VERSION_ROOT
    names, else E:\StableVersion. stop.ps1 takes the same switch.

.PARAMETER InstallDir
    A folder of your own for the build instead of a versioned one. Nothing is bumped, committed
    or pushed, no Start Menu shortcut is written, and any branch is fine - this is the way to try a
    feature branch's build. The build is stamped <current version>-oneoff.g<commit> so it cannot be
    mistaken for a stable one. Must be outside the repo and outside the stable root, and must be
    empty or a folder a one-off build was published into before - a folder holding anything else
    is refused untouched.

.PARAMETER Clean
    With -InstallDir: wipe that folder before publishing. Only ever a folder carrying our install
    marker. A versioned folder always starts empty, so the switch has nothing to do there.

.PARAMETER NoShortcut
    Leave the Start Menu shortcut as it is. A one-off -InstallDir build never writes it.

.EXAMPLE
    .\scripts\build.cmd
    The next stable version: bump, publish, commit, push.

.EXAMPLE
    .\scripts\build.cmd -NoBump
    The latest main as a stable build under the version it has; nothing is committed or pushed.

.EXAMPLE
    .\scripts\build.cmd -Part minor
    0.1.0.4 -> 0.2.0, for an actual release rather than another build of one.

.EXAMPLE
    .\scripts\build.cmd -InstallDir C:\Builds\CodeSwitchX-test
    Try this branch's build without touching the stable versions, the Start Menu or the repo.
#>
[CmdletBinding()]
param(
    [ValidateSet('major', 'minor', 'patch', 'build')]
    [string]$Part = 'build',
    [switch]$NoBump,
    [string]$InstallRoot,
    [string]$InstallDir,
    [switch]$Clean,
    [switch]$NoShortcut
)

. (Join-Path $PSScriptRoot '_common.ps1')

# Whether a folder was given is asked of the call, not of the value: an empty variable after -InstallDir looks like no
# -InstallDir at all, and made the real stable build where a test build was wanted (#477). PowerShell has
# $PSBoundParameters for this, which inside a function would be the function's own.
foreach ($name in 'InstallDir', 'InstallRoot') {
    if ($PSBoundParameters.ContainsKey($name) -and -not "$($PSBoundParameters[$name])".Trim()) {
        Fail "-$name is empty." @("Give it a folder, or leave it out. Nothing was built.")
    }
    # Through build.cmd, a backslash before the closing quote makes the quote part of the path, and every switch behind it too.
    if ("$($PSBoundParameters[$name])".Contains('"')) {
        Fail "-$name holds a quote: $($PSBoundParameters[$name])" @("Leave out the backslash at the end of the folder. Nothing was built.")
    }
}
Assert-StableRootSetting
if (-not $InstallRoot) { $InstallRoot = $DefaultInstallRoot }
$InstallRoot = Resolve-FullPath $InstallRoot

# Two ways in: no -InstallDir means the next stable version, with everything that entails; an
# -InstallDir is a one-off build that leaves the repo and the Start Menu alone.
$stable = -not $PSBoundParameters.ContainsKey('InstallDir')
if (-not $stable) { $InstallDir = Resolve-FullPath $InstallDir }
if ($NoBump -and $PSBoundParameters.ContainsKey('Part')) {
    Fail "-NoBump and -Part do not go together." @(
        "-Part says which part of the version to raise, -NoBump leaves the version as it is. Give one of them. Nothing was built."
    )
}
# Only a stable build raises the version, and only without -NoBump.
$bump = $stable -and -not $NoBump
# The switches this build was given, for the messages that ask to run it again (_common.ps1).
if (-not $stable) { $script:RunAgain += " -InstallDir $(Format-PathArgument $InstallDir)" }
if ($NoBump) { $script:RunAgain += ' -NoBump' }
if ($PSBoundParameters.ContainsKey('Part')) { $script:RunAgain += " -Part $Part" }
if ($PSBoundParameters.ContainsKey('InstallRoot')) { $script:RunAgain += " -InstallRoot $(Format-PathArgument $InstallRoot)" }
if ($Clean) { $script:RunAgain += ' -Clean' }
if ($NoShortcut) { $script:RunAgain += ' -NoShortcut' }

Write-Host ""
Write-Host "  CodeSwitchX - Release build" -ForegroundColor White
if ($bump)       { Write-Note "root     $InstallRoot  (next stable version)" }
elseif ($stable) { Write-Note "root     $InstallRoot  (stable build, no version bump)" }
else         { Write-Note "install  $InstallDir  (one-off build, no version bump)" }

# --- preflight ---------------------------------------------------------------------------
Write-Step "Checking prerequisites"

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    Fail "The .NET SDK is not on your PATH." @("Install the SDK global.json asks for from https://dotnet.microsoft.com/download")
}
$sdk = Invoke-Dotnet @('--version')
if ($LASTEXITCODE -ne 0) {
    # dotnet.exe is there, but none of its SDKs is one that global.json takes. It lists the ones it has.
    $sdk | Out-Host
    $wanted = (Get-Content -LiteralPath (Join-Path $RepoRoot 'global.json') -Raw | ConvertFrom-Json).sdk.version
    Fail "The .NET SDK this repo asks for ($wanted, see global.json) is not installed." @(
        "Install it from https://dotnet.microsoft.com/download, open a new terminal, then run the build again:  $RunAgain"
    )
}
Write-Ok ".NET SDK $sdk"

if (-not (Test-Path -LiteralPath $UiProject)) {
    Fail "Cannot find $UiProject." @("Run this script from a clone of the CodeSwitchX repo.")
}

$current = Get-PropsVersion
$version = ''
if ($stable) {
    # Branch, clean tree and origin are checked before a single file is built, so a wrong branch
    # costs seconds, not a publish.
    Assert-ReleaseReady
    $checkedOut = Get-CheckedOut
    Assert-InstallRootUsable $InstallRoot
    if ($bump) {
        $version = Get-NextVersion -Current $current -Part $Part
        $InstallDir = Get-VersionedInstallDir -InstallRoot $InstallRoot -Version $version
        Assert-StableTargetFree -InstallDir $InstallDir -Version $version -Current $current
        Write-Ok "version $current -> $version"
        Write-Note "install  $InstallDir"
        Write-Note "Directory.Build.props is bumped, committed and pushed only if the publish succeeds"
    }
    else {
        $version = $current
        $InstallDir = Get-FreeVersionedInstallDir -InstallRoot $InstallRoot -Version $version
        Write-Ok "version $version, as it is"
        Write-Note "install  $InstallDir"
        Write-Note "nothing is committed or pushed"
    }
    if ($Clean) { Write-Warn "-Clean has nothing to do here: a versioned folder always starts empty" }
}
else {
    $top = [System.IO.Path]::GetPathRoot($InstallDir)
    if (-not (Test-Path -LiteralPath $top)) {
        Fail "This PC cannot open $top, so nothing can be built into $InstallDir." @(
            "Give the test build a folder on a drive that is there, for example:",
            "  .\scripts\build.cmd -InstallDir $(Format-PathArgument $OneOffExample)"
        )
    }
    # FileVersion stays numeric, as Windows requires; only the product version carries the stamp.
    $version = Get-OneOffVersion -Current $current -Commit (Get-HeadCommit)
    Write-Ok "version $version"
    if ($NoShortcut) { Write-Note "-NoShortcut is implied: a one-off build never writes the Start Menu shortcut" }
    if ($NoBump) { Write-Note "-NoBump is implied: a one-off build never raises the version" }
}

# An install folder inside the repo gets swept up by the next build, and each build then copies the
# previous build's output into itself.
if (Test-PathUnder $InstallDir $RepoRoot) {
    Fail "-InstallDir must be outside the repo ($RepoRoot)." @(
        "Publishing into the repo makes every later build copy the last build into itself.",
        "Leave -InstallDir unset to build the next stable version under $InstallRoot."
    )
}

# The stable root is for versioned builds from main only. A hand-picked folder in there would be
# a "stable version" that skipped every check above - and -InstallRoot must not be a way round
# that, so the default root is checked as well as the one given.
# That holds for the root this PC uses, and for the built-in one, where older versions may still be.
$inRoot = if (-not $stable) { $InstallRoot, $DefaultInstallRoot, $BuiltInInstallRoot | Where-Object { Test-PathUnder $InstallDir $_ -OrEqual } | Select-Object -First 1 }
if ($inRoot) {
    Fail "-InstallDir must be outside the stable root ($inRoot)." @(
        "That folder holds the stable versions, which only build.ps1 without -InstallDir makes, from main.",
        "Put a one-off build somewhere else, for example:",
        "  .\scripts\build.cmd -InstallDir $(Format-PathArgument $OneOffExample)"
    )
}

# The install root is shared with other releases (E:\StableVersion holds RawCutX, ContentAutomatorX
# and friends). A fresh versioned build deletes its folder first, so we only ever work in a folder
# that is empty or already carries our install marker - and a one-off only in a one-off's folder,
# a second line behind the path check above.
if ((Test-DirectoryHasContent $InstallDir) -and -not (Test-OurInstall $InstallDir -OneOff:(-not $stable))) {
    $what = if ($stable) { 'a CodeSwitchX install' } else { 'a one-off CodeSwitchX build' }
    Fail "$InstallDir already holds files that are not $what." @(
        "Not one of them was touched.",
        "Move that folder out of the way (delete it by hand if it is an old test build), or give the build a folder of its own:",
        "  .\scripts\build.cmd -InstallDir $(Format-PathArgument $OneOffExample)"
    )
}

# Where each running CodeSwitchX really runs from, asked before anything is closed or moved. Windows
# reports the path the process was started through, and for a start from the Start Menu that is the
# current link - which may be gone, or point at the new build, by the time a restart is needed. The
# version folder behind it is never deleted, so its path always starts the version that was closed.
function Get-RestartPath {
    param([object[]]$Running)
    return @($Running | ForEach-Object { Resolve-RealPath $_.ExecutablePath } | Select-Object -Unique)
}

# Starts each closed CodeSwitchX again and says, one line per exe, how that went.
function Restart-ClosedApp {
    param([string[]]$ExePaths)
    $lines = @()
    foreach ($exe in $ExePaths) {
        try { Start-App $exe | Out-Null; $lines += "The CodeSwitchX that was closed for this build was started again from $exe." }
        catch { $lines += "The CodeSwitchX that was closed for this build could not be started again - start it by hand: $exe" }
    }
    return $lines
}

# Closes each process this build replaces; a failure stops the script with what to do about it. On
# success the caller starts the new build again, so nobody is left without CodeSwitchX. One that will
# not close after others did must not leave those closed: they are started again first.
function Close-RunningApp {
    param([object[]]$Running, [string[]]$ExtraHints = @())
    if ($Running.Count -eq 0) { return }
    Write-Step "Closing the running CodeSwitchX"
    $closed = @()
    foreach ($proc in $Running) {
        $restartPath = Resolve-RealPath $proc.ExecutablePath
        $result = Stop-AppProcess $proc
        if ($result -eq 'closed') {
            Write-Ok "closed PID $($proc.ProcessId) ($($proc.ExecutablePath))"
            if ($closed -notcontains $restartPath) { $closed += $restartPath }
        }
        else { Fail "PID $($proc.ProcessId) did not close." (@(Get-StopFailureHints $result) + @(Restart-ClosedApp $closed) + $ExtraHints) }
    }
}

# --- close a one-off build's running app ---------------------------------------------------
# A one-off build overwrites its folder in place, so whatever runs from there has to go before the
# clean and the publish can touch its files. A stable build publishes into a new folder nothing has
# locked, and closes the running version only once the new one is ready (below).
$running = @()
$buildFailedHints = @("Scroll up for the first error - warnings count as errors here (Directory.Build.props).")
if ($stable) { $buildFailedHints += "Directory.Build.props is untouched, still $current." }
# What a stop after the publish says about the version: only a build that raises it leaves something to do by hand.
$notBumped = if ($bump) { ", and the version is not bumped" } else { "" }
$installedHint = if ($bump) {
    "$version is installed and current, but the version is not bumped: set <Version> to $version in Directory.Build.props, commit that and push $ReleaseBranch."
}
else { "$version is installed and current, in $InstallDir." }
if (-not $stable) {
    $running = @(Get-AppProcess $InstallDir)
    Close-RunningApp $running
    if ($running.Count -gt 0) { $buildFailedHints += "The CodeSwitchX that ran from $InstallDir was closed for this build; its files may now be half replaced." }
}

# --- clean -------------------------------------------------------------------------------
# A versioned folder always starts empty. It can only exist from an earlier run of this exact
# version that failed after claiming it - the number was not written back, so it comes round again.
if ($stable) {
    try { Remove-DeadCurrentLink $InstallDir }
    catch {
        Fail "Could not remove the link $(Get-CurrentLinkPath $InstallRoot), which points at a version that is gone - $($_.Exception.Message)" @(
            "Delete that link by hand (the link only), then run the build again:  $RunAgain"
        )
    }
}
if (($stable -or $Clean) -and (Test-DirectoryHasContent $InstallDir)) {
    Write-Step "Cleaning $InstallDir"

    # Belt and braces: the guard above already rejected a folder that is not ours, but this is
    # the only recursive delete in the scripts, so it checks for itself too.
    if (-not (Test-OurInstall $InstallDir -OneOff:(-not $stable))) {
        Fail "Refusing to clean $InstallDir - it carries no CodeSwitchX install marker." @(
            "Only a folder this script published into is ever deleted."
        )
    }

    try { Remove-InstallFolder $InstallDir }
    catch {
        Fail "Could not clean $InstallDir - $($_.Exception.Message)" @(
            "Something is probably still holding a file there. Close it, then run the build again:  $RunAgain"
        )
    }
    Write-Ok "removed"
}

# --- claim the folder ----------------------------------------------------------------------
# Before the publish, not after. A publish interrupted part-way (Ctrl+C, a warning-as-error, a
# virus scanner holding a file) would otherwise leave a folder full of files and no marker, which
# every later run refuses to publish into *and* refuses to clean. The checks above established
# the folder is empty or ours, so claiming it here is safe. The marker says "complete": false until
# a one-off's publish has succeeded or a stable build has been made current. A complete stable
# folder is never cleaned again (Assert-StableTargetFree), so "complete" must not be said of a
# build that never became current - the next run has to be able to rebuild that one.
Write-InstallMarker -InstallDir $InstallDir -Version $version

# --- publish -----------------------------------------------------------------------------
# The array is built explicitly, because PowerShell unwraps a one-element array that comes from an `if`.
$versionArgs = @("-p:Version=$version")

Write-Step "Publishing Release build"
Write-Note "warnings are errors in this repo, so a warning will stop the build"

# Framework-dependent, like the relay it carries: CodeSwitchX.UI.csproj refuses a self-contained publish.
Invoke-Dotnet (@('publish', $UiProject, '--configuration', 'Release', '--output', $InstallDir, '--nologo') + $versionArgs)
if ($LASTEXITCODE -ne 0) {
    Fail "The build failed (exit code $LASTEXITCODE)." $buildFailedHints
}

foreach ($required in @($AppExeName, $RelayRelativePath, $ChatHostRelativePath)) {
    if (-not (Test-Path -LiteralPath (Join-Path $InstallDir $required))) {
        Fail "The build reported success but $required is missing from $InstallDir." $buildFailedHints
    }
}
if (-not $stable) { Write-InstallMarker -InstallDir $InstallDir -Version $version -Complete }
Write-Ok "published to $InstallDir"

# --- make it the current version ------------------------------------------------------------
# The fixed path E:\StableVersion\CodeSwitchX is what the Start Menu entry and any taskbar pin open.
# Pointing it at the new folder is what makes this build "current" without every pin on the machine
# having to change. The running version is closed first: it may have been started through that very
# path, and it is only closed now that there is a complete build to start in its place.
$shortcutDir = $InstallDir
if ($stable) {
    # A commit made meanwhile would be pushed along with the version, unseen, and after a switch of branch the version
    # would be committed there. The build may hold the other code too. A new branch at the same commit matters to a bump only.
    $now = Get-CheckedOut
    if ($now.Commit -ne $checkedOut.Commit -or ($bump -and $now.Branch -ne $checkedOut.Branch)) {
        Fail "The repo changed while the build ran: it was on $($checkedOut.Branch) at $($checkedOut.Commit), now it is on $($now.Branch) at $($now.Commit)." @(
            "This build committed and pushed nothing, and the version that was current still is.",
            "Build again when the repo is back on ${ReleaseBranch} and nobody works in it:  $RunAgain"
        )
    }
    $running = @(Get-AppProcess -AnyVersion -InstallRoot $InstallRoot)
    $restartPaths = Get-RestartPath $running
    Close-RunningApp $running @(
        "$version is published in $InstallDir but not made current$notBumped.",
        "Once it is closed, run the build again; it rebuilds ${version}:  $RunAgain"
    )
    $others = @(Get-OtherAppProcess -InstallRoot $InstallRoot)
    foreach ($other in $others) {
        Write-Warn "another CodeSwitchX runs from $($other.ExecutablePath) (PID $($other.ProcessId)) - left alone"
        Write-Note "while it runs, starting the new version only brings that one forward"
    }

    # From here on the old version is closed. A step that throws - a junction that cannot be made,
    # a scanner holding the marker, the shortcut's COM call - must not leave nobody running, so the
    # closed one is started again before the script stops.
    try {
        Write-Step "Making $version the current version"
        if (Set-CurrentLink -InstallRoot $InstallRoot -Target $InstallDir) {
            $shortcutDir = Get-CurrentLinkPath $InstallRoot
            Write-Ok "$shortcutDir -> $InstallDir"
        }
        else {
            Write-Warn "no current link; the shortcut will point at $InstallDir directly, and a taskbar pin made earlier still opens the old build"
        }
        # Only now, with the old version closed and the folder current. Had either step failed,
        # the folder stays incomplete and the next run rebuilds it.
        Write-InstallMarker -InstallDir $InstallDir -Version $version -Complete

        if ($NoShortcut) {
            Write-Ok "Start Menu shortcut left as it is, as asked"
            if ($shortcutDir -eq $InstallDir) {
                Write-Warn "the existing Start Menu shortcut still opens the previous build"
            }
        }
        else {
            $linkPath = Write-StartMenuShortcut $shortcutDir
            Write-Ok "Start Menu shortcut at $linkPath"
            Write-Note "right-click it in the Start Menu and choose 'Pin to taskbar'"
        }
    }
    catch {
        $problem = $_.Exception.Message
        $hints = @(Restart-ClosedApp $restartPaths)
        if (Test-StableInstalled $InstallDir) { $hints += $installedHint }
        else { $hints += "$version is published in $InstallDir but not made current$notBumped. Run the build again; it rebuilds ${version}:  $RunAgain" }
        Fail "Could not make $version the current version - $problem" $hints
    }
}

# --- start it again ---------------------------------------------------------------------------
# Only when this script closed it, and before the version is recorded, so a rejected push cannot
# leave anyone without CodeSwitchX.
$exePath = Join-Path $shortcutDir $AppExeName
if ($running.Count -gt 0) {
    Write-Step "Starting CodeSwitchX $version"
    try { $started = Start-App $exePath }
    catch {
        # A new exe that will not start - a virus scanner holding it - must not leave nobody running
        # either. A stable build still has the closed version's folder; a one-off overwrote it.
        $problem = $_.Exception.Message
        $hints = @()
        if ($stable) {
            $hints += @(Restart-ClosedApp $restartPaths)
            $hints += $installedHint
        }
        else { $hints += "The build itself is in place. Start it by hand: $exePath" }
        Fail "CodeSwitchX $version did not start - $problem" $hints
    }
    Write-Ok "started PID $($started.Id)"
}

# --- record the version -------------------------------------------------------------------
if ($bump) {
    Write-Step "Recording version $version"
    Set-PropsVersion $version
    Write-Ok "Directory.Build.props bumped to $version"
    Push-VersionBump $version
    Write-Ok "committed and pushed to origin/$ReleaseBranch"
}

# --- done ----------------------------------------------------------------------------------
Write-Host ""
if ($stable) { Write-Host "  Build complete - CodeSwitchX $version" -ForegroundColor Green }
else         { Write-Host "  Build complete." -ForegroundColor Green }
if ($running.Count -eq 0) {
    if ($stable -and -not $NoShortcut) { Write-Host "  Start it from the Start Menu (CodeSwitchX), or: " -NoNewline }
    else                               { Write-Host "  Start it: " -NoNewline }
    Write-Host $exePath -ForegroundColor White
}
# Said once more where it is read: after the stable folder was changed, this is the version from the old one, and the
# Start Menu entry would seem to open the new build and only bring that one forward.
if ($stable) {
    foreach ($other in $others) {
        Write-Warn "CodeSwitchX still runs from $($other.ExecutablePath) - close that one first, or the new version does not start"
    }
}
Write-Note "if Settings then reports the Claude Code hooks as outdated, install them again there"
if ($bump) {
    Write-Note "tag it if this is a release you want on GitHub:  git tag v$version; git push origin v$version"
}
Write-Host ""
