using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Xml.Linq;
using CodeSwitchX.Core.GitHub;
using CodeSwitchX.Core.Workspaces;
using CodeSwitchX.UI.Infrastructure;
using CodeSwitchX.UI.Tests.Infrastructure;
using CodeSwitchX.UI.Yard;
using Shouldly;

namespace CodeSwitchX.UI.Tests.Yard;

/// <summary>#335: GitLineTemplate is shared with Raven's chat header, which never shows the issue and pull request pills.</summary>
public sealed class GitPillsXamlTests
{
    private static GitHubPill Pill(GitHubItemKind kind) =>
        new(new RepoActivity(new GitHubRepo("acme", "SomeRepo"), "me", 3, 3, [], []), kind);

    [Fact]
    public Task The_chat_header_never_shows_pills() => StaThread.RunAsync(() =>
    {
        var line = new GitLine(null, "main", 0, Issues: Pill(GitHubItemKind.Issue), PullRequests: Pill(GitHubItemKind.PullRequest));

        var header = PillButtons(Render(line, tile: false));
        header.Count.ShouldBe(2); // they are in the template, only collapsed
        header.ShouldAllBe(b => !IsShown(b));
        PillButtons(Render(line, tile: true)).Count(IsShown).ShouldBe(2);
    });

    private static RepoActivity Read(int issues = 3, int pullRequests = 3) => new(new GitHubRepo("acme", "SomeRepo"), "me", issues, pullRequests, [], []);

    [Fact]
    public Task A_tile_line_on_github_is_one_button_named_for_the_repository() => StaThread.RunAsync(() =>
    {
        var line = new GitLine(null, "main", 0, Issues: Pill(GitHubItemKind.Issue), PullRequests: Pill(GitHubItemKind.PullRequest), GitHub: Read());

        var button = Descendants<Button>(Render(line, tile: true)).Single(IsLineButton);

        System.Windows.Automation.AutomationProperties.GetName(button).ShouldBe("Open issues and pull requests of SomeRepo");
        new GitLine(null, "main", 0, GitHub: Read(0, 0)).OpenGitHubText.ShouldBe("Open the commit graph of SomeRepo", "where the click goes with nothing open (#441)");
        PillButtons(button).Count(IsShown).ShouldBe(2, "the pills stay, inside the line");
        button.ToolTip.ShouldBeNull("no tooltip above the pills (#335)");
    });

    [Fact]
    public Task A_line_without_github_or_in_ravens_header_is_no_button() => StaThread.RunAsync(() =>
    {
        Descendants<Button>(Render(new GitLine(null, "main", 0), tile: true)).ShouldNotContain(b => IsLineButton(b));
        Descendants<Button>(Render(new GitLine(null, "main", 0, GitHub: Read()), tile: false)).ShouldNotContain(b => IsLineButton(b));
    });

    [Fact]
    public Task A_clickable_line_takes_the_same_room_as_a_plain_one() => StaThread.RunAsync(() =>
    {
        var plain = Render(new GitLine("Folder", "main", 0), tile: true);

        var clickable = Render(new GitLine("Folder", "main", 0, GitHub: Read(0, 0)), tile: true);

        Descendants<Button>(clickable).ShouldContain(b => IsLineButton(b));
        clickable.DesiredSize.ShouldBe(plain.DesiredSize);
    });

    [Fact]
    public Task A_clickable_line_fills_the_line_under_the_app_theme_s_button_style() => StaThread.RunAsync(() =>
    {
        // The Fluent theme's implicit Button style sets HorizontalAlignment Left; the line must still span the whole line, so the
        // pills stay at the right edge and a click anywhere on the line opens the panel (review of #406).
        var themed = new Style(typeof(Button));
        themed.Setters.Add(new Setter(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Left));
        themed.Setters.Add(new Setter(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center));

        var presenter = Render(new GitLine("Folder", "main", 0, Issues: Pill(GitHubItemKind.Issue), GitHub: Read()), tile: true, implicitButton: themed);

        var line = Descendants<Button>(presenter).Single(IsLineButton);
        line.ActualWidth.ShouldBe(presenter.ActualWidth, 0.5);
    });

