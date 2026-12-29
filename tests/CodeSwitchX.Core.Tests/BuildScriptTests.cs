using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace CodeSwitchX.Core.Tests;

/// <summary>
/// scripts\_common.ps1, build.ps1 and build.cmd: the stable build that bumps the version, publishes into
/// E:\StableVersion and pushes main. They are run in a real pwsh and a real cmd, because the rules worth
/// pinning - which version comes next, which folder may be deleted - live in PowerShell, not in C#. The
/// helpers are dot-sourced the way build.ps1 does it; build.ps1 itself runs in a <see cref="FakeRepo"/>.
/// </summary>
public class BuildScriptTests
{
    private const string PauseLine = "Press any key to continue";

    [Theory]
    [InlineData("0.1.0.10", "build", "0.1.0.11")]
    [InlineData("0.1.0", "build", "0.1.0.1")]
    [InlineData("0.1.0.10", "patch", "0.1.1")]
    [InlineData("0.1.0.10", "minor", "0.2.0")]
    [InlineData("0.1.0.10", "major", "1.0.0")]
    public void The_next_version_zeroes_everything_right_of_the_part(string current, string part, string next)
    {
        var result = Pwsh.RunCommon($"Get-NextVersion '{current}' '{part}'");

        result.ExitCode.ShouldBe(0);
        result.Output.Trim().ShouldBe(next);
    }

    [Theory]
    [InlineData("0123456")]
    [InlineData("1234567")]
    [InlineData("f31a120")]
    [InlineData("")]
    public void A_one_off_stamp_is_never_a_numeric_prerelease_identifier(string commit)
    {
        // NuGet's restore rejects a SemVer prerelease identifier that is all digits with a leading zero:
        // -p:Version=0.1.0.10-oneoff.0123456 fails with MSB4181, about 1 commit in 270. The rule itself is
        // checked, not the spelling: every dot-separated part after the dash is a number without a leading
        // zero, or has a letter or a dash in it.
        var result = Pwsh.RunCommon($"Get-OneOffVersion '0.1.0.10' '{commit}'");

        var stamp = result.Output.Trim();
        stamp.ShouldStartWith("0.1.0.10-oneoff.");
        stamp.ShouldEndWith(commit);
        foreach (var identifier in stamp[(stamp.IndexOf('-') + 1)..].Split('.'))
        {
            identifier.ShouldMatch(@"^(0|[1-9]\d*|\d*[A-Za-z-][0-9A-Za-z-]*)$");
        }
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(128, 1)]
    public void A_failing_git_status_is_not_a_clean_tree(int statusExitCode, int expectedExitCode)
    {
        // A corrupt index or a safe.directory refusal makes git status print nothing to stdout and exit
        // non-zero. Empty output on its own reads as "no changes", so the exit code has to be what decides.
        var fakeGit =
            "function Invoke-Git { param([string[]]$Arguments, [switch]$Quiet) " +
            "$global:LASTEXITCODE = 0; " +
            "switch ($Arguments[0]) { 'rev-parse' { 'main' } " +
            $"'status' {{ $global:LASTEXITCODE = {statusExitCode} }} " +
            "'rev-list' { \"0`t0\" } } }";

        var result = Pwsh.RunCommon($"{fakeGit}; Assert-ReleaseReady");

        result.ExitCode.ShouldBe(expectedExitCode);
        if (expectedExitCode != 0)
        {
            result.Output.ShouldContain("git status failed");
        }
    }

    [Theory]
    [InlineData("chore: bump version to 0.1.0.11", "'Directory.Build.props'", true)]
    [InlineData("chore: bump version to 0.1.0.11", "'Directory.Build.props', 'src/Program.cs'", false)]
    [InlineData("feat: something else", "'Directory.Build.props'", false)]
    public void An_unpushed_bump_is_to_be_pushed_not_reset_away(string subject, string files, bool isTheBump)
    {
        // After a rejected push the bump commit is the one commit main is ahead by. Its build is already
        // installed, so "reset --hard origin/main" - right for any other stray commit - is the advice that
        // hands the same version number out twice.
        var fakeGit =
            "function Invoke-Git { param([string[]]$Arguments, [switch]$Quiet) " +
            "$global:LASTEXITCODE = 0; " +
            "switch ($Arguments[0]) { 'rev-parse' { 'main' } 'rev-list' { \"1`t0\" } " +
            $"'log' {{ 'abc1234 {subject}' }} 'show' {{ {files} }} }} }}";

        var result = Pwsh.RunCommon($"{fakeGit}; Assert-ReleaseReady");

        result.ExitCode.ShouldBe(1);
        result.Output.Contains("was never pushed").ShouldBe(isTheBump);
        result.Output.Contains("reset --hard").ShouldBe(!isTheBump);
    }

