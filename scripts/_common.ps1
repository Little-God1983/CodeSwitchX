# Shared settings and helpers for the CodeSwitchX build/stop scripts.
# Dot-sourced by build.ps1 and stop.ps1 - not meant to be run on its own.

$ErrorActionPreference = 'Stop'

# PowerShell 7.4+ turns a non-zero native exit code into a thrown exception. We check
# $LASTEXITCODE ourselves so the failure prints as a readable message, not a stack trace.
if (Test-Path Variable:\PSNativeCommandUseErrorActionPreference) {
    $PSNativeCommandUseErrorActionPreference = $false
}

$script:RepoRoot  = Split-Path -Parent $PSScriptRoot
$script:UiProject = Join-Path $RepoRoot 'src\CodeSwitchX.UI\CodeSwitchX.UI.csproj'

# Every stable build gets a folder of its own under this root, named after the app and the version it
# was built at: E:\StableVersion\CodeSwitchX-0.1.0.3. Older versions stay beside it. The version is the
# <Version> element in Directory.Build.props - the one place it lives - and build.ps1 moves it on,
# commits that one file and pushes main, so the number in the repo always names a build that exists on
# disk. E:\StableVersion\CodeSwitchX is a junction to the newest one.
#
# The app keeps its data in %LOCALAPPDATA%\CodeSwitchX whichever folder it runs from, so a stable build
# and a Debug build share one database without any link, and an install folder holds program files only.
$script:AppName            = 'CodeSwitchX'
$script:DefaultInstallRoot = 'E:\StableVersion'
# The user environment variable that names another stable root on this PC, for all the apps' scripts at once (#478).
# CodeSwitchX sets it in Settings > Yard, and its Yard reads this line and the one above as plain text.
$script:InstallRootVariable = 'STABLE_VERSION_ROOT'
$script:ReleaseBranch      = 'main'
$script:PropsPath          = Join-Path $RepoRoot 'Directory.Build.props'
$script:AppExeName         = 'CodeSwitchX.exe'
$script:RelayRelativePath  = 'relay\csx-hook.exe'
$script:ChatHostRelativePath = 'chathost\CodeSwitchX.ChatHost.exe'
$script:ShortcutName       = 'CodeSwitchX.lnk'

# build.ps1 drops this in the install folder. Nothing is ever deleted from a folder that does
# not carry it, so a mistyped -InstallDir cannot take out a neighbouring release.
$script:InstallMarkerName = 'codeswitchx-install.json'

# How to run this same build again, said in full wherever a message asks for that. build.ps1 adds the switches it was
# given: without -NoBump, the next run would raise the version and push it. build.cmd is named, not build.ps1: a new PC
# with nothing but Windows PowerShell refuses to run a .ps1 that is typed in, and build.cmd gets past that.
$script:RunAgain = '.\scripts\build.cmd'
# A folder for a test build, as the messages suggest one. On the Windows drive, which every PC has.
$script:OneOffExample = "$env:SystemDrive\Builds\$AppName-test"
# The same for the stable root: a fixed D:\ could be the very drive that is missing.
$script:RootExample = "$env:SystemDrive\StableVersion"

function Write-Step { param([string]$Message) Write-Host ""; Write-Host "==> $Message" -ForegroundColor Cyan }
function Write-Note { param([string]$Message) Write-Host "    $Message" -ForegroundColor DarkGray }
function Write-Ok   { param([string]$Message) Write-Host "    [ok] $Message" -ForegroundColor Green }
function Write-Warn { param([string]$Message) Write-Host "    [!]  $Message" -ForegroundColor Yellow }

function Fail {
    param([string]$Message, [string[]]$Hints)
    Write-Host ""
    Write-Host "    [x] $Message" -ForegroundColor Red
    foreach ($hint in $Hints) { Write-Host "        $hint" -ForegroundColor Yellow }
    Write-Host ""
    exit 1
}

# The stable root of this PC: what the user environment variable says, else the default. Only the saved value counts,
# never this process's copy of it: a terminal or an app that was open before the variable changed, or was taken away,
# still hands its old copy down, and the build would go to another folder than the one the Yard looks in.
function Get-StableRoot {
    param([string]$Variable, [string]$Default)
    $saved = "$([Environment]::GetEnvironmentVariable($Variable, 'User'))".Trim()
    if ($saved) { return $saved }
    return $Default
}
# The root without the variable is kept: builds made before it was set are still there, so it stays closed to one-off builds.
$script:BuiltInInstallRoot = $DefaultInstallRoot
$script:DefaultInstallRoot = Get-StableRoot $InstallRootVariable $DefaultInstallRoot

# A variable that names no full path would mean another folder for every folder the script is run from. Asked by
# build.ps1 and stop.ps1, not while this file loads: an exit in a dot-sourced file need not end the script.
function Assert-StableRootSetting {
    if ($DefaultInstallRoot -match '^([A-Za-z]:[\\/]|[\\/]{2})') { return }
    Fail "The environment variable $InstallRootVariable says '$DefaultInstallRoot', which is not a full path." @(
        "Set it to a folder such as ${RootExample}: in CodeSwitchX under Settings > Yard, or with",
        "  [Environment]::SetEnvironmentVariable('$InstallRootVariable', '$RootExample', 'User')"
    )
}