    [Fact]
    public Task A_changed_pill_on_a_tile_line_on_GitHub_is_a_button_of_its_own() => StaThread.RunAsync(() =>
    {
        // #444: a click on it is the pill's, not the line's, as with the issue and pull request pills.
        var presenter = Render(new GitLine(null, "main", 3, GitHub: Read()), tile: true);

        var pill = Descendants<Button>(presenter).Single(IsChangesPill);
        NothingCollapsed(pill).ShouldBeTrue();
        // The keyboard comes back to it by this name after the panel closes (#446); a rename in App.xaml would send it to the line.
        pill.Name.ShouldBe(GitHubPanelFocus.ChangesPillName);
        Descendants<TextBlock>(pill).Single().Text.ShouldBe("3 changed");
        var own = Descendants<Border>(pill);
        Descendants<Border>(presenter).Where(b => b.Child is TextBlock { Text: "3 changed" } && !own.Contains(b))
            .ShouldAllBe(b => !NothingCollapsed(b), "the plain pill gives way to the button");
    });

    /// <summary>The line's own button (#406), not the "N changed" pill's inside it (#444), which shows the same line.</summary>
    private static bool IsLineButton(Button button) => button.DataContext is GitLine && !IsChangesPill(button);

    private static bool IsChangesPill(Button button) => System.Windows.Automation.AutomationProperties.GetName(button) == "Show the changed files";

    [Fact]
    public Task A_clean_pill_a_line_off_GitHub_and_Ravens_header_keep_the_plain_pill() => StaThread.RunAsync(() =>
    {
        foreach (var (line, tile) in new[] { (new GitLine(null, "main", 0, GitHub: Read()), true), (new GitLine(null, "main", 3), true), (new GitLine(null, "main", 3, GitHub: Read()), false) })
        {
            var presenter = Render(line, tile);

            Descendants<Button>(presenter).Where(IsChangesPill).ShouldAllBe(b => !NothingCollapsed(b));
            ShownPillTexts(presenter).ShouldBe([line.GitStateLabel!]);
        }
    });

    [Fact]
    public Task A_line_without_pills_shows_none_even_on_a_tile() => StaThread.RunAsync(() =>
        PillButtons(Render(new GitLine(null, "main", 0), tile: true)).ShouldAllBe(b => !IsShown(b)));

    /// <summary>The texts of the state and behind pills that show, left to right. Not IsVisible: the presenter hangs in no window.</summary>
    private static List<string> ShownPillTexts(DependencyObject root) =>
        Descendants<Border>(root).Where(b => b.Child is TextBlock && NothingCollapsed(b)).Select(b => ((TextBlock)b.Child).Text).ToList();

    private static bool NothingCollapsed(DependencyObject element)
    {
        for (var node = element; node is not null; node = VisualTreeHelper.GetParent(node))
        {
            if (node is UIElement { Visibility: not Visibility.Visible })
            {
                return false;
            }
        }

        return true;
    }

    [Fact]
    public Task A_running_job_takes_the_place_of_the_state_pills_until_it_ends() => StaThread.RunAsync(() =>
    {
        // #441
        var busy = new GitLineBusy();
        var presenter = Render(new GitLine(null, "main", 3, Issues: Pill(GitHubItemKind.Issue), GitHub: Read(), Behind: new GitBehind(12), Busy: busy), tile: true);
        var job = Descendants<Border>(presenter).Single(b => b.Name == "JobPill");
        var button = Descendants<Button>(presenter).Single(IsLineButton);
        NothingCollapsed(job).ShouldBeFalse();

        busy.JobText = "Merging #405…";

        NothingCollapsed(job).ShouldBeTrue();
        Descendants<TextBlock>(job).Single().Text.ShouldBe("Merging #405…");
        ShownPillTexts(presenter).ShouldBeEmpty();
        NothingCollapsed(Descendants<Button>(presenter).Single(IsChangesPill)).ShouldBeFalse();
        PillButtons(presenter).Count(IsShown).ShouldBe(1, "the issue pill stays");
        System.Windows.Automation.AutomationProperties.GetItemStatus(button).ShouldBe("Merging #405…");

        busy.JobText = null;

        NothingCollapsed(job).ShouldBeFalse();
        ShownPillTexts(presenter).ShouldBe(["3 changed", "12 behind"]);
        System.Windows.Automation.AutomationProperties.GetItemStatus(button).ShouldBeEmpty();
    });

