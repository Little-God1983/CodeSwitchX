using CodeSwitchX.Core.ComfyRegistry;

namespace CodeSwitchX.Core.Tests.ComfyRegistry;

public sealed class ComfyPackTests : IDisposable
{
    private const string Toml = """
        [project]
        name = "acme-pack"
        description = "Nodes by Acme."
        version = "1.17.0" # bumped by hand
        license = { file = "LICENSE" }
        dependencies = [
            "pillow>=10.3.0",
        ]

        [project.urls]
        Repository = "https://github.com/acme/acme-pack"

        [tool.comfy]
        PublisherId = "acme"
        """;

    private readonly string _top = Path.Combine(Path.GetTempPath(), "csx-comfy-" + Guid.NewGuid().ToString("N"));

    public ComfyPackTests() => Directory.CreateDirectory(_top);

    public void Dispose() => Directory.Delete(_top, recursive: true);

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void A_pack_is_read_with_its_name_and_version(string newLine) =>
        ComfyPack.Parse("C:/r", Toml.ReplaceLineEndings(newLine)).ShouldBe(new ComfyPack("C:/r", "acme-pack", "1.17.0"));

    [Fact]
    public void Single_quotes_and_a_comment_after_a_section_are_read() =>
        ComfyPack.Parse("r", "[ project ] # the pack\nname='acme-pack'\n[tool.comfy] # registry").ShouldBe(new ComfyPack("r", "acme-pack", null));

    [Theory]
    [InlineData("[project]\nname = \"acme-pack\"\n")]
    [InlineData("[project]\nname = \"acme-pack\"\n# [tool.comfy]\n")]
    [InlineData("[project]\nname = \"acme-pack\"\ndescription = \"\"\"\n[tool.comfy]\n\"\"\"\n")]
    [InlineData("[project]\nname = \"acme-pack\"\n[tool.comfyui]\n")]
    [InlineData("[tool.comfy]\nname = \"acme-pack\"\n")]
    [InlineData("[project]\nname = \"../acme\"\n[tool.comfy]\n")]
    [InlineData("[project]\nname = \"\"\n[tool.comfy]\n")]
    [InlineData("")]
    public void A_file_that_is_no_pack_for_the_registry_gives_none(string toml) => ComfyPack.Parse("r", toml).ShouldBeNull();

    [Fact]
    public void A_setting_after_a_multi_line_string_is_read() =>
        ComfyPack.Parse("r", "[project]\ndescription = '''\nname = \"wrong\"\n'''\nname = \"acme-pack\"\n[tool.comfy]").ShouldNotBeNull().Name.ShouldBe("acme-pack");

    [Theory]
    [InlineData("[[tool.uv.index]]\nname = \"pytorch-cu124\"")]
    [InlineData("[[ project.authors ]] # people\nname = \"Jane Doe\"")]
    public void A_table_in_a_list_after_the_project_keeps_its_name_to_itself(string table) =>
        ComfyPack.Parse("r", $"[project]\nname = \"acme-pack\"\nversion = \"1.0.0\"\n{table}\n[tool.comfy]\n").ShouldBe(new ComfyPack("r", "acme-pack", "1.0.0"));

    [Fact]
    public void Quotes_in_a_comment_after_a_setting_open_no_string() =>
        ComfyPack.Parse("r", "[project]\nname = \"acme-pack\" # say \"\"\"\n[tool.comfy]\n").ShouldNotBeNull();

    [Fact]
    public void The_file_at_the_top_folder_is_found()
    {
        ComfyPack.Find(_top).ShouldBeNull();

        File.WriteAllText(Path.Combine(_top, "pyproject.toml"), Toml);

        ComfyPack.Find(_top).ShouldBe(new ComfyPack(_top, "acme-pack", "1.17.0"));
    }

    [Fact]
    public void A_held_file_keeps_what_was_known_of_it()
    {
        var file = Path.Combine(_top, "pyproject.toml");
        File.WriteAllText(file, Toml);
        var known = ComfyPack.Find(_top);

        using (new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            ComfyPack.Find(_top, [null, new ComfyPack("C:/other", "other", null), known]).ShouldBe(known);
            ComfyPack.Find(_top).ShouldBeNull();
        }
    }
}