# Before anything is built: the root has to be there, outside the repo, and on a drive that can hold the current link.
# A network share and an exFAT drive cannot hold a junction, and without this every build would publish, close the
# running app and only then fail. So one is made and taken away again.
function Assert-InstallRootUsable {
    param([string]$InstallRoot)
    $hints = @(
        "Choose another folder for this PC: in CodeSwitchX under Settings > Yard, or with",
        "  [Environment]::SetEnvironmentVariable('$InstallRootVariable', '$RootExample', 'User')",
        "Nothing was built."
    )
    $top = [System.IO.Path]::GetPathRoot($InstallRoot)
    if (-not (Test-Path -LiteralPath $top)) {
        Fail "Stable builds go to $InstallRoot, and this PC cannot open $top." $hints
    }
    if (Test-PathUnder $InstallRoot $RepoRoot -OrEqual) {
        Fail "Stable builds go to $InstallRoot, which is inside the repo ($RepoRoot)." (
            @("Publishing into the repo makes every later build copy the last build into itself.") + $hints)
    }
    # Any app's version counts: every one of these build scripts has a marker that ends like this.
    for ($folder = $InstallRoot; $folder; $folder = [System.IO.Path]::GetDirectoryName($folder)) {
        $marker = Get-ChildItem -LiteralPath $folder -Filter '*-install.json' -File -ErrorAction SilentlyContinue |
            Where-Object { (Get-Content -LiteralPath $_.FullName -Raw -ErrorAction SilentlyContinue) -match '"installedAt"' }
        if ($marker) {
            Fail "Stable builds go to $InstallRoot, and $folder is an installed version itself." (
                @("Name the folder the versions are in, not one of them: deleting that version would delete every build in it.") + $hints)
        }
    }
    $current = Get-CurrentLinkPath $InstallRoot
    if ((Test-Path -LiteralPath $current) -and -not (Get-DirectoryLinkTarget $current)) {
        Fail "Stable builds go to $InstallRoot, and $current is a folder of its own there, not the link to the newest version." (
            @("With a root such as D:\Repos it is a clone of this repo. The link could not be made, and the Yard would not see the build.") + $hints)
    }
    $probe = Join-Path $InstallRoot "$AppName-link-test-$PID"
    try {
        # Not New-Item: Windows PowerShell 5.1 refuses a drive root there, also one that exists.
        [System.IO.Directory]::CreateDirectory($InstallRoot) | Out-Null
        New-Item -ItemType Junction -Path $probe -Target $InstallRoot | Out-Null
    }
    catch {
        Fail "Stable builds go to $InstallRoot, and no folder link can be made there - $($_.Exception.Message)" (
            @("The Start Menu entry opens the newest version through such a link. A network share and an exFAT drive cannot hold one.") + $hints)
    }
    try { Remove-DirectoryLink $probe }
    catch {
        Fail "The trial link $probe could not be removed - $($_.Exception.Message)" @(
            "Delete that link by hand (the link only, it points at the folder it is in), then run the build again:  $RunAgain",
            "Nothing was built."
        )
    }
}