    [Fact]
    public Task A_read_of_GitHub_turns_a_ring_in_the_branch_icons_place_and_moves_nothing() => StaThread.RunAsync(() =>
    {
        // #441
        var busy = new GitLineBusy();
        var presenter = Render(new GitLine("Folder", "main", 0, GitHub: Read(), Busy: busy), tile: true);
        var ring = Descendants<BusyRing>(presenter).Single(r => r.Name == "GitHubRing");
        var icon = Descendants<TextBlock>(presenter).Single(t => t.Text == "\uE9F5");
        var name = Descendants<TextBlock>(presenter).Single(t => t.Text == "Folder");
        var before = name.TranslatePoint(new Point(0, 0), presenter);
        ring.Visibility.ShouldBe(Visibility.Collapsed);

        busy.IsReadingGitHub = true;
        presenter.UpdateLayout();

        ring.Visibility.ShouldBe(Visibility.Visible);
        icon.Visibility.ShouldBe(Visibility.Hidden);
        name.TranslatePoint(new Point(0, 0), presenter).ShouldBe(before);
        ShownPillTexts(presenter).ShouldBe(["clean"]);
    });

    [Fact]
    public Task A_line_with_nothing_to_say_what_runs_shows_neither_ring_nor_job() => StaThread.RunAsync(() =>
    {
        var presenter = Render(new GitLine(null, "main", 0), tile: true);

        Descendants<BusyRing>(presenter).ShouldAllBe(r => !NothingCollapsed(r));
        ShownPillTexts(presenter).ShouldBe(["clean"]);
    });

    [Fact]
    public Task A_line_behind_GitHub_shows_behind_in_place_of_clean() => StaThread.RunAsync(() =>
    {
        var presenter = Render(new GitLine(null, "main", 0, Behind: new GitBehind(12)), tile: true);

        ShownPillTexts(presenter).ShouldBe(["12 behind"]);
        Descendants<Border>(presenter).Single(b => b.Child is TextBlock { Text: "12 behind" }).ToolTip
            .ShouldBe("GitHub's main has 12 commits this checkout lacks. In the Yard, click the line and press Pull main.");
    });

    [Fact]
    public Task A_line_with_changes_that_is_behind_shows_both_pills() => StaThread.RunAsync(() =>
        ShownPillTexts(Render(new GitLine(null, "main", 3, Behind: new GitBehind(12)), tile: true)).ShouldBe(["3 changed", "12 behind"]));

    [Fact]
    public Task A_line_that_is_not_behind_shows_its_state_pill_alone() => StaThread.RunAsync(() =>
    {
        ShownPillTexts(Render(new GitLine(null, "main", 0), tile: true)).ShouldBe(["clean"]);
        ShownPillTexts(Render(new GitLine(null, "main", 3), tile: false)).ShouldBe(["3 changed"]);
    });

    [Fact]
    public Task A_narrow_line_keeps_the_behind_pill_whole() => StaThread.RunAsync(() =>
    {
        var line = new GitLine("AVeryLongFolderNameForARepository", "feature/a-very-long-branch-name", 3,
            Issues: Pill(GitHubItemKind.Issue), PullRequests: Pill(GitHubItemKind.PullRequest), Behind: new GitBehind(120));
        var presenter = Render(line, tile: true, width: 300);

        var behind = Descendants<TextBlock>(presenter).Single(t => t.Text == "120 behind");
        behind.TranslatePoint(new Point(behind.ActualWidth, 0), presenter).X.ShouldBeLessThanOrEqualTo(presenter.ActualWidth + 0.5);
        behind.TranslatePoint(new Point(0, 0), presenter).X.ShouldBeGreaterThan(0);
    });

    [Fact]
    public Task A_line_with_one_kind_shows_that_pill_only() => StaThread.RunAsync(() =>
        PillButtons(Render(new GitLine(null, "main", 0, PullRequests: Pill(GitHubItemKind.PullRequest)), tile: true)).Count(IsShown).ShouldBe(1));