    [Fact]
    public void An_unpushed_bump_with_other_commits_beside_it_is_still_kept()
    {
        // The push was rejected, and one more commit was made on main before the next run. A plain
        // "reset --hard origin/main" would take the bump away together with that commit.
        var fakeGit =
            "function Invoke-Git { param([string[]]$Arguments, [switch]$Quiet) " +
            "$global:LASTEXITCODE = 0; " +
            "switch ($Arguments[0]) { 'rev-parse' { 'main' } 'rev-list' { \"2`t0\" } " +
            "'log' { 'def5678 fix: one more thing'; 'abc1234 chore: bump version to 0.1.0.11' } " +
            "'show' { 'Directory.Build.props' } } }";

        var result = Pwsh.RunCommon($"{fakeGit}; Assert-ReleaseReady");

        result.ExitCode.ShouldBe(1);
        result.Output.ShouldContain("other commits sit beside it");
        result.Output.ShouldContain("git cherry-pick abc1234");
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    public void A_finished_stable_folder_is_never_republished_over(bool complete, int expectedExitCode)
    {
        // The junction and the Start Menu shortcut move to the new folder before the bump is committed and
        // pushed. A bump that is then lost hands out the same number again - and its folder is then the one
        // the shortcut opens, with CodeSwitchX running from it.
        // A folder that never got that far was never made current, so it may go.
        using var temp = new TempFolder();
        var folder = Path.Combine(temp.Path, "CodeSwitchX-0.1.0.11");
        var marker = complete ? "-Complete" : "";

        var result = Pwsh.RunCommon(
            $"Write-InstallMarker '{folder}' '0.1.0.11' {marker}; Set-Content '{Path.Combine(folder, "CodeSwitchX.exe")}' 'x'; " +
            $"Assert-StableTargetFree '{folder}' '0.1.0.11' '0.1.0.10'");

        result.ExitCode.ShouldBe(expectedExitCode);
        if (complete)
        {
            result.Output.ShouldContain("already published");
        }
    }

    [Fact]
    public void The_folder_the_current_link_points_at_is_never_republished_over_whatever_its_marker_says()
    {
        // The link moves first and the marker is written second. A run that dies between the two leaves
        // the live folder without its finished mark; the link itself still says it is live.
        using var temp = new TempFolder();
        var folder = Path.Combine(temp.Path, "CodeSwitchX-0.1.0.11");

        var result = Pwsh.RunCommon(
            $"Write-InstallMarker '{folder}' '0.1.0.11'; Set-Content '{Path.Combine(folder, "CodeSwitchX.exe")}' 'x'; " +
            $"New-Item -ItemType Junction -Path '{Path.Combine(temp.Path, "CodeSwitchX")}' -Target '{folder}' | Out-Null; " +
            $"Assert-StableTargetFree '{folder}' '0.1.0.11' '0.1.0.10'");

        result.ExitCode.ShouldBe(1);
        result.Output.ShouldContain("already published");
    }

    [Theory]
    [InlineData("true", 1)]
    [InlineData("false", 0)]
    [InlineData("\"false\"", 0)]
    public void Only_a_real_true_marks_a_folder_finished(string completeJson, int expectedExitCode)
    {
        // A marker edited by hand to "complete": "false" is a non-empty string, which a plain [bool] cast
        // reads as true.
        using var temp = new TempFolder();
        var folder = Directory.CreateDirectory(Path.Combine(temp.Path, "CodeSwitchX-0.1.0.11")).FullName;
        File.WriteAllText(
            Path.Combine(folder, "codeswitchx-install.json"),
            $$"""{ "app": "CodeSwitchX", "version": "0.1.0.11", "complete": {{completeJson}} }""");
        File.WriteAllText(Path.Combine(folder, "CodeSwitchX.exe"), "x");

        var result = Pwsh.RunCommon($"Assert-StableTargetFree '{folder}' '0.1.0.11' '0.1.0.10'");

        result.ExitCode.ShouldBe(expectedExitCode);
    }

    [Theory]
    [InlineData("0.1.0.10", false)]
    [InlineData("0.1.0.10-oneoff.gf31a120", true)]
    [InlineData("0.1.0.10-oneoff.f31a120", true)]
    public void A_one_off_build_only_reuses_a_one_off_folder(string markedVersion, bool reusable)
    {
        // A second line behind the path check: a stable release is never a one-off's folder.
        using var temp = new TempFolder();
        var folder = Path.Combine(temp.Path, "CodeSwitchX-test");

        var result = Pwsh.RunCommon(
            $"Write-InstallMarker '{folder}' '{markedVersion}' -Complete; Test-OurInstall '{folder}' -OneOff");

        result.Output.Trim().ShouldBe(reusable.ToString(), StringCompareShould.IgnoreCase);
    }

    [Theory]
    [InlineData(@"alias\CodeSwitchX-0.1.0.11", true)]
    [InlineData(@"alias", true)]
    [InlineData(@"root\CodeSwitchX-0.1.0.11", true)]
    [InlineData(@"rootOld\CodeSwitchX-0.1.0.11", false)]
    public void A_path_through_an_alias_of_the_root_is_still_under_the_root(string path, bool under)
    {
        // E:\STABLE~1\..., a junction or a subst drive leads into E:\StableVersion without matching it as a
        // string. The folder asked about does not exist yet - a new one-off build's target.
        using var temp = new TempFolder();
        var root = Directory.CreateDirectory(Path.Combine(temp.Path, "root")).FullName;

        var result = Pwsh.RunCommon(
            $"New-Item -ItemType Junction -Path '{Path.Combine(temp.Path, "alias")}' -Target '{root}' | Out-Null; " +
            $"Test-PathUnder '{Path.Combine(temp.Path, path)}' '{root}' -OrEqual");

        result.Output.Trim().ShouldBe(under.ToString(), StringCompareShould.IgnoreCase);
    }

    [Theory]
    [InlineData(@"\\localhost\")]
    [InlineData(@"\\127.0.0.1\")]
    [InlineData(@"\\?\UNC\localhost\")]
    public void A_path_through_a_share_to_this_PC_is_still_under_the_root(string server)
    {
        // \\localhost\E$\StableVersion\... is E:\StableVersion\..., but Windows keeps a share path a share
        // path, so no spelling of it ever starts with the root. Which folder it is decides.
        using var temp = new TempFolder();
        var root = Directory.CreateDirectory(Path.Combine(temp.Path, "root")).FullName;
        Directory.CreateDirectory(Path.Combine(temp.Path, "rootOld"));
        var share = server + temp.Path[0] + "$" + temp.Path[2..];
        if (!Directory.Exists(share))
        {
            Assert.Skip("No admin share to this drive for this user.");
        }

        var result = Pwsh.RunCommon(
            $"Test-PathUnder '{share}\\root\\CodeSwitchX-0.1.0.11' '{root}' -OrEqual; " +
            $"Test-PathUnder '{share}\\root' '{root}' -OrEqual; " +
            $"Test-PathUnder '{share}\\root' '{root}'; " +
            $"Test-PathUnder '{share}\\rootOld\\CodeSwitchX-0.1.0.11' '{root}' -OrEqual");

        Lines(result.Output).ShouldBe(["True", "True", "False", "False"]);
    }

    [Fact]
    public void A_drive_root_as_the_parent_is_the_root_not_the_folder_the_script_runs_in()
    {
        // PowerShell names ignore case, so a local $parent was the parameter $Parent: the ID was asked of
        // the trimmed real path. For a drive root that is "E:", which Windows reads as the current folder
        // on E:. Only a share path gets as far as the ID, and only a run from another folder shows it (#442).
        using var temp = new TempFolder();
        var drive = temp.Path[..2];
        var runFrom = Directory.CreateDirectory(Path.Combine(temp.Path, "runFrom")).FullName;
        var share = @"\\localhost\" + temp.Path[0] + "$" + temp.Path[2..];
        if (!Directory.Exists(share))
        {
            Assert.Skip("No admin share to this drive for this user.");
        }

        var result = Pwsh.RunCommon(
            $"[Environment]::CurrentDirectory = '{runFrom}'; " +
            $"Test-PathUnder '{share}\\root\\CodeSwitchX-0.1.0.11' '{drive}\\'; " +
            $"Test-PathUnder '{share}\\root\\CodeSwitchX-0.1.0.11' '{runFrom}'");

        Lines(result.Output).ShouldBe(["True", "False"]);
    }

    [Fact]
    public void A_drive_root_as_the_path_is_the_root_not_the_folder_the_script_runs_in()
    {
        // The same trap on the other side: the path's own ID was asked of the trimmed full path, "E:" for
        // a drive root, which is the current folder on E:. Run from inside the stable root, -InstallDir E:\
        // was "the stable root itself" (#442).
        // The share spelling of the root as the parent passes the text check by, so the ID answers.
        using var temp = new TempFolder();
        var drive = temp.Path[..3];
        var shareRoot = @"\\localhost\" + temp.Path[0] + "$";
        if (!Directory.Exists(shareRoot))
        {
            Assert.Skip("No admin share to this drive for this user.");
        }

        var result = Pwsh.RunCommon(
            $"[Environment]::CurrentDirectory = '{temp.Path}'; " +
            $"Test-PathUnder '{drive}' '{temp.Path}' -OrEqual; " +
            $"Test-PathUnder '{drive}' '{shareRoot}' -OrEqual");

        Lines(result.Output).ShouldBe(["False", "True"]);
    }

    [Fact]
    public void The_folder_the_current_link_points_at_is_current_however_the_link_spells_it()
    {
        // A link remade by hand, or by a run with another spelling of the root, still points at the same
        // folder. "alias" stands in for E:\STABLE~1 or a subst drive.
        using var temp = new TempFolder();
        var root = Directory.CreateDirectory(Path.Combine(temp.Path, "root")).FullName;
        var folder = Directory.CreateDirectory(Path.Combine(root, "CodeSwitchX-0.1.0.11")).FullName;
        var other = Directory.CreateDirectory(Path.Combine(root, "CodeSwitchX-0.1.0.10")).FullName;
        var alias = Path.Combine(temp.Path, "alias");

        var result = Pwsh.RunCommon(
            $"New-Item -ItemType Junction -Path '{alias}' -Target '{root}' | Out-Null; " +
            $"New-Item -ItemType Junction -Path '{Path.Combine(root, "CodeSwitchX")}' -Target '{alias}\\CodeSwitchX-0.1.0.11' | Out-Null; " +
            $"Test-InstallCurrent '{folder}'; Test-InstallCurrent '{other}'");

        Lines(result.Output).ShouldBe(["True", "False"]);
    }

    [Fact]
    public void A_folder_id_carries_the_real_volume_serial()
    {
        // BY_HANDLE_FILE_INFORMATION packs its FILETIMEs on 4 bytes. Declared as 8-aligned longs, every
        // field after them moved, the serial read as 0 and C:\ and E:\ got the same ID - so folders on two
        // drives could pass for one (#442).
        using var temp = new TempFolder();
        var drive = temp.Path[..2];

        var result = Pwsh.RunCommon(
            $"(Get-FolderId '{temp.Path}').Split(':')[0]; " +
            $"(Get-CimInstance Win32_LogicalDisk -Filter \"DeviceID='{drive}'\").VolumeSerialNumber");

        var lines = Lines(result.Output);
        lines.Length.ShouldBe(2, result.Output);
        lines[0].ShouldBe(lines[1], StringCompareShould.IgnoreCase);
    }

    [Fact]
    public void A_current_link_that_cannot_be_remade_keeps_pointing_at_the_old_version()
    {
        // The old link is deleted before the new one is made. When the new one fails - a virus scanner,
        // access denied - the Start Menu entry and every taskbar pin would lead nowhere. It has to throw,
        // not Fail: build.ps1 starts the closed CodeSwitchX again in a catch, and an exit passes that by (#442).
        using var temp = new TempFolder();
        var root = Directory.CreateDirectory(Path.Combine(temp.Path, "root")).FullName;
        var old = Directory.CreateDirectory(Path.Combine(root, "CodeSwitchX-0.1.0.10")).FullName;
        var link = Path.Combine(root, "CodeSwitchX");

        var result = Pwsh.RunCommon(
            $"New-Item -ItemType Junction -Path '{link}' -Target '{old}' | Out-Null; " +
            $"try {{ Set-CurrentLink '{root}' '{Path.Combine(root, "no|such|folder")}' | Out-Null; 'no throw' }} " +
            "catch { \"caught: $($_.Exception.Message)\" }");

        result.Output.ShouldContain("caught: ");
        result.Output.ShouldContain("still opens the previous version");
        new DirectoryInfo(link).LinkTarget.ShouldBe(old);
    }

    [Fact]
    public void A_first_current_link_that_cannot_be_made_does_not_claim_one_was_lost()
    {
        // With no link before - the first stable build - nothing was taken away, and no Start Menu entry
        // exists yet that could lead nowhere (#442).
        using var temp = new TempFolder();
        var root = Directory.CreateDirectory(Path.Combine(temp.Path, "root")).FullName;

        var result = Pwsh.RunCommon(
            $"try {{ Set-CurrentLink '{root}' '{Path.Combine(root, "no|such|folder")}' | Out-Null; 'no throw' }} " +
            "catch { \"caught: $($_.Exception.Message)\" }");

        result.Output.ShouldContain("caught: ");
        result.Output.ShouldContain("there was no current link before");
        result.Output.ShouldNotContain("is gone");
        result.Output.ShouldNotContain("Start Menu");
    }

    [Fact]
    public void A_current_link_that_cannot_be_put_back_says_why()
    {
        // When the old link cannot be made again either, its own reason is part of the message, not
        // swallowed (#442).
        using var temp = new TempFolder();
        var root = Directory.CreateDirectory(Path.Combine(temp.Path, "root")).FullName;
        var old = Directory.CreateDirectory(Path.Combine(root, "CodeSwitchX-0.1.0.10")).FullName;
        var next = Directory.CreateDirectory(Path.Combine(root, "CodeSwitchX-0.1.0.11")).FullName;
        var link = Path.Combine(root, "CodeSwitchX");

        var result = Pwsh.RunCommon(
            $"New-Item -ItemType Junction -Path '{link}' -Target '{old}' | Out-Null; " +
            "function New-Item { throw 'every junction is refused' }; " +
            $"try {{ Set-CurrentLink '{root}' '{next}' | Out-Null; 'no throw' }} " +
            "catch { \"caught: $($_.Exception.Message)\" }");

        result.Output.ShouldContain("caught: ");
        result.Output.ShouldContain("could not be put back (every junction is refused)");
        Directory.Exists(link).ShouldBeFalse();
    }

    [Fact]
    public void A_running_app_is_found_by_its_real_folder_however_it_was_started()
    {
        // The real lookup, with a stand-in that keeps running: a copy of ping.exe under the app's name. It
        // is started through the current link, the way the Start Menu starts CodeSwitchX, and Windows then
        // reports the link's path - not the version folder's - as where it runs from.
        using var temp = new TempFolder();
        var root = Directory.CreateDirectory(Path.Combine(temp.Path, "root")).FullName;
        var folder = Directory.CreateDirectory(Path.Combine(root, "CodeSwitchX-0.1.0.11")).FullName;
        var neighbour = Directory.CreateDirectory(Path.Combine(root, "CodeSwitchX-0.1.0.10")).FullName;
        var link = Path.Combine(root, "CodeSwitchX");
        CopyAsNew(Path.Combine(Environment.SystemDirectory, "ping.exe"), Path.Combine(folder, "CodeSwitchX.exe"));
        Pwsh.Run($"New-Item -ItemType Junction -Path '{link}' -Target '{folder}' | Out-Null").ExitCode.ShouldBe(0);

        var start = new ProcessStartInfo(Path.Combine(link, "CodeSwitchX.exe"), "-n 120 127.0.0.1")
        {
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using var app = Process.Start(start)!;
        try
        {
            var result = Pwsh.RunCommon(
                $"(Get-AppProcess '{folder}').ProcessId; 'by folder'; " +
                $"(Get-AppProcess -AnyVersion -InstallRoot '{root}').ProcessId; 'by root'; " +
                $"(Get-AppProcess '{neighbour}').ProcessId; 'neighbour'; " +
                $"(Get-AppProcess -AnyVersion -InstallRoot '{temp.Path}').ProcessId; 'other root'");

            Lines(result.Output).ShouldBe(
                [app.Id.ToString(), "by folder", app.Id.ToString(), "by root", "neighbour", "other root"]);
        }
        finally
        {
            app.Kill();
            app.WaitForExit();
        }
    }

    [Fact]
    public void A_clean_that_stops_half_way_leaves_the_marker_also_through_a_short_path()
    {
        // C:\Users\LITTLE~1\... is what %TEMP% looks like for a user name with a space in it. The folder
        // listing writes that name out long, so a marker looked for by its full path is never found, and
        // goes with everything else.
        using var temp = new TempFolder();
        var folder = Path.Combine(temp.Path, "a long folder name", "CodeSwitchX-0.1.0.11");

        var result = Pwsh.RunCommon(
            $"Write-InstallMarker '{folder}' '0.1.0.11'; " +
            $"Set-Content '{folder}\\a-free.dll' x; Set-Content '{folder}\\CodeSwitchX.exe' x; " +
            $"$short = (New-Object -ComObject Scripting.FileSystemObject).GetFolder('{folder}').ShortPath; " +
            $"if ($short -ieq '{folder}') {{ 'no short names here'; return }}; " +
            $"$held = [IO.File]::Open('{folder}\\CodeSwitchX.exe', 'Open', 'Read', 'None'); " +
            $"try {{ Remove-InstallFolder $short; 'cleaned' }} catch {{ 'stopped' }} finally {{ $held.Dispose() }}");

        if (result.Output.Trim() == "no short names here")
        {
            Assert.Skip("The volume keeps no 8.3 names, so there is no short spelling to pass.");
        }

        result.Output.Trim().ShouldBe("stopped");
        File.Exists(Path.Combine(folder, "codeswitchx-install.json")).ShouldBeTrue();
        File.Exists(Path.Combine(folder, "a-free.dll")).ShouldBeFalse();
    }

    [Fact]
    public void A_clean_that_stops_half_way_leaves_the_marker()
    {
        // The marker is what lets the next run clean the folder. NTFS lists codeswitchx-install.json before
        // CodeSwitchX.exe, so a plain recursive delete takes it first and then stops at the exe somebody
        // holds open - leaving a folder every later run refuses to publish into and refuses to clean.
        using var temp = new TempFolder();
        var folder = Path.Combine(temp.Path, "CodeSwitchX-0.1.0.11");

        var result = Pwsh.RunCommon(
            $"Write-InstallMarker '{folder}' '0.1.0.11'; " +
            $"Set-Content '{folder}\\a-free.dll' x; Set-Content '{folder}\\CodeSwitchX.exe' x; " +
            $"$held = [IO.File]::Open('{folder}\\CodeSwitchX.exe', 'Open', 'Read', 'None'); " +
            $"try {{ Remove-InstallFolder '{folder}'; 'cleaned' }} catch {{ 'stopped' }} finally {{ $held.Dispose() }}");

        result.Output.Trim().ShouldBe("stopped");
        File.Exists(Path.Combine(folder, "codeswitchx-install.json")).ShouldBeTrue();
        File.Exists(Path.Combine(folder, "a-free.dll")).ShouldBeFalse();
    }

    [Fact]
    public void A_stable_build_bumps_publishes_and_marks_the_folder_finished()
    {
        using var repo = new FakeRepo("0.1.0.10");

        var result = repo.Build();

        result.ExitCode.ShouldBe(0, result.Output);
        var folder = repo.VersionFolder("0.1.0.11");
        repo.Version.ShouldBe("0.1.0.11");
        FakeRepo.IsMarkedComplete(folder).ShouldBeTrue();
        repo.CurrentLinkTarget.ShouldBe(folder);
        repo.Calls.ShouldContain("shortcut " + repo.CurrentLink);
        repo.Calls.ShouldContain("git push --quiet origin main");
        repo.Calls.ShouldNotContain(call => call.StartsWith("start "));
    }

    [Fact]
    public void A_re_run_after_a_lost_bump_leaves_the_installed_version_alone()
    {
        // The whole chain of the bug: the build is published and made current, the push is rejected, and a
        // reset to origin takes the bump commit away. The next run computes the same number.
        using var repo = new FakeRepo("0.1.0.10");
        var folder = repo.VersionFolder("0.1.0.11");
        var rejected = repo.Build(before: "$env:FAKE_PUSH_FAILS = '1'");
        rejected.Output.ShouldContain("the push was rejected");
        repo.Version = "0.1.0.10";

        var result = repo.Build();

        result.ExitCode.ShouldBe(1);
        result.Output.ShouldContain("0.1.0.11 is already published");
        File.Exists(Path.Combine(folder, "CodeSwitchX.exe")).ShouldBeTrue();
        repo.Version.ShouldBe("0.1.0.10");
    }

    [Fact]
    public void A_version_whose_folder_was_deleted_by_hand_is_built_again()
    {
        // The link outlives the folder it names. It made the version look installed, so every later build of
        // it was refused while the Start Menu entry opened nothing (#477).
        using var repo = new FakeRepo("0.1.0.10");
        repo.Build("-NoBump").ExitCode.ShouldBe(0);
        var folder = repo.VersionFolder("0.1.0.10");
        Directory.Delete(folder, recursive: true);
        repo.Version = "0.1.0.9";

        var result = repo.Build();

        result.ExitCode.ShouldBe(0, result.Output);
        File.Exists(Path.Combine(folder, "CodeSwitchX.exe")).ShouldBeTrue();
        FakeRepo.IsMarkedComplete(folder).ShouldBeTrue();
        repo.CurrentLinkTarget.ShouldBe(folder);
    }

    [Fact]
    public void A_rebuild_of_a_deleted_version_that_stops_half_way_does_not_count_as_installed()
    {
        // With the dead link left in place, it would name the half-built folder, and the next run would
        // call that one "already published" (#477).
        using var repo = new FakeRepo("0.1.0.10");
        repo.Build("-NoBump").ExitCode.ShouldBe(0);
        var folder = repo.VersionFolder("0.1.0.10");
        Directory.Delete(folder, recursive: true);
        repo.Version = "0.1.0.9";
        var broken = repo.Build(before: "$env:FAKE_PUBLISH_FAILS = '1'");
        broken.ExitCode.ShouldBe(1);
        File.Exists(Path.Combine(folder, "CodeSwitchX.exe")).ShouldBeTrue("the publish got that far");
        repo.CurrentLinkTarget.ShouldBeNull();

        var result = repo.Build();

        result.ExitCode.ShouldBe(0, result.Output);
        repo.CurrentLinkTarget.ShouldBe(folder);
        FakeRepo.IsMarkedComplete(folder).ShouldBeTrue();
    }

    [Theory]
    [InlineData(@"relay\csx-hook.exe")]
    [InlineData(@"chathost\CodeSwitchX.ChatHost.exe")]
    public void A_publish_without_a_program_of_the_apps_is_refused(string program)
    {
        // The app would come up and look well, and its hooks, or its own chats (#530), would not work.
        using var repo = new FakeRepo("0.1.0.10");

        var result = repo.Build("-NoBump", before: $"$env:FAKE_LEFT_OUT = '{program}'");

        result.ExitCode.ShouldBe(1);
        result.Output.ShouldContain($"{program} is missing");
        FakeRepo.IsMarkedComplete(repo.VersionFolder("0.1.0.10")).ShouldBeFalse();
        repo.CurrentLinkTarget.ShouldBeNull();
    }

    [Fact]
    public void A_build_without_a_bump_commits_and_pushes_nothing()
    {
        // The second PC (#478): the version is there in the repository, but not on this disk.
        using var repo = new FakeRepo("0.1.0.10");

        var result = repo.Build("-NoBump");

        result.ExitCode.ShouldBe(0, result.Output);
        var folder = repo.VersionFolder("0.1.0.10");
        repo.Version.ShouldBe("0.1.0.10");
        FakeRepo.IsMarkedComplete(folder).ShouldBeTrue();
        repo.CurrentLinkTarget.ShouldBe(folder);
        repo.Calls.ShouldContain(call => call.StartsWith("dotnet publish") && call.EndsWith("-p:Version=0.1.0.10"));
        repo.Calls.ShouldContain("shortcut " + repo.CurrentLink);
        repo.Calls.ShouldNotContain(call => call.StartsWith("git commit") || call.StartsWith("git push"));
        result.Output.ShouldNotContain("git tag");
        Directory.GetFileSystemEntries(repo.Root).ShouldBe([repo.CurrentLink, folder], ignoreOrder: true, customMessage: "the trial link is gone again");
    }

    [Fact]
    public void A_build_without_a_bump_goes_beside_an_installed_version_never_over_it()
    {
        using var repo = new FakeRepo("0.1.0.10");
        repo.Build("-NoBump").ExitCode.ShouldBe(0);
        var kept = Path.Combine(repo.VersionFolder("0.1.0.10"), "kept.txt");
        File.WriteAllText(kept, "x");

        var second = repo.Build("-NoBump");
        var third = repo.Build("-NoBump");

        second.ExitCode.ShouldBe(0, second.Output);
        third.ExitCode.ShouldBe(0, third.Output);
        File.Exists(kept).ShouldBeTrue();
        FakeRepo.IsMarkedComplete(repo.VersionFolder("0.1.0.10-2")).ShouldBeTrue();
        File.ReadAllText(Path.Combine(repo.VersionFolder("0.1.0.10-2"), "codeswitchx-install.json")).ShouldContain("\"version\": \"0.1.0.10\"");
        repo.CurrentLinkTarget.ShouldBe(repo.VersionFolder("0.1.0.10-3"));
        repo.Version.ShouldBe("0.1.0.10");
    }

    [Fact]
    public void A_version_that_was_current_is_not_cleaned_when_its_marker_never_said_finished()
    {
        // The run that made it current died before the marker was written. The link says it is installed, until the next
        // build moves the link on; the one after that took the folder for a half-built one.
        using var repo = new FakeRepo("0.1.0.10");
        repo.Build("-NoBump").ExitCode.ShouldBe(0);
        var first = repo.VersionFolder("0.1.0.10");
        var marker = Path.Combine(first, "codeswitchx-install.json");
        File.WriteAllText(marker, Regex.Replace(File.ReadAllText(marker), "\"complete\":\\s*true", "\"complete\": false").Replace("abc1234", "def5678"));
        FakeRepo.IsMarkedComplete(first).ShouldBeFalse();
        File.WriteAllText(Path.Combine(first, "kept.txt"), "x");

        repo.Build("-NoBump").ExitCode.ShouldBe(0);
        var result = repo.Build("-NoBump");

        result.ExitCode.ShouldBe(0, result.Output);
        File.Exists(Path.Combine(first, "kept.txt")).ShouldBeTrue();
        FakeRepo.IsMarkedComplete(first).ShouldBeTrue();
        File.ReadAllText(marker).ShouldContain("def5678", customMessage: "the rest of the marker stays: the Yard compares by its commit");
        repo.CurrentLinkTarget.ShouldBe(repo.VersionFolder("0.1.0.10-3"));
    }

    [Fact]
    public void A_build_without_a_bump_uses_the_folder_an_interrupted_one_left()
    {
        using var repo = new FakeRepo("0.1.0.10");
        repo.Build("-NoBump", before: "$env:FAKE_PUBLISH_FAILS = '1'").ExitCode.ShouldBe(1);

        var result = repo.Build("-NoBump");

        result.ExitCode.ShouldBe(0, result.Output);
        repo.CurrentLinkTarget.ShouldBe(repo.VersionFolder("0.1.0.10"));
        Directory.Exists(repo.VersionFolder("0.1.0.10-2")).ShouldBeFalse();
    }

    [Fact]
    public void A_build_without_a_bump_leaves_a_folder_alone_that_is_not_its_own_or_is_in_use()
    {
        using var repo = new FakeRepo("0.1.0.10");
        var foreign = Directory.CreateDirectory(repo.VersionFolder("0.1.0.10")).FullName;
        File.WriteAllText(Path.Combine(foreign, "notes.txt"), "x");
        var used = Directory.CreateDirectory(repo.VersionFolder("0.1.0.10-2")).FullName;
        File.WriteAllText(Path.Combine(used, "codeswitchx-install.json"), """{ "app": "CodeSwitchX", "version": "0.1.0.10", "complete": false }""");
        var exe = Path.Combine(used, "CodeSwitchX.exe");
        File.WriteAllText(exe, "x");

        var result = repo.Build("-NoBump", before: $"$env:FAKE_RUNNING_FROM = '{exe}'");

        result.ExitCode.ShouldBe(0, result.Output);
        File.Exists(Path.Combine(foreign, "notes.txt")).ShouldBeTrue();
        File.Exists(exe).ShouldBeTrue();
        repo.CurrentLinkTarget.ShouldBe(repo.VersionFolder("0.1.0.10-3"));
    }

    [Fact]
    public void A_build_without_a_bump_does_not_ask_for_the_version_to_be_recorded()
    {
        // What a stop after the publish says: nothing is left to do by hand where no version was raised.
        using var repo = new FakeRepo("0.1.0.10");
        var exe = Path.Combine(repo.CurrentLink, "CodeSwitchX.exe");

        var result = repo.Build("-NoBump", before: $"$env:FAKE_RUNNING_FROM = '{exe}'; $env:FAKE_START_FAILS = '{exe}'");

        result.ExitCode.ShouldBe(1);
        result.Output.ShouldContain("0.1.0.10 is installed and current");
        result.Output.ShouldNotContain("bumped");
        result.Output.ShouldNotContain("set <Version>");
    }

    [Theory]
    [InlineData("-NoBump", "$env:FAKE_CLOSE_RESULT = 'timeout'", ".\\scripts\\build.cmd -NoBump", false)]
    [InlineData("-NoBump", "$env:FAKE_LINK_FAILS = '1'", ".\\scripts\\build.cmd -NoBump", false)]
    [InlineData("", "$env:FAKE_CLOSE_RESULT = 'timeout'", ".\\scripts\\build.cmd", true)]
    [InlineData("-Part minor", "$env:FAKE_LINK_FAILS = '1'", ".\\scripts\\build.cmd -Part minor", true)]
    [InlineData("-NoBump", "$env:FAKE_BEHIND = '1'", ".\\scripts\\build.cmd -NoBump", false)]
    [InlineData("-NoBump", "$env:FAKE_FETCH_FAILS = '1'", ".\\scripts\\build.cmd -NoBump", false)]
    [InlineData("-NoBump", "$env:FAKE_DIRTY = '1'", ".\\scripts\\build.cmd -NoBump", false)]
    [InlineData("-NoBump", "$env:FAKE_BRANCH = 'feature/x'", ".\\scripts\\build.cmd -NoBump", false)]
    public void A_build_that_stopped_names_the_command_that_runs_the_same_build_again(string arguments, string failure, string command, bool bumps)
    {
        // Run without its switch, the build that was to keep the version would raise it and push it.
        using var repo = new FakeRepo("0.1.0.10");
        var exe = Path.Combine(repo.CurrentLink, "CodeSwitchX.exe");

        var result = repo.Build(arguments, before: $"$env:FAKE_RUNNING_FROM = '{exe}'; {failure}");

        result.ExitCode.ShouldBe(1);
        Lines(result.Output).ShouldContain(line => line.EndsWith(":  " + command));
        result.Output.Contains("the version is not bumped").ShouldBe(bumps);
    }

    [Theory]
    [InlineData("-NoBump -Part build", "-NoBump and -Part do not go together")]
    [InlineData("-InstallDir ''", "-InstallDir is empty")]
    [InlineData("-InstallDir ' '", "-InstallDir is empty")]
    [InlineData("-InstallRoot ''", "-InstallRoot is empty")]
    public void Switches_that_cannot_be_meant_stop_before_anything_is_built(string arguments, string message)
    {
        // An empty variable after -InstallDir asked for a test build and got the real stable one: version
        // bump, push and all (#477).
        using var repo = new FakeRepo("0.1.0.10");

        var result = repo.Build(arguments);

        result.ExitCode.ShouldBe(1);
        result.Output.ShouldContain(message);
        repo.Calls.ShouldBeEmpty();
        repo.Version.ShouldBe("0.1.0.10");
        Directory.GetFileSystemEntries(repo.Root).ShouldBeEmpty();
    }

    [Fact]
    public void The_stable_root_is_the_one_the_environment_variable_names()
    {
        // A PC without E: (#478). stop.ps1 and every check go by the same folder.
        using var repo = new FakeRepo("0.1.0.10");
        var elsewhere = Directory.CreateDirectory(Path.Combine(repo.Outside, "stable here")).FullName;
        var saved = repo.SavedRoot(elsewhere);

        var result = repo.Build("-NoBump", before: saved);
        var oneOff = repo.Build($"-InstallDir '{Path.Combine(elsewhere, "test")}'", before: saved);
        var inTheBuiltInRoot = repo.Build($"-InstallDir '{repo.VersionFolder("9.9.9")}'", before: saved);

        result.ExitCode.ShouldBe(0, result.Output);
        File.Exists(Path.Combine(elsewhere, "CodeSwitchX-0.1.0.10", "CodeSwitchX.exe")).ShouldBeTrue();
        new DirectoryInfo(Path.Combine(elsewhere, "CodeSwitchX")).LinkTarget.ShouldBe(Path.Combine(elsewhere, "CodeSwitchX-0.1.0.10"));
        Directory.GetFileSystemEntries(repo.Root).ShouldBeEmpty();
        foreach (var refused in new[] { oneOff, inTheBuiltInRoot })
        {
            // The built-in root too: the versions built before the variable was set are still in it.
            refused.ExitCode.ShouldBe(1);
            refused.Output.ShouldContain("must be outside the stable root");
        }

        inTheBuiltInRoot.Output.ShouldContain($"outside the stable root ({repo.Root})", customMessage: "the root it is in, not the one that is set");
    }

    [Fact]
    public void A_process_copy_of_the_variable_is_not_the_setting()
    {
        // A terminal that was open before the folder was changed or taken away still has the old one. The build
        // would go there, and the Yard look elsewhere.
        var name = "CSX_TEST_" + Guid.NewGuid().ToString("N");

        var result = Pwsh.RunCommon($"$env:{name} = 'D:\\Old'; Get-StableRoot '{name}' 'E:\\Default'");

        Lines(result.Output).ShouldBe([@"E:\Default"]);
    }

    [Fact]
    public void A_stable_root_inside_the_repo_is_refused_by_its_own_name()
    {
        using var repo = new FakeRepo("0.1.0.10");
        var inside = Path.Combine(repo.Repo, "stable");

        var result = repo.Build("-NoBump", before: repo.SavedRoot(inside));

        result.ExitCode.ShouldBe(1);
        result.Output.ShouldContain("which is inside the repo");
        result.Output.ShouldNotContain("-InstallDir");
        Directory.Exists(inside).ShouldBeFalse();
    }

    [Fact]
    public void A_stable_root_with_a_clone_in_the_links_place_is_refused()
    {
        // D:\Repos as the root: the build succeeded, but without its link the Yard said "no stable build" for good.
        using var repo = new FakeRepo("0.1.0.10");
        var clone = Directory.CreateDirectory(repo.CurrentLink).FullName;
        File.WriteAllText(Path.Combine(clone, "CodeSwitchX.slnx"), "x");

        var result = repo.Build("-NoBump");

        result.ExitCode.ShouldBe(1);
        result.Output.ShouldContain("not the link to the newest version");
        repo.Calls.ShouldNotContain(call => call.StartsWith("dotnet publish"));
        File.Exists(Path.Combine(clone, "CodeSwitchX.slnx")).ShouldBeTrue();
    }

    [Theory]
    [InlineData("CodeSwitchX")]
    [InlineData("CodeSwitchX-0.1.0.10")]
    [InlineData(@"CodeSwitchX\mine")]
    public void A_stable_root_in_an_installed_version_is_refused(string chosen)
    {
        // E:\StableVersion\CodeSwitchX reads like the folder for CodeSwitchX's stable builds. It is the link to one of them.
        using var repo = new FakeRepo("0.1.0.10");
        repo.Build("-NoBump").ExitCode.ShouldBe(0);
        var installed = Directory.GetFileSystemEntries(repo.VersionFolder("0.1.0.10"));

        var result = repo.Build("-NoBump", before: repo.SavedRoot(Path.Combine(repo.Root, chosen)));

        result.ExitCode.ShouldBe(1);
        result.Output.ShouldContain("is an installed version itself");
        result.Output.ShouldContain("Settings > Yard");
        Directory.GetFileSystemEntries(repo.VersionFolder("0.1.0.10")).ShouldBe(installed);
    }

    [Theory]
    [InlineData("otherapp-install.json", "{ \"app\": \"OtherApp\", \"installedAt\": \"2026-01-01\" }", false)]
    [InlineData("npm-install.json", "{ \"name\": \"tool\" }", true)]
    public void Only_a_marker_of_a_build_script_makes_a_folder_an_installed_version(string file, string content, bool allowed)
    {
        // The variable is one for all the apps, so another app's version is no place either.
        using var repo = new FakeRepo("0.1.0.10");
        File.WriteAllText(Path.Combine(repo.Outside, file), content);
        var root = Path.Combine(repo.Outside, "stable");

        var result = repo.Build("-NoBump", before: repo.SavedRoot(root));

        result.ExitCode.ShouldBe(allowed ? 0 : 1, result.Output);
        Directory.Exists(root).ShouldBe(allowed);
    }

    [Fact]
    public void A_stable_root_whose_link_leads_nowhere_gets_a_readable_message()
    {
        using var repo = new FakeRepo("0.1.0.10");
        repo.Build("-NoBump").ExitCode.ShouldBe(0);
        Directory.Delete(repo.VersionFolder("0.1.0.10"), recursive: true);

        var result = repo.Build("-NoBump", before: repo.SavedRoot(repo.CurrentLink));

        result.ExitCode.ShouldBe(1, result.Output);
        result.Output.ShouldContain("Settings > Yard");
    }

    [Theory]
    [InlineData(@"C:\a b\", "\"C:\\a b\"")]
    [InlineData(@"C:\", @"C:\")]
    [InlineData(@"C:\it's $here", @"'C:\it''s $here'")]
    public void A_folder_in_a_printed_command_is_written_so_that_both_shells_read_it(string folder, string written)
    {
        Lines(Pwsh.RunCommon($"Format-PathArgument '{folder.Replace("'", "''")}'").Output).ShouldBe([written]);
    }

    [Fact]
    public void A_stable_root_that_cannot_hold_the_current_link_stops_before_the_publish()
    {
        // A network share or an exFAT drive: the build would publish, close the running app and only then fail, every time.
        using var repo = new FakeRepo("0.1.0.10");

        var result = repo.Build("-NoBump", before: $"$env:FAKE_NO_JUNCTION_TO = '{repo.Root}'");

        result.ExitCode.ShouldBe(1);
        result.Output.ShouldContain("no folder link can be made there");
        repo.Calls.ShouldNotContain(call => call.StartsWith("dotnet publish"));
        Directory.GetFileSystemEntries(repo.Root).ShouldBeEmpty("the trial link is gone again");
    }

    [Theory]
    [InlineData("StableVersion", "which is not a full path")]
    [InlineData("<missing drive without its backslash>", "which is not a full path")]
    [InlineData("<missing drive>", "this PC cannot open")]
    public void A_stable_root_that_cannot_be_used_stops_before_anything_is_built(string root, string message)
    {
        using var repo = new FakeRepo("0.1.0.10");
        // Both on a drive that is not there: with a check gone, D:StableVersion was built into the real D:\StableVersion.
        root = root switch
        {
            "<missing drive>" => MissingDrive() + "StableVersion",
            "<missing drive without its backslash>" => MissingDrive()[..2] + "StableVersion",
            _ => root,
        };

        var result = repo.Build("-NoBump", before: repo.SavedRoot(root));

        result.ExitCode.ShouldBe(1);
        result.Output.ShouldContain(message);
        result.Output.ShouldContain("Settings > Yard");
        result.Output.ShouldContain($"'{Environment.GetEnvironmentVariable("SystemDrive")}\\StableVersion'", customMessage: "an example on a drive that is there");
        repo.Calls.ShouldNotContain(call => call.StartsWith("dotnet publish"));
    }

    [Theory]
    [InlineData("  ", @"E:\Default")]
    [InlineData(@" D:\Mine ", @"D:\Mine")]
    public void A_blank_environment_variable_means_the_default_root(string saved, string root)
    {
        using var repo = new FakeRepo("0.1.0.10");

        var result = repo.RunCommon($"Get-StableRoot '{repo.RootVariable}' 'E:\\Default'", before: repo.SavedRoot(saved));

        Lines(result.Output).ShouldBe([root]);
    }

    [Theory]
    [InlineData("-InstallDir ''", "", "-InstallDir is empty")]
    [InlineData("-InstallRoot ' '", "", "-InstallRoot is empty")]
    [InlineData("", "StableVersion", "which is not a full path")]
    public void Stop_closes_nothing_when_it_cannot_tell_what_was_meant(string arguments, string savedRoot, string message)
    {
        // "-InstallDir" with an empty variable behind it closed every stable version instead of one (#477).
        using var repo = new FakeRepo("0.1.0.10");
        var running = $"$env:FAKE_RUNNING_FROM = '{Path.Combine(repo.CurrentLink, "CodeSwitchX.exe")}'";

        var result = repo.Stop(arguments, before: $"{running}; {repo.SavedRoot(savedRoot)}");

        result.ExitCode.ShouldBe(1);
        result.Output.ShouldContain(message);
        repo.Calls.ShouldBeEmpty();
    }

    [Fact]
    public void Stop_closes_what_runs_from_the_folder_the_environment_variable_names()
    {
        using var repo = new FakeRepo("0.1.0.10");
        var elsewhere = Directory.CreateDirectory(Path.Combine(repo.Outside, "stable here")).FullName;
        var exe = Path.Combine(elsewhere, "CodeSwitchX", "CodeSwitchX.exe");

        var result = repo.Stop(before: $"$env:FAKE_RUNNING_FROM = '{exe}'; {repo.SavedRoot(elsewhere)}");

        result.ExitCode.ShouldBe(0, result.Output);
        result.Output.ShouldContain($"root     {elsewhere}");
        repo.Calls.ShouldContain("close " + exe);
    }

    [Theory]
    [InlineData("")]
    [InlineData("-InstallDir")]
    public void Stop_works_on_a_PC_without_the_drive_of_the_stable_root(string one)
    {
        // Join-Path fails on a drive that is not there, and stop.ps1 ended with PowerShell's own error. With a test
        // build's folder given, that build was found and then not closed.
        using var repo = new FakeRepo("0.1.0.10") { RealProcessLookup = true };
        var folder = Directory.CreateDirectory(Path.Combine(repo.Outside, "test")).FullName;

        var result = repo.Stop(one.Length > 0 ? $"-InstallDir '{folder}'" : "", before: repo.SavedRoot(MissingDrive() + "StableVersion"));

        result.ExitCode.ShouldBe(0, result.Output);
        result.Output.ShouldContain("not running");
        result.Output.ShouldNotContain("Cannot find drive");
    }

    [Fact]
    public void A_one_off_build_onto_a_drive_that_is_not_there_says_so()
    {
        using var repo = new FakeRepo("0.1.0.10") { RealProcessLookup = true };
        var drive = MissingDrive();

        var result = repo.Build($"-InstallDir '{drive}Builds\\test'");

        result.ExitCode.ShouldBe(1);
        result.Output.ShouldContain($"This PC cannot open {drive}");
        result.Output.ShouldContain($"-InstallDir \"{Environment.GetEnvironmentVariable("SystemDrive")}");
        repo.Calls.ShouldNotContain(call => call.StartsWith("dotnet publish"));
    }

    /// <summary>A drive letter this PC has nothing on; skips the test when all are taken.</summary>
    private static string MissingDrive()
    {
        var letter = "QWYZXVUTSRPONMLKJ".FirstOrDefault(l => !Directory.Exists($@"{l}:\"));
        if (letter == default)
        {
            Assert.Skip("every drive letter is taken");
        }

        return $@"{letter}:\";
    }

    [Fact]
    public void A_build_says_at_its_end_that_another_version_still_runs()
    {
        // After the stable folder was changed, the app still runs from the old one. The new version's Start Menu entry
        // would only bring that one forward.
        using var repo = new FakeRepo("0.1.0.10");

        var result = repo.Build("-NoBump", before: @"$env:FAKE_OTHER_FROM = 'D:\Old\CodeSwitchX\CodeSwitchX.exe'");

        result.ExitCode.ShouldBe(0, result.Output);
        var lines = Lines(result.Output).ToList();
        lines.FindIndex(l => l.Contains(@"still runs from D:\Old\CodeSwitchX\CodeSwitchX.exe")).ShouldBeGreaterThan(lines.FindIndex(l => l.Contains("Build complete")));
    }

    [Fact]
    public void A_dead_link_that_cannot_be_removed_is_named()
    {
        using var repo = new FakeRepo("0.1.0.10");
        repo.Build("-NoBump").ExitCode.ShouldBe(0);
        Directory.Delete(repo.VersionFolder("0.1.0.10"), recursive: true);

        var result = repo.Build("-NoBump", before: "$env:FAKE_LINK_STAYS = '1'");

        result.ExitCode.ShouldBe(1);
        result.Output.ShouldContain($"Could not remove the link {repo.CurrentLink}");
        result.Output.ShouldContain("build.cmd -NoBump");
    }

    [Theory]
    [InlineData("CodeSwitchX")]
    [InlineData("CodeSwitchX-478")]
    public void A_clone_under_the_stable_root_is_not_the_stable_build(string name)
    {
        // With a root such as D:\Repos the current link's place is taken by a clone of this repo, or a worktree has a
        // version folder's name. The Debug build running from there was found as "the stable build", to be closed.
        using var temp = new TempFolder();
        var clone = Directory.CreateDirectory(Path.Combine(temp.Path, name, "bin")).FullName;
        CopyAsNew(Path.Combine(Environment.SystemDirectory, "ping.exe"), Path.Combine(clone, "CodeSwitchX.exe"));
        var start = new ProcessStartInfo(Path.Combine(clone, "CodeSwitchX.exe"), "-n 120 127.0.0.1")
        {
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using var app = Process.Start(start)!;
        try
        {
            var result = Pwsh.RunCommon(
                $"(Get-AppProcess '{clone}').ProcessId; 'by folder'; (Get-AppProcess -AnyVersion -InstallRoot '{temp.Path}').ProcessId; 'by root'");

            Lines(result.Output).ShouldBe([app.Id.ToString(), "by folder", "by root"]);
        }
        finally
        {
            app.Kill();
            app.WaitForExit();
        }
    }

    [Theory]
    [InlineData("", "$env:FAKE_COMMIT = 'def5678'", "now it is on main at def5678")]
    [InlineData("-NoBump", "$env:FAKE_COMMIT = 'def5678'", "now it is on main at def5678")]
    [InlineData("", "$env:FAKE_BRANCH = 'feature/x'", "now it is on feature/x at abc1234")]
    public void A_repo_that_changed_while_the_build_ran_gets_nothing_pushed(string arguments, string change, string message)
    {
        // Another window commits or switches branch during the minutes of a publish. The commit went out with the version,
        // and the version landed on the other branch, while the script said it was pushed to main.
        using var repo = new FakeRepo("0.1.0.10");
        repo.Build("-NoBump").ExitCode.ShouldBe(0);

        var result = repo.Build(arguments, before: $"$env:FAKE_RUNNING_FROM = '{Path.Combine(repo.CurrentLink, "CodeSwitchX.exe")}'; $env:FAKE_DURING_PUBLISH = \"{change.Replace("$", "`$")}\"");

        result.ExitCode.ShouldBe(1, result.Output);
        result.Output.ShouldContain(message);
        repo.Version.ShouldBe("0.1.0.10");
        repo.CurrentLinkTarget.ShouldBe(repo.VersionFolder("0.1.0.10"));
        repo.Calls.ShouldNotContain(call => call.StartsWith("git commit") || call.StartsWith("git push") || call.StartsWith("close "));
    }

    [Fact]
    public void A_branch_started_during_a_build_without_a_bump_does_not_stop_it()
    {
        using var repo = new FakeRepo("0.1.0.10");

        var result = repo.Build("-NoBump", before: "$env:FAKE_DURING_PUBLISH = \"`$env:FAKE_BRANCH = 'feature/x'\"");

        result.ExitCode.ShouldBe(0, result.Output);
    }

    [Fact]
    public void Only_the_version_is_committed()
    {
        // What another window has edited meanwhile stays out of the commit.
        using var repo = new FakeRepo("0.1.0.10");

        repo.Build().ExitCode.ShouldBe(0);

        repo.Calls.Where(call => call.StartsWith("git commit")).ShouldHaveSingleItem().ShouldEndWith("0.1.0.11 -- Directory.Build.props");
    }

    [Fact]
    public void The_SDK_is_the_one_the_repo_names_wherever_the_build_is_started()
    {
        // dotnet looks for global.json from its current folder: started from elsewhere, the newest SDK on the PC built it.
        using var repo = new FakeRepo("0.1.0.10");

        var result = repo.Build("-NoBump", before: $"Set-Location '{repo.Outside}'");

        result.ExitCode.ShouldBe(0, result.Output);
        repo.Calls.Where(call => call.StartsWith("dotnet runs in ")).Distinct().ShouldBe(["dotnet runs in " + repo.Repo]);
    }

    [Fact]
    public void A_missing_SDK_stops_the_build_and_names_the_one_to_install()
    {
        // dotnet.exe alone is not enough: with no SDK that global.json takes, the check still said [ok].
        using var repo = new FakeRepo("0.1.0.10");

        var result = repo.Build("-NoBump", before: "$env:FAKE_SDK_MISSING = '1'");

        result.ExitCode.ShouldBe(1, result.Output);
        result.Output.ShouldContain("10.0.777");
        result.Output.ShouldContain(".\\scripts\\build.cmd -NoBump");
        repo.Calls.ShouldNotContain(call => call.StartsWith("dotnet publish"));
    }

    [Fact]
    public void The_command_to_run_again_gets_its_folder_through_build_cmd()
    {
        // The messages name build.cmd, which hands its arguments on through cmd. The command is taken from a message and
        // run as it stands, in PowerShell and in a Command Prompt: that one does not take single quotes off.
        using var repo = new FakeRepo("0.1.0.10");
        var folder = Path.Combine(repo.Outside, "it's a (test) build");
        repo.AddBuildCmd();
        var failed = repo.Build($"-InstallDir '{folder.Replace("'", "''")}\\'", before: "$env:FAKE_SDK_MISSING = '1'");
        var command = Regex.Match(failed.Output, @"\.\\scripts\\build\.cmd -InstallDir .+").Value.Trim();
        command.ShouldNotBeEmpty(failed.Output);

        var inPowerShell = repo.Run($"$env:CODESWITCHX_BUILD_PAUSE = 'never'; Set-Location '{repo.Repo}'; {command}");
        var built = File.Exists(Path.Combine(folder, "CodeSwitchX.exe"));
        if (built)
        {
            Directory.Delete(folder, recursive: true);
        }

        var inACommandPrompt = Cmd.Run($"/c \"cd /d \"{repo.Repo}\" && {command}\"", ("CODESWITCHX_BUILD_PAUSE", "never"));

        inPowerShell.ExitCode.ShouldBe(0, inPowerShell.Output);
        built.ShouldBeTrue();
        inACommandPrompt.ExitCode.ShouldBe(0, inACommandPrompt.Output);
        File.Exists(Path.Combine(folder, "CodeSwitchX.exe")).ShouldBeTrue();
    }

    [Fact]
    public void A_backslash_before_the_closing_quote_stops_the_build_instead_of_losing_the_switches_behind_it()
    {
        using var repo = new FakeRepo("0.1.0.10");
        repo.AddBuildCmd();

        var result = Cmd.Run($"/c \"cd /d \"{repo.Repo}\" && .\\scripts\\build.cmd -InstallDir \"{repo.Outside}\\a b\\\" -NoShortcut\"", ("CODESWITCHX_BUILD_PAUSE", "never"));

        result.ExitCode.ShouldBe(1, result.Output);
        result.Output.ShouldContain("Leave out the backslash");
        Directory.GetFileSystemEntries(repo.Outside).ShouldBeEmpty();
    }

    [Fact]
    public void Untracked_files_are_asked_for_whatever_git_is_set_to()
    {
        // status.showUntrackedFiles=no hides a new file that was never added, and the SDK builds it all the same.
        using var repo = new FakeRepo("0.1.0.10");

        repo.Build("-NoBump").ExitCode.ShouldBe(0);

        repo.Calls.ShouldContain("git status --porcelain --untracked-files=normal");
    }

    [Fact]
    public void A_build_the_running_version_would_not_close_for_is_rebuilt_by_the_next_run()
    {
        // Published, but the running CodeSwitchX did not close: nothing was made current and the version
        // was not bumped. The script says "run the build again; it rebuilds" - so the folder must not
        // count as finished, or that second run would be refused.
        using var repo = new FakeRepo("0.1.0.10");
        var folder = repo.VersionFolder("0.1.0.11");
        var running = $"$env:FAKE_RUNNING_FROM = '{Path.Combine(repo.CurrentLink, "CodeSwitchX.exe")}'";
        var stuck = repo.Build(before: $"{running}; $env:FAKE_CLOSE_RESULT = 'timeout'");
        stuck.ExitCode.ShouldBe(1);
        stuck.Output.ShouldContain("did not close");
        FakeRepo.IsMarkedComplete(folder).ShouldBeFalse();
        repo.CurrentLinkTarget.ShouldBeNull();

        var result = repo.Build(before: running);

        result.ExitCode.ShouldBe(0, result.Output);
        FakeRepo.IsMarkedComplete(folder).ShouldBeTrue();
        repo.Version.ShouldBe("0.1.0.11");
        repo.Calls.ShouldContain("start " + Path.Combine(repo.CurrentLink, "CodeSwitchX.exe"));
    }

    [Fact]
    public void A_step_that_fails_after_the_close_starts_the_closed_version_again()
    {
        // Once the running version is closed, a junction that cannot be made must not end the script with
        // nobody running. The folder never became current, so the next run rebuilds it.
        using var repo = new FakeRepo("0.1.0.10");
        var folder = repo.VersionFolder("0.1.0.11");
        var oldExe = Path.Combine(repo.VersionFolder("0.1.0.10"), "CodeSwitchX.exe");

        var result = repo.Build(before: $"$env:FAKE_RUNNING_FROM = '{oldExe}'; $env:FAKE_LINK_FAILS = '1'");

        result.ExitCode.ShouldBe(1);
        result.Output.ShouldContain("Could not make 0.1.0.11 the current version - the junction could not be made");
        result.Output.ShouldContain("Run the build again");
        repo.Calls.ShouldContain("close " + oldExe);
        repo.Calls.ShouldContain("start " + oldExe);
        FakeRepo.IsMarkedComplete(folder).ShouldBeFalse();
        repo.Version.ShouldBe("0.1.0.10");

        repo.Build().ExitCode.ShouldBe(0);
        FakeRepo.IsMarkedComplete(folder).ShouldBeTrue();
    }

    [Fact]
    public void The_closed_version_is_started_again_from_its_own_folder_not_through_the_link()
    {
        // Started from the Start Menu, the running version reports the link's path. The link step can
        // take the old link away and then fail to make the new one: nothing is at that path any more.
        // The old version's folder is never deleted, so that is where the restart has to come from.
        using var repo = new FakeRepo("0.1.0.10");
        var oldFolder = Directory.CreateDirectory(repo.VersionFolder("0.1.0.10")).FullName;
        File.WriteAllText(Path.Combine(oldFolder, "CodeSwitchX.exe"), "x");

        var result = repo.Build(before:
            $"New-Item -ItemType Junction -Path '{repo.CurrentLink}' -Target '{oldFolder}' | Out-Null; " +
            $"$env:FAKE_RUNNING_FROM = '{Path.Combine(repo.CurrentLink, "CodeSwitchX.exe")}'; $env:FAKE_LINK_FAILS = 'removed'");

        result.ExitCode.ShouldBe(1);
        result.Output.ShouldContain("Could not make 0.1.0.11 the current version");
        repo.CurrentLinkTarget.ShouldBeNull();
        repo.Calls.Where(call => call.StartsWith("start ")).ShouldBe(["start " + Path.Combine(oldFolder, "CodeSwitchX.exe")]);
    }

    [Fact]
    public void A_current_link_that_cannot_be_remade_leaves_the_old_version_current_and_running()
    {
        // The real link step, with only the junction to the new folder refused. The old link is put back,
        // the closed version is started again, and nothing is bumped: the Start Menu entry and the running
        // CodeSwitchX are what they were before the build (#442).
        using var repo = new FakeRepo("0.1.0.10");
        var oldFolder = Directory.CreateDirectory(repo.VersionFolder("0.1.0.10")).FullName;
        File.WriteAllText(Path.Combine(oldFolder, "CodeSwitchX.exe"), "x");

        var result = repo.Build(before:
            $"New-Item -ItemType Junction -Path '{repo.CurrentLink}' -Target '{oldFolder}' | Out-Null; " +
            $"$env:FAKE_RUNNING_FROM = '{Path.Combine(repo.CurrentLink, "CodeSwitchX.exe")}'; " +
            $"$env:FAKE_NO_JUNCTION_TO = '{repo.VersionFolder("0.1.0.11")}'");

        result.ExitCode.ShouldBe(1);
        result.Output.ShouldContain("Could not make 0.1.0.11 the current version - the junction is refused");
        result.Output.ShouldContain("still opens the previous version");
        repo.CurrentLinkTarget.ShouldBe(oldFolder);
        repo.Calls.Where(call => call.StartsWith("start ")).ShouldBe(["start " + Path.Combine(oldFolder, "CodeSwitchX.exe")]);
        FakeRepo.IsMarkedComplete(repo.VersionFolder("0.1.0.11")).ShouldBeFalse();
        repo.Version.ShouldBe("0.1.0.10");
    }

    [Fact]
    public void A_second_process_that_will_not_close_does_not_leave_the_first_one_closed()
    {
        using var repo = new FakeRepo("0.1.0.10");
        var first = Path.Combine(repo.VersionFolder("0.1.0.9"), "CodeSwitchX.exe");
        var second = Path.Combine(repo.VersionFolder("0.1.0.10"), "CodeSwitchX.exe");

        var result = repo.Build(before: $"$env:FAKE_RUNNING_FROM = '{first};{second}'; $env:FAKE_STUCK = '{second}'");

        result.ExitCode.ShouldBe(1);
        result.Output.ShouldContain("did not close");
        result.Output.ShouldContain("was started again from " + first);
        repo.Calls.Where(call => call.StartsWith("start ")).ShouldBe(["start " + first]);
        repo.Version.ShouldBe("0.1.0.10");
    }

    [Fact]
    public void A_new_version_that_will_not_start_does_not_leave_nobody_running()
    {
        // The link has moved and the folder is marked finished, so the hint is to record the version by
        // hand - and the closed version runs again meanwhile.
        using var repo = new FakeRepo("0.1.0.10");
        var oldExe = Path.Combine(repo.VersionFolder("0.1.0.10"), "CodeSwitchX.exe");
        var newExe = Path.Combine(repo.CurrentLink, "CodeSwitchX.exe");

        var result = repo.Build(before: $"$env:FAKE_RUNNING_FROM = '{oldExe}'; $env:FAKE_START_FAILS = '{newExe}'");

        result.ExitCode.ShouldBe(1);
        result.Output.ShouldContain("CodeSwitchX 0.1.0.11 did not start");
        result.Output.ShouldContain("set <Version> to 0.1.0.11");
        repo.Calls.ShouldContain("start " + oldExe);
        repo.Version.ShouldBe("0.1.0.10");
    }

    [Fact]
    public void A_build_whose_clean_stops_half_way_leaves_a_folder_the_next_run_can_clean()
    {
        // build.ps1 itself has to delete the marker last, not only the helper it calls: one file in the
        // folder is held open, the clean stops there, and the next run must still own the folder.
        using var repo = new FakeRepo("0.1.0.10");
        var folder = Path.Combine(repo.Outside, "CodeSwitchX-test");
        repo.Build($"-InstallDir '{folder}'").ExitCode.ShouldBe(0);
        var held = Path.Combine(folder, "zz-held.dll");
        File.WriteAllText(held, "x");

        ScriptResult stopped;
        using (new FileStream(held, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            stopped = repo.Build($"-InstallDir '{folder}' -Clean");
        }

        stopped.ExitCode.ShouldBe(1);
        stopped.Output.ShouldContain("Could not clean");
        File.Exists(Path.Combine(folder, "codeswitchx-install.json")).ShouldBeTrue();
        File.Exists(Path.Combine(folder, "CodeSwitchX.exe")).ShouldBeFalse();

        var result = repo.Build($"-InstallDir '{folder}' -Clean");

        result.ExitCode.ShouldBe(0, result.Output);
        File.Exists(held).ShouldBeFalse();
    }

    [Fact]
    public void A_build_somebody_started_by_hand_before_it_was_current_is_not_cleaned_under_them()
    {
        // The folder is not finished, so the guard would let the next run clean it - and the clean would
        // delete what it can and stop at the locked exe.
        using var repo = new FakeRepo("0.1.0.10");
        var folder = repo.VersionFolder("0.1.0.11");
        var exe = Path.Combine(folder, "CodeSwitchX.exe");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "codeswitchx-install.json"), """{ "app": "CodeSwitchX", "version": "0.1.0.11", "complete": false }""");
        File.WriteAllText(exe, "x");

        var result = repo.Build(before: $"$env:FAKE_RUNNING_FROM = '{exe}'");

        result.ExitCode.ShouldBe(1);
        result.Output.ShouldContain($"CodeSwitchX is running from {folder}");
        File.Exists(exe).ShouldBeTrue();
        repo.Calls.ShouldNotContain(call => call.StartsWith("dotnet publish"));
    }

    [Fact]
    public void A_one_off_build_is_stamped_and_leaves_the_repo_alone()
    {
        using var repo = new FakeRepo("0.1.0.10");
        var folder = Path.Combine(repo.Outside, "CodeSwitchX-test");

        var result = repo.Build($"-InstallDir '{folder}'");

        result.ExitCode.ShouldBe(0, result.Output);
        File.ReadAllText(Path.Combine(folder, "codeswitchx-install.json")).ShouldContain("\"version\": \"0.1.0.10-oneoff.gabc1234\"");
        FakeRepo.IsMarkedComplete(folder).ShouldBeTrue();
        repo.Version.ShouldBe("0.1.0.10");
        repo.Calls.ShouldNotContain(call => call.StartsWith("git commit") || call.StartsWith("git push") || call.StartsWith("shortcut"));
        repo.CurrentLinkTarget.ShouldBeNull();
    }

    [Fact]
    public void A_one_off_build_through_an_alias_of_the_stable_root_is_refused()
    {
        // The folder does not exist yet, so there is no marker to read: only the real path can tell that
        // this one-off would land in the stable root, under the next stable version's name.
        using var repo = new FakeRepo("0.1.0.10");
        var alias = Path.Combine(repo.Outside, "alias");

        var result = repo.Build(
            $"-InstallDir '{Path.Combine(alias, "CodeSwitchX-0.1.0.11")}'",
            before: $"New-Item -ItemType Junction -Path '{alias}' -Target '{repo.Root}' | Out-Null");

        result.ExitCode.ShouldBe(1);
        result.Output.ShouldContain("must be outside the stable root");
        Directory.Exists(repo.VersionFolder("0.1.0.11")).ShouldBeFalse();
    }

    [Fact]
    public void A_one_off_build_never_cleans_a_stable_folder()
    {
        using var repo = new FakeRepo("0.1.0.10");
        var folder = Directory.CreateDirectory(Path.Combine(repo.Outside, "looks-like-a-test-folder")).FullName;
        File.WriteAllText(Path.Combine(folder, "codeswitchx-install.json"), """{ "app": "CodeSwitchX", "version": "0.1.0.10", "complete": true }""");
        File.WriteAllText(Path.Combine(folder, "CodeSwitchX.exe"), "x");

        var result = repo.Build($"-InstallDir '{folder}' -Clean");

        result.ExitCode.ShouldBe(1);
        result.Output.ShouldContain("not a one-off CodeSwitchX build");
        File.Exists(Path.Combine(folder, "CodeSwitchX.exe")).ShouldBeTrue();
    }

    [Fact]
    public void A_good_build_does_not_wait_for_a_key_unless_Explorer_started_it()
    {
        // PowerShell, Git Bash, a VS Code task and a CI step all run a .cmd as cmd /c "<path>", exactly as
        // a double click does. Their window stays open, or nobody is there - and a caller that leaves stdin
        // open would wait for ever. This test process is such a caller. -? is a quick success.
        var result = Cmd.Run($"/c \"\"{BuildCmd}\" -?\"");

        result.ExitCode.ShouldBe(0);
        result.Output.ShouldNotContain(PauseLine);
    }

    [Fact]
    public void A_failed_build_waits_for_a_key()
    {
        // -Part takes four values; anything else stops PowerShell before build.ps1 runs a line.
        var result = Cmd.Run($"/c \"\"{BuildCmd}\" -Part nonsense\"");

        result.ExitCode.ShouldNotBe(0);
        result.Output.ShouldContain(PauseLine);
    }

    [Theory]
    [InlineData("always", "-?", true)]
    [InlineData("never", "-Part nonsense", false)]
    [InlineData("never ", "-Part nonsense", false)]
    [InlineData(" Always", "-?", true)]
    public void The_wait_can_be_forced_or_switched_off(string setting, string arguments, bool waits)
    {
        // "always" is what a double click amounts to; "never" is for a caller that must not hang. The
        // space is what "set CODESWITCHX_BUILD_PAUSE=never && build.cmd" stores at the end of the value.
        var result = Cmd.Run($"/c \"\"{BuildCmd}\" {arguments}\"", ("CODESWITCHX_BUILD_PAUSE", setting));

        result.Output.Contains(PauseLine).ShouldBe(waits);
    }

    [Fact]
    public void A_setting_that_is_neither_word_is_ignored_out_loud()
    {
        var result = Cmd.Run($"/c \"\"{BuildCmd}\" -Part nonsense\"", ("CODESWITCHX_BUILD_PAUSE", "off"));

        result.Output.ShouldContain("neither never nor always");
        result.Output.ShouldContain(PauseLine);
    }

    [Theory]
    [InlineData("/c", true, 0)]
    [InlineData("/c", false, 1)]
    [InlineData("/k", true, 1)]
    public void Started_by_Explorer_means_a_cmd_slash_c_whose_parent_is_Explorer(string cmdSwitch, bool parentIsTheStarter, int expected)
    {
        // A test cannot have Explorer as its parent, so the helper is told to look for this test process
        // instead. The chain is a double click's: helper, cmd /c "<file>", starter. cmd /k is an open
        // Command Prompt, which runs a typed .cmd inside itself: Explorer's child too, but no double click.
        using var temp = new TempFolder();
        using var self = Process.GetCurrentProcess();
        var starter = parentIsTheStarter ? Path.GetFileName(self.MainModule!.FileName) : "somebody-else.exe";
        var wrapper = Path.Combine(temp.Path, "wrapper.cmd");
        File.WriteAllText(
            wrapper,
            $"@pwsh -NoProfile -ExecutionPolicy Bypass -File \"{Path.Combine(Pwsh.ScriptsFolder, "_started-by-explorer.ps1")}\" -StarterName \"{starter}\"\r\n" +
            "@echo result=%ERRORLEVEL%\r\n");

        var result = Cmd.Run($"{cmdSwitch} \"\"{wrapper}\"\"");

        result.Output.ShouldContain($"result={expected}");
    }

    [Fact]
    public void No_file_of_the_fake_repo_looks_old_however_old_the_scripts_are()
    {
        // Storage Sense takes what looks old out of Temp: a copied build.ps1 can be gone before pwsh starts it (#524). The
        // old date is set here: in a fresh checkout the real scripts are new, and nothing would be tested. Half a day is
        // enough to tell the dates apart and too little for Storage Sense, which counts in days.
        using var temp = new TempFolder();
        foreach (var script in Directory.GetFiles(Pwsh.ScriptsFolder))
        {
            var old = Path.Combine(temp.Path, Path.GetFileName(script));
            File.Copy(script, old);
            File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddHours(-12));
        }

        using var repo = new FakeRepo("0.1.0.10", temp.Path);
        repo.AddBuildCmd();

        var files = new DirectoryInfo(repo.Repo).GetFiles("*", SearchOption.AllDirectories);
        string[] copied = ["build.ps1", "stop.ps1", "build.cmd"];
        copied.Except(files.Select(file => file.Name)).ShouldBeEmpty();
        files.Where(file => file.LastWriteTimeUtc < DateTime.UtcNow.AddHours(-6)).Select(file => file.Name).ShouldBeEmpty();
    }

    private static string[] Lines(string output) =>
        output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static string BuildCmd => Path.Combine(Pwsh.ScriptsFolder, "build.cmd");

    /// <summary>
    /// Copies a file into a test's folder. A copy keeps the date of its original, and Windows' Storage Sense deletes what
    /// looks old from Temp, also while a test runs: the copy gets the date of now (#524).
    /// </summary>
    private static void CopyAsNew(string source, string target)
    {
        File.Copy(source, target);
        File.SetLastWriteTimeUtc(target, DateTime.UtcNow);
    }

    private sealed record ScriptResult(int ExitCode, string Output);

    /// <summary>
    /// A throwaway copy of the scripts in a repo-shaped folder, with a stable root of its own. The copy of
    /// _common.ps1 ends with fakes for everything that reaches outside that folder: git, the SDK, the Start
    /// Menu shortcut, and finding, closing and starting CodeSwitchX. build.ps1 is the real file.
    /// </summary>
    private sealed class FakeRepo : IDisposable
    {
        private readonly TempFolder _temp = new();

        /// <summary>Every script comes from here, never straight from the real folder: the test with old scripts sees it then.</summary>
        private readonly string _source;


        /// <param name="version">The version the repo starts with.</param>
        /// <param name="source">The folder the scripts are taken from; this repo's own when left out.</param>
        public FakeRepo(string version, string? source = null)
        {
            _source = source ?? Pwsh.ScriptsFolder;
            Root = Directory.CreateDirectory(Path.Combine(_temp.Path, "stable")).FullName;
            Outside = Directory.CreateDirectory(Path.Combine(_temp.Path, "builds")).FullName;
            var scripts = Directory.CreateDirectory(Path.Combine(Repo, "scripts")).FullName;
            CopyAsNew(Path.Combine(_source, "build.ps1"), Path.Combine(scripts, "build.ps1"));
            CopyAsNew(Path.Combine(_source, "stop.ps1"), Path.Combine(scripts, "stop.ps1"));
            // The root is put in where the script names its default, so what the script makes of it runs too. The variable
            // gets a name of this test's own: on a PC that has the real one set, the build would go to the real stable root.
            var common = Replaced(File.ReadAllText(Path.Combine(_source, "_common.ps1")), @"= 'E:\StableVersion'", $"= '{Root}'");
            common = Replaced(common, "= 'STABLE_VERSION_ROOT'", $"= '{RootVariable}'");
            // What is saved for the user is stood in for: a test must not write to this PC's own environment variables.
            common = Replaced(common, "[Environment]::GetEnvironmentVariable($Variable, 'User')", "[Environment]::GetEnvironmentVariable(\"saved_$Variable\")");
            File.WriteAllText(Path.Combine(scripts, "_common.ps1"), common + Fakes);
            var project = Directory.CreateDirectory(Path.Combine(Repo, "src", "CodeSwitchX.UI")).FullName;
            File.WriteAllText(Path.Combine(project, "CodeSwitchX.UI.csproj"), "<Project />");
            File.WriteAllText(Path.Combine(Repo, "global.json"), "{ \"sdk\": { \"version\": \"10.0.777\" } }");
            Version = version;
        }

        /// <summary>The environment variable this repo's scripts read the stable root from.</summary>
        public string RootVariable { get; } = "CSX_TEST_ROOT_" + Guid.NewGuid().ToString("N");

        /// <summary>Looks for running CodeSwitchX processes for real. Nothing is closed for real: Stop-AppProcess stays the fake.</summary>
        public bool RealProcessLookup { get; init; }

        private string Lookup => RealProcessLookup ? "$env:REAL_PROCESS_LOOKUP = '1'\n" : "";

        /// <summary>For a run's "before": the user has this stable root saved.</summary>
        public string SavedRoot(string folder) => $"$env:saved_{RootVariable} = '{folder}'";

        /// <summary>A default this test could not take out would be the real stable root: no build then.</summary>
        private static string Replaced(string text, string old, string replacement)
        {
            Regex.Count(text, Regex.Escape(old)).ShouldBe(1, $"_common.ps1 no longer says {old}");
            return text.Replace(old, replacement);
        }

        public string Repo => Path.Combine(_temp.Path, "repo");

        private string Log => Path.Combine(_temp.Path, "calls.log");

        private string Props => Path.Combine(Repo, "Directory.Build.props");

        /// <summary>The stable root: what E:\StableVersion is on the real machine.</summary>
        public string Root { get; }

        /// <summary>A folder outside both the repo and the stable root, for one-off builds.</summary>
        public string Outside { get; }

        public string CurrentLink => Path.Combine(Root, "CodeSwitchX");

        public string? CurrentLinkTarget => new DirectoryInfo(CurrentLink).LinkTarget;

        public string[] Calls => File.Exists(Log) ? File.ReadAllLines(Log) : [];

        public string Version
        {
            get => Regex.Match(File.ReadAllText(Props), "<Version>([^<]+)</Version>").Groups[1].Value;
            set => File.WriteAllText(Props, $"<Project>\r\n  <PropertyGroup>\r\n    <Version>{value}</Version>\r\n  </PropertyGroup>\r\n</Project>\r\n");
        }

        public string VersionFolder(string version) => Path.Combine(Root, $"CodeSwitchX-{version}");

        public static bool IsMarkedComplete(string folder) =>
            Regex.IsMatch(File.ReadAllText(Path.Combine(folder, "codeswitchx-install.json")), "\"complete\":\\s*true");

        /// <summary>Runs the real build.ps1 against this repo. <paramref name="before"/> sets the fakes' switches.</summary>
        public ScriptResult Build(string arguments = "", string before = "") =>
            Run($"{Lookup}{before}\n& '{Path.Combine(Repo, "scripts", "build.ps1")}' {arguments}");

        /// <summary>Runs the real stop.ps1 against this repo's stable root.</summary>
        public ScriptResult Stop(string arguments = "", string before = "") =>
            Run($"{Lookup}{before}\n& '{Path.Combine(Repo, "scripts", "stop.ps1")}' {arguments}");

        /// <summary>Puts build.cmd beside the scripts, for a test that starts the build through it.</summary>
        public void AddBuildCmd() => CopyAsNew(Path.Combine(_source, "build.cmd"), Path.Combine(Repo, "scripts", "build.cmd"));

        public ScriptResult Run(string script) => Pwsh.Run(script);

        /// <summary>Runs <paramref name="command"/> after this repo's _common.ps1.</summary>
        public ScriptResult RunCommon(string command, string before = "") =>
            Pwsh.Run($"{before}\n. '{Path.Combine(Repo, "scripts", "_common.ps1")}'\n{command}");

        public void Dispose() => _temp.Dispose();

        private string Fakes => $$"""


            # --- test fakes: nothing below reaches outside the test's own folder ---
            function Write-FakeCall { param([string]$Line) Add-Content -LiteralPath '{{Log}}' -Value $Line }
            function git {
                $global:LASTEXITCODE = 0
                $rest = @($args | Select-Object -Skip 2)
                Write-FakeCall "git $($rest -join ' ')"
                switch ($rest[0]) {
                    'rev-parse' { if ($rest -notcontains '--abbrev-ref') { if ($env:FAKE_COMMIT) { $env:FAKE_COMMIT } else { 'abc1234' } } elseif ($env:FAKE_BRANCH) { $env:FAKE_BRANCH } else { 'main' } }
                    'status'    { if ($env:FAKE_DIRTY) { '?? src/New.cs' } }
                    'rev-list'  { if ($env:FAKE_BEHIND) { "0`t2" } else { "0`t0" } }
                    'fetch'     { if ($env:FAKE_FETCH_FAILS) { $global:LASTEXITCODE = 1 } }
                    'push'      { if ($env:FAKE_PUSH_FAILS) { $global:LASTEXITCODE = 1 } }
                }
            }
            function dotnet {
                $global:LASTEXITCODE = 0
                Write-FakeCall "dotnet runs in $((Get-Location).ProviderPath)"
                if ($args[0] -eq '--version') {
                    if ($env:FAKE_SDK_MISSING) { $global:LASTEXITCODE = 155; return }
                    return '10.0.0-fake'
                }
                Write-FakeCall "dotnet $($args[0]) $(Split-Path -Leaf $args[1]) $($args[-1])"
                $out = $args[[array]::IndexOf($args, '--output') + 1]
                foreach ($file in $AppExeName, 'relay\csx-hook.exe', 'chathost\CodeSwitchX.ChatHost.exe' | Where-Object { $_ -ne $env:FAKE_LEFT_OUT }) {
                    New-Item -ItemType File -Path (Join-Path $out $file) -Force | Out-Null
                }
                if ($env:FAKE_PUBLISH_FAILS) { $global:LASTEXITCODE = 1 }
                if ($env:FAKE_DURING_PUBLISH) { Invoke-Expression $env:FAKE_DURING_PUBLISH }
            }
            function Write-StartMenuShortcut { param([string]$InstallDir) Write-FakeCall "shortcut $InstallDir"; return 'fake.lnk' }
            if ($env:FAKE_LINK_STAYS) {
                function Remove-DirectoryLink {
                    param([string]$Path)
                    if ((Split-Path -Leaf $Path) -eq $AppName) { throw 'the link is held' }
                    [System.IO.Directory]::Delete($Path, $false)
                }
            }
            if (-not $env:REAL_PROCESS_LOOKUP) {
            function Get-AppProcess {
                param([string]$InstallDir, [switch]$AnyVersion, [string]$InstallRoot)
                if (-not $env:FAKE_RUNNING_FROM) { return @() }
                $id = 4241
                return @($env:FAKE_RUNNING_FROM -split ';' | ForEach-Object { $id++; [pscustomobject]@{ ProcessId = $id; ExecutablePath = $_ } } |
                    Where-Object { $AnyVersion -or $_.ExecutablePath -ieq (Join-Path (Resolve-FullPath $InstallDir) $AppExeName) })
            }
            function Get-OtherAppProcess {
                if ($env:FAKE_OTHER_FROM) { return @([pscustomobject]@{ ProcessId = 4299; ExecutablePath = $env:FAKE_OTHER_FROM }) }
                return @()
            }
            }
            function Stop-AppProcess {
                param($Process)
                Write-FakeCall "close $($Process.ExecutablePath)"
                if ($env:FAKE_STUCK -eq $Process.ExecutablePath) { return 'timeout' }
                if ($env:FAKE_CLOSE_RESULT) { return $env:FAKE_CLOSE_RESULT }
                return 'closed'
            }
            function Start-App {
                param([string]$ExePath)
                if ($env:FAKE_START_FAILS -eq $ExePath) { throw 'the exe is held by a scanner' }
                Write-FakeCall "start $ExePath"
                return [pscustomobject]@{ Id = 4243 }
            }
            if ($env:FAKE_LINK_FAILS) {
                function Set-CurrentLink {
                    param([string]$InstallRoot, [string]$Target)
                    if ($env:FAKE_LINK_FAILS -eq 'removed') { Remove-DirectoryLink (Get-CurrentLinkPath $InstallRoot) }
                    throw 'the junction could not be made'
                }
            }
            if ($env:FAKE_NO_JUNCTION_TO) {
                # The real Set-CurrentLink runs; only its junction to this one folder is refused.
                function New-Item {
                    if ($args -contains 'Junction' -and $args -contains $env:FAKE_NO_JUNCTION_TO) { throw 'the junction is refused' }
                    Microsoft.PowerShell.Management\New-Item @args
                }
            }

            """;
    }

    private static class Cmd
    {
        public static ScriptResult Run(string arguments, params (string Name, string Value)[] environment) =>
            Shell.Run("cmd.exe", arguments, stdin: "", environment);
    }

    private static class Pwsh
    {
        public static string ScriptsFolder { get; } = Path.Combine(FindRepoRoot(), "scripts");

        /// <summary>Runs <paramref name="command"/> after dot-sourcing _common.ps1, as build.ps1 does.</summary>
        public static ScriptResult RunCommon(string command) =>
            Run($". '{Path.Combine(ScriptsFolder, "_common.ps1")}'\n{command}");

        /// <summary>
        /// An error PowerShell itself raised ends the script with 99: fed through stdin, the lines after the error still ran and
        /// ended with 0, so a script that broke down looked like one that worked. Stdin runs a block at the empty line after it.
        /// </summary>
        public static ScriptResult Run(string script) =>
            Shell.Run("pwsh", "-NoProfile -NonInteractive -Command -", $"try {{\n{script}\n}} catch {{ $_ | Out-String; exit 99 }}\n\nexit $LASTEXITCODE\n");

        /// <summary>
        /// The test output can be anywhere - -p:BaseOutputPath is how a build dodges a DLL the running app
        /// holds - so when it is not under the repo, this source file's own path is asked instead.
        /// </summary>
        private static string FindRepoRoot([CallerFilePath] string thisFile = "")
        {
            foreach (var start in new[] { AppContext.BaseDirectory, Path.GetDirectoryName(thisFile) })
            {
                for (var directory = start is null ? null : new DirectoryInfo(start); directory is not null; directory = directory.Parent)
                {
                    if (File.Exists(Path.Combine(directory.FullName, "CodeSwitchX.slnx")))
                    {
                        return directory.FullName;
                    }
                }
            }

            throw new InvalidOperationException("CodeSwitchX.slnx not found above the test output or above this source file.");
        }
    }

    private static class Shell
    {
        private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(2);

        public static ScriptResult Run(string fileName, string arguments, string stdin, params (string Name, string Value)[] environment)
        {
            var start = new ProcessStartInfo(fileName, arguments)
            {
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            foreach (var (name, value) in environment)
            {
                start.Environment[name] = value;
            }

            using var process = Process.Start(start)!;
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            process.StandardInput.Write(stdin);
            process.StandardInput.Close();

            // A script that waits - a pause reading a console, a real git asking for a login - would
            // otherwise hang the whole test run with nothing to say which test it was.
            if (!process.WaitForExit(Timeout))
            {
                process.Kill(entireProcessTree: true);
                Task.WaitAll([stdout, stderr], TimeSpan.FromSeconds(10));
                var soFar = stdout.IsCompleted && stderr.IsCompleted ? stdout.Result + stderr.Result : "(not readable)";
                throw new TimeoutException($"{fileName} did not finish within {Timeout.TotalSeconds:0} s and was killed. Output so far:\n{soFar}");
            }

            return new ScriptResult(process.ExitCode, stdout.Result + stderr.Result);
        }
    }

    private sealed class TempFolder : IDisposable
    {
        public string Path { get; } = Directory.CreateDirectory(
            System.IO.Path.Combine(System.IO.Path.GetTempPath(), "CodeSwitchX.BuildScriptTests-" + Guid.NewGuid())).FullName;

        public void Dispose()
        {
            try
            {
                RemoveLinks(new DirectoryInfo(Path));
                Directory.Delete(Path, recursive: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // Best-effort cleanup: a lingering handle must not fail the suite.
            }
        }

        /// <summary>A recursive delete refuses a junction, so each one is taken out first - the link, never its target.</summary>
        private static void RemoveLinks(DirectoryInfo folder)
        {
            foreach (var child in folder.EnumerateDirectories())
            {
                if (child.Attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    child.Delete();
                }
                else
                {
                    RemoveLinks(child);
                }
            }
        }
    }
}