# A path as it is typed behind a switch. In double quotes, which PowerShell and a Command Prompt both take off; in single
# quotes only a path PowerShell would change inside double ones. Without a backslash at its end: on the way through
# build.cmd, \" would be a quote in the path.
function Format-PathArgument {
    param([string]$Path)
    if ($Path.Length -le 3) { return $Path }   # C:\ keeps its backslash: C: alone is the current folder there
    $Path = $Path.TrimEnd('\')
    if ($Path -match '[$`]') { return "'" + $Path.Replace("'", "''") + "'" }
    return '"' + $Path + '"'
}

# Absolute path, with no requirement that it already exists.
function Resolve-FullPath {
    param([string]$Path)
    return [System.IO.Path]::GetFullPath([System.IO.Path]::Combine((Get-Location).ProviderPath, $Path))
}

# The compiled helper behind Resolve-RealPath and Get-FolderId. A type added with Add-Type stays in
# the PowerShell window until it closes, so the name is this repo's own and carries a number: change
# the number whenever the C# changes, or a window that ran an older copy keeps using that one. The
# C# is kept to what Windows PowerShell 5.1 compiles.
function Get-PathInfoType {
    $name = 'CodeSwitchX.BuildScripts.PathInfoV3'
    if (-not ($name -as [type])) {
        Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace CodeSwitchX.BuildScripts
{
    public static class PathInfoV3
    {
        // Pack = 4: the FILETIMEs in BY_HANDLE_FILE_INFORMATION are two DWORDs, aligned on 4 bytes.
        // As 8-aligned longs every later field moved, the volume serial read as 0, and C:\ and E:\
        // got the same ID.
        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        private struct FileInformation
        {
            public uint Attributes;
            public long Created;
            public long Accessed;
            public long Written;
            public uint VolumeSerial;
            public uint SizeHigh;
            public uint SizeLow;
            public uint Links;
            public uint IndexHigh;
            public uint IndexLow;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint GetFinalPathNameByHandle(SafeFileHandle handle, StringBuilder path, uint length, uint flags);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out FileInformation information);

        // No access asked for, every kind of sharing allowed, and BACKUP_SEMANTICS so a folder opens.
        private static SafeFileHandle Open(string path)
        {
            return CreateFile(path, 0, 7, IntPtr.Zero, 3, 0x02000000, IntPtr.Zero);
        }

        public static string RealPath(string path)
        {
            using (SafeFileHandle handle = Open(path))
            {
                if (handle.IsInvalid) { return null; }
                StringBuilder buffer = new StringBuilder(4096);
                uint length = GetFinalPathNameByHandle(handle, buffer, (uint)buffer.Capacity, 0);
                if (length == 0 || length >= buffer.Capacity) { return null; }
                string real = buffer.ToString();
                if (real.StartsWith(@"\\?\UNC\", StringComparison.Ordinal)) { return @"\\" + real.Substring(8); }
                if (real.StartsWith(@"\\?\", StringComparison.Ordinal)) { return real.Substring(4); }
                return real;
            }
        }

        // Which file or folder it is, however the path is spelled: the serial number of the volume
        // and the number of the file on that volume.
        public static string Id(string path)
        {
            using (SafeFileHandle handle = Open(path))
            {
                if (handle.IsInvalid) { return null; }
                FileInformation information;
                if (!GetFileInformationByHandle(handle, out information)) { return null; }
                return information.VolumeSerial.ToString("x8") + ":" + information.IndexHigh.ToString("x8") + information.IndexLow.ToString("x8");
            }
        }
    }
}
'@
    }
    return ($name -as [type])
}

# The path with every alias taken out of it: an 8.3 name (E:\STABLE~1), a junction or symlink, a
# subst drive. Windows only resolves those for something that exists, so the nearest existing
# ancestor is asked and whatever is not there yet is put back on the end. Falls back to the plain
# full path when Windows cannot say.
function Resolve-RealPath {
    param([string]$Path)
    $full = Resolve-FullPath $Path
    $existing = $full
    $missing  = @()
    while ($existing -and -not (Test-Path -LiteralPath $existing)) {
        $missing  = @([System.IO.Path]::GetFileName($existing.TrimEnd('\'))) + $missing
        $existing = [System.IO.Path]::GetDirectoryName($existing.TrimEnd('\'))
    }
    if (-not $existing) { return $full }
    $real = (Get-PathInfoType)::RealPath($existing)
    if (-not $real) { return $full }
    foreach ($name in $missing) { $real = Join-Path $real $name }
    return $real
}

# Which file or folder a path leads to, as an ID that is the same through every spelling of it, or
# $null for something that does not exist. A real path cannot do this for a share that leads back
# to this PC: \\localhost\E$\StableVersion stays a share path, and only the ID says it is
# E:\StableVersion.
function Get-FolderId {
    param([string]$Path)
    return (Get-PathInfoType)::Id((Resolve-FullPath $Path))
}

# True when two paths lead to the same file or folder, whether or not it exists yet.
function Test-SamePath {
    param([string]$Path, [string]$Other)
    if ((Resolve-RealPath $Path).TrimEnd('\') -ieq (Resolve-RealPath $Other).TrimEnd('\')) { return $true }
    $id = Get-FolderId $Path
    return ($null -ne $id) -and ($id -eq (Get-FolderId $Other))
}

# Asks where the path really goes, not how it is spelled, so an alias of the parent is still under
# it, whether or not the folder itself exists yet. Two questions, because each sees what the other
# cannot: the real path takes out an 8.3 name (E:\STABLE~1), a junction and a subst drive; the ID
# of each folder above the path catches a share or a mapped drive that leads back to this PC.
function Test-PathUnder {
    param([string]$Path, [string]$Parent, [switch]$OrEqual)
    # Names of their own: PowerShell ignores case, so a local $parent would be the parameter $Parent,
    # and the ID below would be asked of the trimmed path. For a drive root that is "E:", which
    # Windows reads as the current folder on E:, not as E:\.
    $realPath   = (Resolve-RealPath $Path).TrimEnd('\')
    $realParent = (Resolve-RealPath $Parent).TrimEnd('\')
    if ($OrEqual -and $realPath.Equals($realParent, [StringComparison]::OrdinalIgnoreCase)) { return $true }
    if ($realPath.StartsWith($realParent + '\', [StringComparison]::OrdinalIgnoreCase)) { return $true }

    $parentId = Get-FolderId $Parent
    if (-not $parentId) { return $false }
    # Untrimmed for the same reason: a drive root stays E:\, never E:.
    $folder = Resolve-FullPath $Path
    if (-not $OrEqual) { $folder = [System.IO.Path]::GetDirectoryName($folder.TrimEnd('\')) }
    while ($folder) {
        if ((Get-FolderId $folder) -eq $parentId) { return $true }
        $folder = [System.IO.Path]::GetDirectoryName($folder.TrimEnd('\'))
    }
    return $false
}

# True for a path inside one of our versioned folders: directly under the root, named after the app with a dash, and with
# our marker in it. The marker is asked for because a worktree of this repo can have such a name too (D:\Repos\CodeSwitchX-478),
# and its Debug build is not ours to close. [System.IO.Path]::Combine here and wherever a root is joined: Join-Path fails on a
# drive this PC does not have, and stop.ps1 has to work there.
function Test-VersionedInstallPath {
    param([string]$Path, [string]$InstallRoot)
    $realRoot = (Resolve-RealPath $InstallRoot).TrimEnd('\') + '\'
    $realPath = Resolve-RealPath $Path
    if (-not $realPath.StartsWith($realRoot + "$AppName-", [StringComparison]::OrdinalIgnoreCase)) { return $false }
    return Test-OurInstall ($realRoot + $realPath.Substring($realRoot.Length).Split('\')[0])
}

# CodeSwitchX processes started from this install folder - the ones our scripts own. With -AnyVersion,
# every one started from a versioned folder under the root or through the current link, which is what
# build.ps1 and stop.ps1 mean by "the stable build" when no folder is named. A Debug build from the
# repo is never among them.
function Get-AppProcess {
    param([string]$InstallDir, [switch]$AnyVersion, [string]$InstallRoot = $DefaultInstallRoot)
    $all = @(Get-CimInstance Win32_Process -Filter "Name = '$AppExeName'" -ErrorAction SilentlyContinue |
        Where-Object { $_.ExecutablePath })
    # Windows reports the exe path the way the process was started - through an 8.3 name, a
    # junction, a subst drive - so real paths are compared, never the spelling.
    if ($AnyVersion) {
        # Exactly our folders, not a neighbour whose name happens to start the same way
        # (CodeSwitchX_old, CodeSwitchXBackup): the current link itself, or a versioned
        # folder, which always has a dash after the app name.
        $current   = Get-CurrentLinkPath $InstallRoot
        # A real folder of that name is not our link: with a root such as D:\Repos it is a clone of this
        # repo, and the Debug build running from it is not ours to close.
        $isLink    = (Get-DirectoryLinkTarget $current) -or -not (Test-Path -LiteralPath $current)
        return @($all | Where-Object {
            ($isLink -and (Test-PathUnder $_.ExecutablePath $current)) -or (Test-VersionedInstallPath $_.ExecutablePath $InstallRoot)
        })
    }
    $exePath = [System.IO.Path]::Combine((Resolve-FullPath $InstallDir), $AppExeName)
    return @($all | Where-Object { Test-SamePath $_.ExecutablePath $exePath })
}

# Every CodeSwitchX.exe that is not one of ours - a Debug build from the repo, as a rule. Reported, never stopped.
function Get-OtherAppProcess {
    param([string]$InstallRoot = $DefaultInstallRoot)
    $ours = @(Get-AppProcess -AnyVersion -InstallRoot $InstallRoot | ForEach-Object { $_.ProcessId })
    return @(Get-CimInstance Win32_Process -Filter "Name = '$AppExeName'" -ErrorAction SilentlyContinue |
        Where-Object { $ours -notcontains $_.ProcessId })
}

# Closes CodeSwitchX the way its own window does, never by force: on the way out it hands every hosted
# VS Code window back to the desktop, and a killed process would leave those windows cloaked until the
# next start sweeps them up. Accepts a Win32_Process (from Get-CimInstance). Returns 'closed', or why not:
# 'nowindow' when there is no main window to close (still starting, or a second start handing over to
# the first), 'timeout' when the window took the close but the process still runs - a modal dialog open,
# or a hang.
function Stop-AppProcess {
    param($Process, [int]$TimeoutSeconds = 20)
    $proc = Get-Process -Id $Process.ProcessId -ErrorAction SilentlyContinue
    if (-not $proc) { return 'closed' }
    # WM_CLOSE to the main window. CodeSwitchX never hides it, so an instance that has finished starting has one.
    if (-not $proc.CloseMainWindow()) {
        if ($proc.HasExited) { return 'closed' }
        return 'nowindow'
    }
    if ($proc.WaitForExit($TimeoutSeconds * 1000)) { return 'closed' }
    return 'timeout'
}

# What to tell the user when Stop-AppProcess did not close a process.
function Get-StopFailureHints {
    param([string]$Result)
    $killed = "It is not killed on purpose: a killed CodeSwitchX leaves its hosted VS Code windows hidden until its next start."
    if ($Result -eq 'nowindow') {
        return @("It has no window to close - it may still be starting. Wait a moment and run this again, or close it from its tray icon.", $killed)
    }
    return @("It did not close in time - a dialog may be open in it. Close CodeSwitchX by hand, then run this again.", $killed)
}

# Starts CodeSwitchX from the exe given and returns the process. Started through the shell, which
# hands the app none of this script's handles: with them it held the output pipe of a piped run open,
# and whoever read it waited until CodeSwitchX exited.
function Start-App {
    param([string]$ExePath)
    $startInfo = New-Object System.Diagnostics.ProcessStartInfo $ExePath
    $startInfo.WorkingDirectory = Split-Path -Parent $ExePath
    $startInfo.UseShellExecute  = $true
    return [System.Diagnostics.Process]::Start($startInfo)
}

# git with this script's error handling switched off for the call. Windows PowerShell 5.1, which the .cmd
# wrappers fall back to, turns a native command's stderr into an error record, and under
# $ErrorActionPreference = 'Stop' that ends the script with a stack trace. -Quiet drops stderr; without
# it the user sees git's own message. Check $LASTEXITCODE afterwards.
function Invoke-Git {
    param([string[]]$Arguments, [switch]$Quiet)
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        if ($Quiet) { & git -C $RepoRoot @Arguments 2>$null }
        else        { & git -C $RepoRoot @Arguments }
    }
    finally { $ErrorActionPreference = $previous }
}

# dotnet, run from the repo. It looks for global.json from the folder it is started in, not from the project's: a build
# started from elsewhere took the newest SDK on the PC instead of the one this repo names. Check $LASTEXITCODE afterwards.
function Invoke-Dotnet {
    param([string[]]$Arguments)
    $ErrorActionPreference = 'Continue'   # this function's own: Windows PowerShell makes an error of redirected stderr
    Push-Location -LiteralPath $RepoRoot
    try { & dotnet @Arguments }
    finally { Pop-Location }
}

# The branch and the commit the repo is on. Asked before and after the publish, which takes minutes: another window can
# commit or switch branch meanwhile. The full commit: git makes the short one longer when the repo grows.
function Get-CheckedOut {
    return [pscustomobject]@{
        Branch = "$(Invoke-Git @('rev-parse', '--abbrev-ref', 'HEAD') -Quiet)".Trim()
        Commit = "$(Invoke-Git @('rev-parse', 'HEAD') -Quiet)".Trim()
    }
}

# The short commit of HEAD, or '' when git is missing or this is no checkout.
function Get-HeadCommit {
    if (-not (Get-Command git -ErrorAction SilentlyContinue)) { return '' }
    $commit = "$(Invoke-Git @('rev-parse', '--short', 'HEAD') -Quiet)".Trim()
    if ($LASTEXITCODE -ne 0) { return '' }
    return $commit
}

# A Start Menu entry the user can pin to the taskbar with a right-click. Pinning itself
# cannot be scripted on Windows 11.
function Write-StartMenuShortcut {
    param([string]$InstallDir)
    $programs = [Environment]::GetFolderPath('Programs')
    $linkPath = Join-Path $programs $ShortcutName
    $shell    = New-Object -ComObject WScript.Shell
    $shortcut = $shell.CreateShortcut($linkPath)
    $shortcut.TargetPath       = Join-Path $InstallDir $AppExeName
    $shortcut.WorkingDirectory = $InstallDir
    $shortcut.IconLocation     = (Join-Path $InstallDir $AppExeName) + ',0'
    $shortcut.Description      = 'CodeSwitchX'
    $shortcut.Save()
    return $linkPath
}

# Deletes the link itself and never what it points at. Remove-Item -Recurse on a junction
# has historically walked into the target and deleted the real files.
function Remove-DirectoryLink {
    param([string]$Path)
    [System.IO.Directory]::Delete($Path, $false)
}

# Where a directory link points, or $null for a real folder or nothing at all.
function Get-DirectoryLinkTarget {
    param([string]$Path)
    $item = Get-Item -LiteralPath $Path -Force -ErrorAction SilentlyContinue
    if ($item -and $item.PSObject.Properties['Target'] -and @($item.Target)[0]) { return @($item.Target)[0] }
    return $null
}

# The parsed install marker of a folder, or $null when there is none, it cannot be read, or it is
# another app's.
function Read-InstallMarker {
    param([string]$InstallDir)
    $path = [System.IO.Path]::Combine($InstallDir, $InstallMarkerName)
    if (-not (Test-Path -LiteralPath $path)) { return $null }
    try { $marker = Get-Content -LiteralPath $path -Raw | ConvertFrom-Json }
    catch { return $null }
    if ($null -eq $marker -or $marker.app -ne $AppName) { return $null }
    return $marker
}

# True only for a folder a previous build.ps1 published into. Everything destructive in these
# scripts is gated on this, so a folder we did not create is never cleaned. With -OneOff, only a
# one-off build's folder - a second line behind the path check, since a stable release is never a
# one-off's folder.
function Test-OurInstall {
    param([string]$InstallDir, [switch]$OneOff)
    $marker = Read-InstallMarker $InstallDir
    if ($null -eq $marker) { return $false }
    return (-not $OneOff) -or ("$($marker.version)" -match '-oneoff\.')
}

# True for a finished build. A stable folder is marked complete only once it has been made current;
# a one-off folder once its publish succeeded. Only a real true counts: a hand-edited "false" is
# not finished.
function Test-InstallComplete {
    param([string]$InstallDir)
    $marker = Read-InstallMarker $InstallDir
    return ($null -ne $marker) -and ($marker.complete -eq $true)
}

# True when the current link beside this folder points at it - the folder the Start Menu opens.
function Test-InstallCurrent {
    param([string]$InstallDir)
    $target = Get-DirectoryLinkTarget (Get-CurrentLinkPath (Split-Path -Parent $InstallDir))
    if (-not $target) { return $false }
    return (Test-SamePath $target $InstallDir)
}

# True for a version that is installed: its program is there, and it was made current. The marker says so, or the
# link itself, for a run that died between moving the link and marking the folder. The program is asked for because the
# link outlives a folder deleted by hand: without it, a version that is gone was refused as "already published" (#477).
function Test-StableInstalled {
    param([string]$InstallDir)
    if (-not (Test-Path -LiteralPath ([System.IO.Path]::Combine($InstallDir, $AppExeName)) -PathType Leaf)) { return $false }
    return (Test-InstallComplete $InstallDir) -or (Test-InstallCurrent $InstallDir)
}

# Takes the current link away when it points at this folder and the version is not installed there any more. It opens
# nothing as it is, and left in place it would make a rebuild that stops half-way count as installed (#477).
function Remove-DeadCurrentLink {
    param([string]$InstallDir)
    if (-not (Test-InstallCurrent $InstallDir) -or (Test-StableInstalled $InstallDir)) { return }
    Remove-DirectoryLink (Get-CurrentLinkPath (Split-Path -Parent $InstallDir))
}

# The folder for a build under a version that may be installed already (-NoBump, #478): the version's own folder, else
# the first of <folder>-2, <folder>-3, ... that nothing is installed in, nobody runs from, and no one else's files are in.
# A folder an interrupted build left is free: build.ps1 cleans it.
function Get-FreeVersionedInstallDir {
    param([string]$InstallRoot, [string]$Version)
    $first = Get-VersionedInstallDir -InstallRoot $InstallRoot -Version $Version
    $dir = $first
    $number = 1
    while ((Test-StableInstalled $dir) -or
        ((Test-DirectoryHasContent $dir) -and -not (Test-OurInstall $dir)) -or
        (@(Get-AppProcess $dir).Count -gt 0)) {
        $number++
        $dir = "$first-$number"
    }
    return $dir
}

# A stable build never republishes over a version folder that was made current. The current link and
# the Start Menu shortcut move to the new folder before the bump is committed and pushed, so a bump
# that is then lost hands out the same number again - and its folder is the one the shortcut opens,
# with CodeSwitchX running from it. Cleaning it would delete every file the running app has not
# locked. A folder that never became current - an interrupted publish, a running CodeSwitchX that
# would not close - is not installed (Test-StableInstalled), so build.ps1 still cleans that one;
# unless somebody started CodeSwitchX from it by hand, in which case the clean would stop at the
# locked exe with half the folder gone.
function Assert-StableTargetFree {
    param([string]$InstallDir, [string]$Version, [string]$Current)
    if (Test-StableInstalled $InstallDir) {
        Fail "$Version is already published in $InstallDir." @(
            "A finished stable folder is never republished over - it may be the version running right now.",
            "Directory.Build.props still says $Current, so the bump of the run that built it never reached origin.",
            "Record it by hand - set <Version> to $Version in Directory.Build.props, commit that and push $ReleaseBranch",
            "(or open a PR for it, if $ReleaseBranch is protected) - then run the build again:  $RunAgain"
        )
    }
    $running = @(Get-AppProcess $InstallDir)
    if ($running.Count -gt 0) {
        Fail "CodeSwitchX is running from $InstallDir (PID $($running[0].ProcessId))." @(
            "That folder holds a build of $Version that was never made current, and this run would rebuild it.",
            "Close that CodeSwitchX, then run the build again:  $RunAgain"
        )
    }
}

# Deletes an install folder with its marker last. The marker is what lets a later run clean the
# folder, so a delete that stops half-way - a file still held open - must not have taken it first.
# The name is compared, not the full path: Get-ChildItem writes an 8.3 name out long, so a full
# path built from C:\Users\LITTLE~1\... never matches.
function Remove-InstallFolder {
    param([string]$InstallDir)
    Get-ChildItem -LiteralPath $InstallDir -Force |
        Where-Object { $_.Name -ine $InstallMarkerName } |
        Remove-Item -Recurse -Force
    Remove-Item -LiteralPath $InstallDir -Recurse -Force
}

function Write-InstallMarker {
    param([string]$InstallDir, [string]$Version = '', [switch]$Complete)
    New-Item -ItemType Directory -Path $InstallDir -Force | Out-Null
    [ordered]@{
        app         = $AppName
        version     = $Version
        complete    = [bool]$Complete
        installedAt = (Get-Date).ToString('yyyy-MM-dd HH:mm:ss')
        commit      = Get-HeadCommit
        note        = 'Written by scripts/build.ps1. Without this file the scripts refuse to clean this folder.'
    } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $InstallDir $InstallMarkerName) -Encoding UTF8
}

# Marks a version that is current as finished. The run that made it current may have died between moving the link and
# writing the marker. While the link points at it, that does not matter; once the link moves on, nothing else says that
# the version is installed, and a -NoBump build would take its folder for a half-built one and clean it.
function Complete-InstallMarker {
    param([string]$InstallDir)
    $marker = Read-InstallMarker $InstallDir
    if ($null -eq $marker -or $marker.complete -eq $true -or -not (Test-StableInstalled $InstallDir)) { return }
    $marker | Add-Member -NotePropertyName 'complete' -NotePropertyValue $true -Force
    $marker | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $InstallDir $InstallMarkerName) -Encoding UTF8
}

function Test-DirectoryHasContent {
    param([string]$Path)
    if (-not (Test-Path -LiteralPath $Path)) { return $false }
    return (@(Get-ChildItem -LiteralPath $Path -Force -ErrorAction SilentlyContinue).Count -gt 0)
}

# --- versioned stable builds ---------------------------------------------------------------

function Get-VersionedInstallDir {
    param([string]$InstallRoot, [string]$Version)
    return [System.IO.Path]::Combine($InstallRoot, "$AppName-$Version")
}

# The fixed path the Start Menu shortcut and any taskbar pin target: E:\StableVersion\CodeSwitchX, a
# junction build.ps1 points at the newest versioned folder, so a pin made months ago keeps opening the
# current build.
function Get-CurrentLinkPath {
    param([string]$InstallRoot = $DefaultInstallRoot)
    return [System.IO.Path]::Combine((Resolve-FullPath $InstallRoot), $AppName)
}

# Points the fixed path at the folder just published: creates the junction, or retargets the one an
# earlier build made. A real folder of that name is left alone and reported - the shortcut then has to
# point at the versioned folder directly. Returns $true when the link now points at the target.
function Set-CurrentLink {
    param([string]$InstallRoot, [string]$Target)
    $linkPath   = Get-CurrentLinkPath $InstallRoot
    $targetPath = (Resolve-FullPath $Target).TrimEnd('\')

    $existingTarget = $null
    if (Test-Path -LiteralPath $linkPath) {
        $existingTarget = Get-DirectoryLinkTarget $linkPath
        if (-not $existingTarget) {
            Write-Warn "$linkPath is a real folder, not a link to a version - left alone"
            return $false
        }
        if ((Resolve-FullPath $existingTarget).TrimEnd('\') -ieq $targetPath) { return $true }
        Complete-InstallMarker $existingTarget
        Remove-DirectoryLink $linkPath
    }

    # The old link is gone by now. When the new one cannot be made - a virus scanner, access denied -
    # the old one is put back, so the Start Menu entry and every taskbar pin still open the previous
    # version instead of nothing. It throws rather than Fail: build.ps1 calls this after closing the
    # running app, and only its catch starts that app again (Fail exits past every catch).
    try { New-Item -ItemType Junction -Path $linkPath -Target $targetPath | Out-Null }
    catch {
        $reason = $_.Exception.Message
        if (-not $existingTarget) {
            $state = "there was no current link before, and there is none now"
        }
        else {
            try {
                New-Item -ItemType Junction -Path $linkPath -Target $existingTarget | Out-Null
                $state = "$linkPath still opens the previous version"
            }
            catch {
                $state = "$linkPath is gone and could not be put back ($($_.Exception.Message)), so the Start Menu entry cannot start CodeSwitchX until a build succeeds"
            }
        }
        throw "$reason; $state. If something holds $linkPath or $targetPath (a virus scanner, an Explorer window inside one), close it"
    }
    return $true
}

# Directory.Build.props is hand-written XML with comments in it that an XML round-trip would
# reformat, so it is read and edited as one string and only the number is ever touched.
function Get-PropsVersion {
    if (-not (Test-Path -LiteralPath $PropsPath)) {
        Fail "Cannot find $PropsPath." @("The version lives in its <Version> element.")
    }
    $found = [regex]::Matches([IO.File]::ReadAllText($PropsPath), '<Version>([^<]+)</Version>')
    if ($found.Count -ne 1) {
        Fail "Expected exactly one <Version> element in Directory.Build.props, found $($found.Count)."
    }
    $current = $found[0].Groups[1].Value.Trim()
    if ($current -notmatch '^\d+\.\d+\.\d+(\.\d+)?$') {
        Fail "Cannot bump '$current' - expected a numeric version like 0.1.0 or 0.1.0.1."
    }
    return $current
}

# A bump zeroes everything to its right - 1.2.3.4 with -Part minor is 1.3.0, not 1.3.3.4 - and only
# 'build' keeps a fourth component, so a release bump drops back to three parts and starts counting
# builds again from there. The everyday case is 'build': 0.1.0 -> 0.1.0.1 -> 0.1.0.2.
function Get-NextVersion {
    param([string]$Current, [string]$Part)
    $n = @($Current -split '\.' | ForEach-Object { [int]$_ })
    while ($n.Count -lt 4) { $n += 0 }
    switch ($Part) {
        'major' { return '{0}.0.0' -f ($n[0] + 1) }
        'minor' { return '{0}.{1}.0' -f $n[0], ($n[1] + 1) }
        'patch' { return '{0}.{1}.{2}' -f $n[0], $n[1], ($n[2] + 1) }
        default { return '{0}.{1}.{2}.{3}' -f $n[0], $n[1], $n[2], ($n[3] + 1) }
    }
}

# The version a one-off -InstallDir build is stamped with, so Explorer's Product version or a log line
# can never pass it off as the stable build of the same number. The 'g' in front of the hash is
# load-bearing: a short hash can be all digits with a leading zero (0123456, about 1 commit in 270),
# which is not a valid SemVer prerelease identifier, and NuGet's restore then fails with nothing but
# MSB4181.
function Get-OneOffVersion {
    param([string]$Current, [string]$Commit)
    if (-not $Commit) { return "$Current-oneoff.nogit" }
    return "$Current-oneoff.g$Commit"
}

# Writes the string back byte for byte apart from the number: same line endings, same BOM or lack of
# one, so the bump commit is a one-line diff.
function Set-PropsVersion {
    param([string]$Version)
    $bytes  = [IO.File]::ReadAllBytes($PropsPath)
    $hasBom = $bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF
    $text   = [IO.File]::ReadAllText($PropsPath)
    $m      = [regex]::Match($text, '<Version>[^<]+</Version>')
    if (-not $m.Success) {
        # Validated before the publish, but that was minutes ago and the file may have been edited since.
        Fail "Directory.Build.props no longer has a <Version> element - it changed while the build ran." @(
            "The published $Version folder is fine. Set the version to $Version by hand, then commit and push it."
        )
    }
    $text   = $text.Remove($m.Index, $m.Length).Insert($m.Index, "<Version>$Version</Version>")
    [IO.File]::WriteAllText($PropsPath, $text, (New-Object Text.UTF8Encoding $hasBom))
}

# The bump Push-VersionBump made and could not push, looked for among the commits this checkout is
# ahead of origin. That commit belongs to a build that was published, so the advice for it is to
# push it - resetting it away is what hands the same version number out twice. Returns $null when
# there is none; otherwise its short hash, and whether it is the only thing ahead.
function Get-UnpushedBump {
    $commits = @(Invoke-Git @('log', '--format=%h %s', "origin/$ReleaseBranch..HEAD") -Quiet)
    if ($LASTEXITCODE -ne 0) { return $null }
    $bump = @($commits | Where-Object { $_ -match '^\S+ chore: bump version to \d' }) | Select-Object -First 1
    if (-not $bump) { return $null }
    $commit = ($bump -split ' ')[0]
    # The bump touches one file. A commit that only borrowed the subject line is not it.
    $files = @(Invoke-Git @('show', '--name-only', '--format=', $commit) -Quiet | Where-Object { $_ })
    if ($LASTEXITCODE -ne 0 -or $files.Count -ne 1 -or $files[0] -ne 'Directory.Build.props') { return $null }
    return [pscustomobject]@{ Commit = $commit; Alone = ($commits.Count -eq 1) }
}

# Everything that has to be true before a build may go into the stable root. This refuses rather
# than asks: a yes/no here would put a "stable" build of unmerged code on disk, stamped with a
# version number main is about to hand out again to a different build.
function Assert-ReleaseReady {
    if (-not (Get-Command git -ErrorAction SilentlyContinue)) {
        Fail "git is not on your PATH." @("A stable build is of code that is on origin/$ReleaseBranch, and only git can tell.")
    }

    $branch = "$(Invoke-Git @('rev-parse', '--abbrev-ref', 'HEAD') -Quiet)".Trim()
    if ($LASTEXITCODE -ne 0 -or -not $branch) {
        Fail "$RepoRoot is not a git checkout."
    }
    if ($branch -ne $ReleaseBranch) {
        Fail "You are on branch '$branch', not $ReleaseBranch." @(
            "Stable builds are only made from $ReleaseBranch, so a stable version is always code that was merged.",
            "Merge the branch, then:  git checkout $ReleaseBranch; git pull",
            "and run the build again:  $RunAgain",
            "To try this branch's build, give it a folder of its own outside $DefaultInstallRoot - nothing is bumped or pushed:",
            "  .\scripts\build.cmd -InstallDir $(Format-PathArgument $OneOffExample)"
        )
    }

    # Untracked files count too: the SDK compiles every *.cs under src\ whether git knows it or
    # not, so a new file that was never added would go into a build stamped with a commit that
    # does not contain it. bin\, obj\ and the like are ignored, so they never show up here.
    # The exit code decides, not the output: a git that fails here prints nothing to stdout, and
    # nothing reads as "no changes". The switch is given because git's own setting can hide untracked files.
    $dirty = @(Invoke-Git @('status', '--porcelain', '--untracked-files=normal') -Quiet)
    if ($LASTEXITCODE -ne 0) {
        Fail "git status failed (exit code $LASTEXITCODE), so the working tree could not be checked." @(
            "Run git status yourself to see why - a damaged index or a safe.directory refusal are the usual causes."
        )
    }
    if ($dirty.Count -gt 0) {
        Fail "The working tree has uncommitted or untracked files." @(
            @("A stable build has to match a commit on $ReleaseBranch. Commit, stash, ignore or delete these first:") +
            @($dirty | Select-Object -First 8 | ForEach-Object { "  $_" }) +
            @("Then run the build again:  $RunAgain")
        )
    }

    Write-Note "fetching origin/$ReleaseBranch"
    Invoke-Git @('fetch', '--quiet', 'origin', $ReleaseBranch)
    if ($LASTEXITCODE -ne 0) {
        Fail "git fetch failed." @("Check your network and GitHub login, then run the build again:  $RunAgain")
    }

    # Both directions. Behind means the build would not be of what is on origin; ahead means the
    # push at the end would carry commits onto $ReleaseBranch that never went through a PR.
    $counts = "$(Invoke-Git @('rev-list', '--left-right', '--count', "HEAD...origin/$ReleaseBranch") -Quiet)".Trim()
    if ($LASTEXITCODE -ne 0 -or -not ($counts -match '^(\d+)\s+(\d+)$')) {
        Fail "Could not compare $ReleaseBranch with origin/$ReleaseBranch." @("Does the remote 'origin' have a '$ReleaseBranch' branch?")
    }
    $ahead  = [int]$Matches[1]
    $behind = [int]$Matches[2]
    # Asked before "behind", whose plain git pull would wrap the bump in a merge commit.
    $bump = if ($ahead -gt 0) { Get-UnpushedBump } else { $null }
    if ($bump -and $bump.Alone) {
        Fail "The version bump of the last stable build was never pushed." @(
            "$ReleaseBranch is one commit ahead of origin/$ReleaseBranch, and that commit is the bump. Do not reset it away:",
            "the build it belongs to was published, and a reset hands the same version number out again.",
            "Push it:  git pull --rebase origin $ReleaseBranch; git push origin $ReleaseBranch",
            "If $ReleaseBranch is protected, open a PR for the bump commit instead. Then run the build again:  $RunAgain"
        )
    }
    if ($bump) {
        Fail "The version bump of the last stable build was never pushed, and other commits sit beside it." @(
            "$ReleaseBranch is $ahead commits ahead of origin/$ReleaseBranch. One of them ($($bump.Commit)) is the bump. Do not lose it:",
            "the build it belongs to was published, and a reset hands the same version number out again.",
            "Keep the other commits on a branch, leave only the bump on $ReleaseBranch, and push it:",
            "  git branch feature/<name>; git reset --hard origin/$ReleaseBranch; git cherry-pick $($bump.Commit); git push origin $ReleaseBranch",
            "If $ReleaseBranch is protected, open a PR for the bump commit instead. Then run the build again:  $RunAgain"
        )
    }
    if ($behind -gt 0) {
        Fail "$ReleaseBranch is $behind commit(s) behind origin/$ReleaseBranch." @("git pull, then run the build again:  $RunAgain")
    }
    if ($ahead -gt 0) {
        Fail "$ReleaseBranch is $ahead commit(s) ahead of origin/$ReleaseBranch." @(
            "A stable build is of code that is already on origin, and this script must not be the thing that pushes other commits.",
            "Push them through a PR, or move them to a branch:  git branch feature/<name>; git reset --hard origin/$ReleaseBranch"
        )
    }
    Write-Ok "on $ReleaseBranch, clean, level with origin"
}

# Commits Directory.Build.props and nothing else, then pushes. Called only after the publish
# succeeded, so a broken build never moves the number.
function Push-VersionBump {
    param([string]$Version)
    Invoke-Git @('commit', '--quiet', '-m', "chore: bump version to $Version", '--', 'Directory.Build.props')
    if ($LASTEXITCODE -ne 0) {
        Fail "The build is done, but committing the version bump failed." @(
            "Directory.Build.props already says $Version. Commit and push it by hand:",
            "  git commit -m `"chore: bump version to $Version`" -- Directory.Build.props; git push origin $ReleaseBranch"
        )
    }
    # The freshness check ran before a publish that takes minutes; the likeliest reason a push
    # fails now is that origin moved meanwhile, and a plain retry would be rejected the same way.
    Invoke-Git @('push', '--quiet', 'origin', $ReleaseBranch)
    if ($LASTEXITCODE -ne 0) {
        Fail "The build is done and the bump to $Version is committed, but the push was rejected." @(
            "If origin/$ReleaseBranch moved while the build ran:  git pull --rebase origin $ReleaseBranch; git push origin $ReleaseBranch",
            "If it was the network or your login, fix that and:  git push origin $ReleaseBranch",
            "If $ReleaseBranch is protected, open a PR for the bump commit instead."
        )
    }
}