    [Fact]
    public Task A_narrow_line_keeps_its_pills_whole_and_the_names_give_way() => StaThread.RunAsync(() =>
    {
        var line = new GitLine("AVeryLongFolderNameForARepository", "feature/a-very-long-branch-name", 3,
            Issues: Pill(GitHubItemKind.Issue), PullRequests: Pill(GitHubItemKind.PullRequest));
        var presenter = Render(line, tile: true, width: 260);

        var right = presenter.ActualWidth;
        var pills = PillButtons(presenter);
        pills.Count.ShouldBe(2);
        foreach (var pill in pills)
        {
            pill.TranslatePoint(new Point(pill.ActualWidth, 0), presenter).X.ShouldBeLessThanOrEqualTo(right + 0.5);
        }

        var state = Descendants<TextBlock>(presenter).Single(t => t.Text == "3 changed");
        state.TranslatePoint(new Point(state.ActualWidth, 0), presenter).X.ShouldBeLessThanOrEqualTo(right + 0.5);
    });

    [Fact]
    public Task No_tooltip_sits_above_a_pill_but_the_names_and_the_state_pill_keep_theirs() => StaThread.RunAsync(() =>
    {
        var line = new GitLine("Folder", "main", 3, "/work/Folder", Pill(GitHubItemKind.Issue), Pill(GitHubItemKind.PullRequest));
        var presenter = Render(line, tile: true);

        var pills = PillButtons(presenter);
        pills.Count.ShouldBe(2);
        foreach (var pill in pills)
        {
            for (DependencyObject? node = pill; node is not null; node = VisualTreeHelper.GetParent(node))
            {
                (node as FrameworkElement)?.ToolTip.ShouldBeNull();
            }
        }

        Descendants<DockPanel>(presenter).Single().ToolTip.ShouldNotBeNull();
        Descendants<Border>(presenter).Single(b => Descendants<TextBlock>(b).Any(t => t.Text == "3 changed")).ToolTip.ShouldNotBeNull();
    });

    [Theory]
    [InlineData(1, GitHubItemKind.Issue, "1 open issue in SomeRepo")]
    [InlineData(2, GitHubItemKind.Issue, "2 open issues in SomeRepo")]
    [InlineData(1, GitHubItemKind.PullRequest, "1 open pull request in SomeRepo")]
    [InlineData(2, GitHubItemKind.PullRequest, "2 open pull requests in SomeRepo")]
    public void The_pill_name_is_singular_at_one(int count, GitHubItemKind kind, string expected) =>
        new GitHubPill(new RepoActivity(new GitHubRepo("acme", "SomeRepo"), "me", count, count, [], []), kind).AutomationName.ShouldBe(expected);

    /// <summary>The two surfaces a label chip sits on: the list panel and the hover preview.</summary>
    private static readonly Color[] Surfaces = [Color.FromRgb(0x26, 0x26, 0x26), Color.FromRgb(0x26, 0x2B, 0x33)];

    private static Color LabelColor(string? hex, string? part) =>
        ((SolidColorBrush)new GitHubLabelBrushConverter().Convert(hex, typeof(Brush), part, CultureInfo.InvariantCulture)).Color;

    private static double Luminance(Color c)
    {
        static double Channel(byte value)
        {
            var v = value / 255.0;
            return v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
        }

        return (0.2126 * Channel(c.R)) + (0.7152 * Channel(c.G)) + (0.0722 * Channel(c.B));
    }

    private static double Contrast(Color a, Color b)
    {
        var (light, dark) = (Math.Max(Luminance(a), Luminance(b)), Math.Min(Luminance(a), Luminance(b)));
        return (light + 0.05) / (dark + 0.05);
    }

    [Theory]
    [InlineData("000000")]
    [InlineData("1d1d1d")]
    [InlineData("262626")]
    [InlineData("0e2a47")]
    public void Dark_label_text_is_lightened_until_it_reads_on_the_dark_surfaces(string hex)
    {
        var text = LabelColor(hex, "text");

        text.A.ShouldBe((byte)255);
        foreach (var surface in Surfaces)
        {
            Contrast(text, surface).ShouldBeGreaterThanOrEqualTo(4.5);
        }
    }

    [Fact]
    public void A_lightened_label_keeps_its_hue() =>
        LabelColor("0e2a47", "text").ShouldSatisfyAllConditions(
            c => c.B.ShouldBeGreaterThan(c.G),
            c => c.G.ShouldBeGreaterThan(c.R));

