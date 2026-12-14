# Stable builds on a second PC (#478)

Design, 2026-12-14.

## Intent

The user works on a second PC that has no drive `E:`. Stable builds have to work there, for every app that has the build scripts.
And a build there often only means "give me the latest stable code on this PC": it should not raise the version, commit it and push it.

## What the user decided

- A build asks whether to raise the version. **Off by default.**
- Without the bump there is **no commit and no push**. Being on an up-to-date, clean release branch is safeguard enough; the version
  number stays as it is, with nothing added to it.
- There is a **setting for the stable builds folder**.
- All the apps get it. One issue and one PR per repository.

## Approaches

**The folder.**

- *A user environment variable, `STABLE_VERSION_ROOT`, with a page in Settings* (chosen). The scripts also run without CodeSwitchX (a double
  click on `build.cmd`), and every app's scripts and the Yard have to agree on the folder.
- *Only a setting of CodeSwitchX*, handed to the script as `-InstallRoot`: a build started by hand would go somewhere else, and most of the
  apps' scripts have no such switch.
- *The folder in each repository's scripts*: the two PCs would have to commit against each other.

**The version that is installed already.** A build without a bump meets its own version's folder on every PC that has it.

- *The next free folder beside it*, `<App>-<version>-2` (chosen). The running version is never built over, and a build that fails leaves it alone.
- *Building over it*: a failed publish would leave no working version.
- *The commit in the version*: the user wants the number as it is. The marker holds the commit anyway, and the Yard compares by that.

**Raising the version by itself whenever something was merged** was ruled out: it takes away the choice that was asked for.

## The contract of the scripts (the same in every repository)

`scripts\_common.ps1`:

- `$script:DefaultInstallRoot = 'E:\StableVersion'` stays as a plain line, and `$script:InstallRootVariable = 'STABLE_VERSION_ROOT'` stands
  beside it. The Yard reads both as text.
- `Get-StableRoot` reads the variable: only the value saved for the user, never the process's copy. A terminal opened before the folder was
  changed or taken away still has the old one, and the build would go to another folder than the one the Yard looks in. Blank means not
  set. The result replaces `$DefaultInstallRoot`, so every later use goes by it.
- `$BuiltInInstallRoot` keeps the default. One-off builds stay out of both, as older versions may still be in it.
- `Assert-StableRootSetting`: a value that is no full path stops the script, `stop.ps1` too. `Assert-InstallRootUsable`: a stable build stops
  before anything is built when the drive is not there, the root is inside the repository, or no folder link can be made in it (a network
  share, an exFAT drive). It makes one and takes it away again. A real folder in the link's place (a clone, with a root such as `D:\Repos`)
  stops the build too: without the link, the Yard would not see it. So does a root in an installed version, such as
  `E:\StableVersion\<App>`: every build would lie in an old version's folder.
- `Invoke-Dotnet`: from the repository's folder, where `global.json` is, wherever the script was started. A missing SDK stops the build.
- Messages name `build.cmd`, not `build.ps1`: a new PC refuses a typed `.ps1`.
- `Test-StableInstalled`: installed means the program is there and the version was made current (its marker, or the link). Before that, a
  link to a folder deleted by hand counted too (#477).
- `Remove-DeadCurrentLink`: takes such a link away before the version is built again. Left in place, it would name a half-built folder.
- `Get-FreeVersionedInstallDir`: the version's folder, or the first `-2`, `-3`, ... nothing is installed in, nobody runs from, and no one
  else's files are in. The folder of an interrupted build is free.
- `Complete-InstallMarker`: before the link moves on, the version it pointed at is marked finished. A run that died between moving the link
  and writing the marker left one that only the link called installed.
- `git status` gets `--untracked-files=normal`.

`scripts\build.ps1`:

- `-NoBump` builds under the version as it is. All checks stay. With `-Part` it is refused; with `-InstallDir` it is implied.
- An empty `-InstallDir` or `-InstallRoot` stops the script (#477), `stop.ps1` too.
- Where a build that stopped asks to be run again, it names the whole command: without its `-NoBump`, the next run would raise the version.

Finding the running app: a real folder with the app's name in the root is not the current link, and a folder with a version folder's name
counts only with the build's marker in it. With a root such as `D:\Repos` they are clones and worktrees, and their Debug builds are not the
stable one.

A drive that is not there: a root is joined with `[System.IO.Path]::Combine`, as `Join-Path` fails on such a drive. `stop.ps1` works there, and the
example folders in messages are on the Windows drive.

`build.ps1` still raises the version when it is run by hand without `-NoBump`.

## The Yard

- `StableBuildRepo` works out the folder as the script does, so the stable row shows what is installed on this PC. `RootProblem` greys Build
  where the PC cannot open the folder. Scripts that name no variable say that they always install to `E:`.
- `CanKeepVersion`: the script takes `-NoBump`. Then Build shows its own window with the tick box. Other scripts keep today's question.
- Settings > Yard > Stable builds folder: Browse, and Use the default.

## Not part of this

- How careful `-Clean` is (the last rows of #477).
- Moving or deleting builds that exist.
