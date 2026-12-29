using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using CodeSwitchX.Chats;
using CodeSwitchX.Chats.Protocol;
using CodeSwitchX.Core.Messaging;
using CodeSwitchX.UI.Project;
using CodeSwitchX.UI.Tests.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace CodeSwitchX.UI.Tests.Project;

/// <summary>The card a chat's prompt is answered on, as it is seen and clicked (#530).</summary>
[Collection(KeyboardFocusCollection.Name)]
public sealed class ChatPromptCardTests
{
    private const string Colour = """
        {"tool_name":"AskUserQuestion","input":{"questions":[{"question":"Which colour?","header":"Colour","options":[{"label":"Red","description":"Warm"},{"label":"Blue"}]}]}}
        """;

    private sealed class Rig : IDisposable
    {
        private readonly HwndSource _window;

        public Rig(string request, bool themed = false)
        {
            Hosted.Put(new HostedChat("a", Guid.NewGuid(), @"C:\lamp", default, FakeHostedChats.Status("a")));
            Hosted.Ask("a", new HostedPrompt("ask-1", "", request, default));
            var prompts = new HostedPrompts(Hosted, new EventBus(NullLogger<EventBus>.Instance), new FakeTimeProvider());
            Prompt = new ChatPromptViewModel(prompts.Open("a").ShouldHaveSingleItem(), prompts, new ImmediateDispatcher());
            View = new ChatPromptCard { DataContext = Prompt, MostHeight = 300 };
            var around = new Grid { Width = 800, Height = 600 };
            if (themed)
            {
#pragma warning disable WPF0001 // the API App.xaml sets the same way; still marked for evaluation
                around.Resources = new Window { ThemeMode = ThemeMode.Dark }.Resources;
#pragma warning restore WPF0001
            }

            around.Children.Add(View);
            _window = KeyboardFocusCollection.NewWindow(around);
            Settle();
        }

        public FakeHostedChats Hosted { get; } = new();

        public ChatPromptViewModel Prompt { get; }

        public ChatPromptCard View { get; }

        /// <summary>All the text that shows, in its order.</summary>
        public IReadOnlyList<string> Texts => [.. Shown<TextBlock>().Select(t => t.Text).Where(t => t.Length > 0)];

        public IEnumerable<T> Shown<T>() where T : FrameworkElement => Below(View).OfType<T>().Where(e => e.IsVisible);

        public void Click(string name)
        {
            var button = Shown<Button>().Single(b => b.Content as string == name || Below(b).OfType<TextBlock>().Any(t => t.Text == name));
            button.IsEnabled.ShouldBeTrue();
            button.Command.Execute(button.CommandParameter);
            Settle();
        }

        public void Enter(TextBox box)
        {
            box.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, _window, Environment.TickCount, Key.Enter) { RoutedEvent = UIElement.PreviewKeyDownEvent });
            Settle();
        }

        public void Settle()
        {
            View.UpdateLayout();
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        }

        public void Dispose() => _window.Dispose();

        private static IEnumerable<DependencyObject> Below(DependencyObject from)
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(from); i++)
            {
                var child = VisualTreeHelper.GetChild(from, i);
                yield return child;
                foreach (var further in Below(child))
                {
                    yield return further;
                }
            }
        }
    }

    [Fact]
    public Task A_question_shows_its_options_and_a_click_answers_it() => StaThread.RunAsync(() =>
    {
        using var rig = new Rig(Colour);
        rig.Texts.ShouldContain("Which colour?");
        rig.Texts.ShouldContain("Warm");
        rig.Shown<Button>().Select(b => b.Content).ShouldNotContain("Allow");

        rig.Click("Blue");

        rig.Hosted.Asked.ShouldHaveSingleItem().ShouldEndWith("""{"Which colour?":"Blue"}}}""");
    });

    [Fact]
    public Task Own_words_are_sent_with_Enter() => StaThread.RunAsync(() =>
    {
        using var rig = new Rig(Colour);
        var box = rig.Shown<TextBox>().ShouldHaveSingleItem();
        rig.Enter(box);
        rig.Hosted.Asked.ShouldBeEmpty("nothing is said yet");

        box.Text = "Green";
        rig.Enter(box);

        rig.Hosted.Asked.ShouldHaveSingleItem().ShouldEndWith("""{"Which colour?":"Green"}}}""");
    });

    [Fact]
    public Task A_permission_shows_what_is_risky_and_is_denied_with_a_reason() => StaThread.RunAsync(() =>
    {
        using var rig = new Rig("""{"tool_name":"Bash","input":{"command":"rm -rf ../other"}}""");
        rig.Texts.ShouldContain("Wants to run a command");
        rig.Texts.ShouldContain("rm -rf ../other");
        rig.Texts.ShouldContain(t => t.StartsWith("Risky: ", StringComparison.Ordinal));

        rig.Shown<TextBox>().ShouldHaveSingleItem().Text = "keep it";
        rig.Click("Deny");

        rig.Hosted.Asked.ShouldHaveSingleItem().ShouldContain("The user denied this: keep it");
    });

    [Fact]
    public Task However_long_the_input_the_buttons_stay_in_sight() => StaThread.RunAsync(() =>
    {
        using var rig = new Rig("""{"tool_name":"Bash","input":{"command":"LINES"}}""".Replace("LINES", string.Concat(Enumerable.Repeat("echo one\\n", 200)), StringComparison.Ordinal));

        rig.View.Frame.ActualHeight.ShouldBeLessThanOrEqualTo(300);
        var allow = rig.Shown<Button>().Single(b => b.Content as string == "Allow");
        (allow.TransformToAncestor(rig.View.Frame).Transform(default).Y + allow.ActualHeight).ShouldBeLessThanOrEqualTo(300);
    });

    /// <summary>The app's theme gives a rich text box a serif font.</summary>
    [Fact]
    public Task A_plan_is_written_in_the_font_of_the_rest() => StaThread.RunAsync(() =>
    {
        using var rig = new Rig("""{"tool_name":"ExitPlanMode","input":{"plan":"Buy it"}}""", themed: true);

        var box = rig.Shown<RichTextBox>().ShouldHaveSingleItem();
        $"{box.FontFamily.Source} {box.Document.FontFamily.Source}".ShouldBe($"{rig.View.FontFamily.Source} {rig.View.FontFamily.Source}");
    });

    [Fact]
    public Task A_plan_is_shown_as_Markdown() => StaThread.RunAsync(() =>
    {
        using var rig = new Rig("""{"tool_name":"ExitPlanMode","input":{"plan":"# Lamp\n\n- buy **it**"}}""");

        var text = rig.Shown<RichTextBox>().ShouldHaveSingleItem().Document;
        new System.Windows.Documents.TextRange(text.ContentStart, text.ContentEnd).Text.ShouldNotContain("**");
        rig.Texts.ShouldContain("Wants to go on with this plan");
    });
}