    [Theory]
    [InlineData("a2eeef", 0xa2, 0xee, 0xef)]
    [InlineData("ffffff", 0xff, 0xff, 0xff)]
    public void A_light_label_keeps_its_exact_colour_as_text(string hex, byte r, byte g, byte b) =>
        LabelColor(hex, "text").ShouldBe(Color.FromRgb(r, g, b));

    [Theory]
    [InlineData("000000", 0x00)]
    [InlineData("1d1d1d", 0x1d)]
    public void Border_and_tint_stay_on_the_raw_colour(string hex, byte channel)
    {
        LabelColor(hex, "border").ShouldBe(Color.FromArgb(102, channel, channel, channel));
        LabelColor(hex, null).ShouldBe(Color.FromArgb(33, channel, channel, channel));
    }

    [Theory]
    [InlineData("zzzzzz")]
    [InlineData("abc")]
    [InlineData("")]
    [InlineData(null)]
    public void A_bad_colour_gives_the_grey_fallback_for_every_part(string? hex)
    {
        LabelColor(hex, "text").ShouldBe(Colors.Gray);
        LabelColor(hex, "border").ShouldBe(Colors.Gray);
        LabelColor(hex, null).ShouldBe(Colors.Gray);
    }

    private static List<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        var found = new List<T>();
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match)
            {
                found.Add(match);
            }

            found.AddRange(Descendants<T>(child));
        }

        return found;
    }

    /// <summary>App.xaml's resources are not reachable without the application, so they are parsed from the file, as a dictionary (the namespaces name the assembly, as the XAML compiler would).</summary>
    private static ResourceDictionary AppResources() => (ResourceDictionary)XamlReader.Parse(AssemblyQualified(AppResourcesXaml().ToString()));

    /// <summary>The application's resources as markup, for a control whose own markup needs them while it is read.</summary>
    internal static XElement AppResourcesXaml()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "src", "CodeSwitchX.UI", "App.xaml")))
        {
            dir = dir.Parent;
        }

        dir.ShouldNotBeNull();
        XNamespace wpf = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        var app = XDocument.Load(Path.Combine(dir.FullName, "src", "CodeSwitchX.UI", "App.xaml")).Root!;
        return new XElement(wpf + "ResourceDictionary", app.Attributes().Where(a => a.IsNamespaceDeclaration), app.Element(wpf + "Application.Resources")!.Nodes());
    }

    internal static string AssemblyQualified(string xaml) => xaml.Replace("\"clr-namespace:CodeSwitchX.UI.Infrastructure\"", "\"clr-namespace:CodeSwitchX.UI.Infrastructure;assembly=CodeSwitchX\"")
        .Replace("\"clr-namespace:CodeSwitchX.UI.Yard\"", "\"clr-namespace:CodeSwitchX.UI.Yard;assembly=CodeSwitchX\"")
        .Replace("\"clr-namespace:CodeSwitchX.UI.Project\"", "\"clr-namespace:CodeSwitchX.UI.Project;assembly=CodeSwitchX\"");

    private static ContentPresenter Render(GitLine line, bool tile, double width = 400, Style? implicitButton = null)
    {
        var resources = AppResources();
        if (implicitButton is not null)
        {
            resources[typeof(Button)] = implicitButton;
        }

        // a bare presenter: an ItemsControl has no template without the application's theme
        var items = new ContentPresenter { Content = line, ContentTemplate = (DataTemplate)resources["GitLineTemplate"], Width = width };
        items.Resources.MergedDictionaries.Add(resources);
        if (tile)
        {
            GitPills.SetIsShown(items, true);
        }

        items.Measure(new Size(width, 200));
        items.Arrange(new Rect(0, 0, width, 200));
        items.UpdateLayout();
        return items;
    }

    private static List<Button> PillButtons(DependencyObject root)
    {
        var found = new List<Button>();
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is Button { DataContext: GitHubPill } button)
            {
                found.Add(button);
            }

            found.AddRange(PillButtons(child));
        }

        return found;
    }

    /// <summary>Visible as far as the template decides: no window holds the control, so IsVisible is no help.</summary>
    private static bool IsShown(Button button)
    {
        for (DependencyObject? node = button; node is not null; node = VisualTreeHelper.GetParent(node))
        {
            if (node is UIElement { Visibility: not Visibility.Visible })
            {
                return false;
            }
        }

        return true;
    }
}
