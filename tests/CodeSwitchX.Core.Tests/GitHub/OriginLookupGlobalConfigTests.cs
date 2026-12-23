using CodeSwitchX.Core.GitHub;
using CodeSwitchX.Core.Tests.Workspaces;

namespace CodeSwitchX.Core.Tests.GitHub;

/// <summary>
/// Tests that change an environment variable of the whole process while a program of theirs runs; they run on their own, after
/// every parallel test (#500). Every git another test starts meanwhile goes by the variable too: a push of the pull tests, to a
/// folder beside them, went out to github.com.
/// </summary>
[CollectionDefinition(nameof(ChangedEnvironmentCollection), DisableParallelization = true)]
public sealed class ChangedEnvironmentCollection;

[Collection(nameof(ChangedEnvironmentCollection))]
public class OriginLookupGlobalConfigTests : RealGitRepos
{
    [Fact]
    public async Task An_origin_from_the_global_config_is_the_origin()
    {
        Directory.CreateDirectory(_root);
        await Git(_root, "init", "-q");
        var global = Path.Combine(_root, "global.config");
        await File.WriteAllTextAsync(global, "[remote \"origin\"]\n\turl = gh:acme/tool\n[url \"https://github.com/\"]\n\tinsteadOf = gh:\n", TestContext.Current.CancellationToken);
        var saved = Environment.GetEnvironmentVariable("GIT_CONFIG_GLOBAL");
        try
        {
            Environment.SetEnvironmentVariable("GIT_CONFIG_GLOBAL", global);

            (await OriginLookup.ReadAsync(_root, TestContext.Current.CancellationToken)).Url!.Trim().ShouldBe("https://github.com/acme/tool");
        }
        finally
        {
            Environment.SetEnvironmentVariable("GIT_CONFIG_GLOBAL", saved);
        }
    }
}
