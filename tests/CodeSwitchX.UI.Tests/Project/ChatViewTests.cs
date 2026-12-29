using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using CodeSwitchX.Chats;
using CodeSwitchX.Tests;
using CodeSwitchX.UI.Infrastructure;
using CodeSwitchX.UI.Project;
using CodeSwitchX.UI.Tests.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace CodeSwitchX.UI.Tests.Project;

/// <summary>The conversation as it scrolls (#516): what the user reads stays where it is, whatever comes above or below it.</summary>
[Collection(KeyboardFocusCollection.Name)]
public sealed class ChatViewTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "csx-view-" + Guid.NewGuid().ToString("N"));
    private readonly string _path;

    public ChatViewTests()
    {
        Directory.CreateDirectory(_folder);
        _path = Path.Combine(_folder, "s1.jsonl");
    }

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private void Write(params IEnumerable<string> lines) => File.AppendAllLines(_path, lines);

    /// <summary>Prompts, answers of uneven height, steps and code, as a conversation has them.</summary>
    private static IEnumerable<string> Talk(int from, int count) => Enumerable.Range(from, count).Select(i => (i % 4) switch
    {
        0 => Lines.Prompt("Please do thing " + i, "u" + i),
        1 => Lines.Bash("t" + i, "dotnet build " + i),
        2 => Lines.Answer(string.Join("\n\n", Enumerable.Repeat($"Answer {i} goes on for a while, so that it takes more than one line of the view to be read.", 1 + (i % 7))), "a" + i),
        _ => Lines.Answer($"```\ncode {i}\nmore\n```\n\n- one\n- two", "a" + i),
    });

    private sealed class Here(Dispatcher dispatcher) : IUiDispatcher
    {
        public void Post(Action action) => dispatcher.BeginInvoke(action);

        public void Post<T>(Action<T> action, T state) => dispatcher.BeginInvoke(() => action(state));
    }

    /// <summary>The view at 800 by 600 in a window nobody sees.</summary>
    private sealed class Rig : IDisposable
    {
        private readonly HwndSource _window;

        public Rig(string path, int pageBytes = 4 * 1024 * 1024)
        {
            Chat = new ChatViewModel("s1", new ConversationFile(path, pageBytes), _ => false, new Here(Dispatcher.CurrentDispatcher), Time, NullLogger<ChatViewModel>.Instance);
            View = new ChatView { Width = 800, Height = 600, DataContext = Chat };
            _window = KeyboardFocusCollection.NewWindow(View);
            _ = Chat.LoadAsync(CancellationToken.None);
        }

        public FakeTimeProvider Time { get; } = new(DateTimeOffset.UnixEpoch);
        public ChatViewModel Chat { get; }
        public ChatView View { get; }

        public bool IsAtEnd => View.Scroller.ScrollableHeight > 0 && View.Scroller.VerticalOffset >= View.Scroller.ScrollableHeight - 2;

        /// <summary>The first item in view and how far its top is from the view's.</summary>
        public (string Id, double Top) First()
        {
            View.UpdateLayout();
            foreach (var item in Chat.Items)
            {
                if (View.List.ItemContainerGenerator.ContainerFromItem(item) is FrameworkElement { IsVisible: true } shown)
                {
                    var top = shown.TransformToAncestor(View.Scroller).Transform(default).Y;
                    if (top + shown.ActualHeight > 0 && top < View.Scroller.ViewportHeight)
                    {
                        return (item.Id, top);
                    }
                }
            }

            throw new InvalidOperationException("nothing is in view");
        }

        /// <summary>How far one notch of the wheel moves the text.</summary>
        public double Notch => SystemParameters.WheelScrollLines * 16;

        public double TopOf(string id) => ((FrameworkElement)View.List.ItemContainerGenerator.ContainerFromItem(Chat.Items.First(i => i.Id == id)))
            .TransformToAncestor(View.Scroller).Transform(default).Y;

        /// <summary>Until everything that was started has come to rest.</summary>
        public static void Settle()
        {
            for (var i = 0; i < 3; i++)
            {
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            }
        }

        public void TickUntil(Func<bool> condition) => StaThread.PumpUntil(() =>
        {
            Time.Advance(ChatViewModel.LookInterval);
            return condition();
        });

        public void Wheel(int notches)
        {
            for (var i = 0; i < Math.Abs(notches); i++)
            {
                View.Scroller.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, 120 * Math.Sign(notches)) { RoutedEvent = UIElement.MouseWheelEvent });
                Settle();
            }
        }

        /// <summary>The key as it comes to the element that has the keyboard; whether anyone took it before that element would.</summary>
        public bool Press(UIElement on, Key key, KeyboardDevice? keyboard = null)
        {
            KeyEventArgs Args(RoutedEvent e) => new(keyboard ?? new Keys(), _window, Environment.TickCount, key) { RoutedEvent = e };
            var preview = Args(UIElement.PreviewKeyDownEvent);
            on.RaiseEvent(preview);
            if (!preview.Handled && on == View.Scroller)
            {
                on.RaiseEvent(Args(UIElement.KeyDownEvent));
            }

            Settle();
            return preview.Handled;
        }

        public void Drag(ScrollEventType type)
        {
            var bar = Of<ScrollBar>(View.Scroller).First(b => b.Orientation == Orientation.Vertical && b.TemplatedParent == View.Scroller);
            bar.RaiseEvent(new ScrollEventArgs(type, bar.Value) { RoutedEvent = ScrollBar.ScrollEvent });
            Settle();
        }

        public bool IsBuilt(string id) => View.List.ItemContainerGenerator.ContainerFromItem(Chat.Items.First(i => i.Id == id)) is FrameworkElement { IsVisible: true };

        /// <summary>A click on what opens and closes the item.</summary>
        public void Click(string id)
        {
            var item = Chat.Items.First(i => i.Id == id);
            var button = Of<Button>(View.List.ItemContainerGenerator.ContainerFromItem(item)).First(b => b.Command == item.ToggleCommand);
            ((System.Windows.Automation.Provider.IInvokeProvider)new System.Windows.Automation.Peers.ButtonAutomationPeer(button)).Invoke();
            Settle();
        }

        public void Dispose()
        {
            Chat.Dispose();
            _window.Dispose();
        }
    }

    [Fact]
    public Task A_chat_opens_at_its_end_and_follows_it() => StaThread.RunAsync(() =>
    {
        Write(Talk(0, 120));
        using var rig = new Rig(_path);
        StaThread.PumpUntil(() => rig.Chat.Items.Count == 120);
        Rig.Settle();
        rig.IsAtEnd.ShouldBeTrue();

        Write(Talk(120, 10));
        rig.TickUntil(() => rig.Chat.Items.Count == 130);
        Rig.Settle();

        rig.IsAtEnd.ShouldBeTrue();
        rig.View.NewMessages.Visibility.ShouldBe(Visibility.Collapsed);
    });

    /// <summary>
    /// #530: a prompt's card stands below the conversation, and takes of its height while it is open. As it goes WPF moves the view up, and learns meanwhile that
    /// what is above is taller than it guessed: seen on screen in a chat of few items, tall answers first, then short steps, and a question.
    /// </summary>
    [Fact]
    public Task At_the_end_it_stays_there_as_a_card_comes_and_goes() => StaThread.RunAsync(() =>
    {
        const string Sentence = "The light sits where the lens gathers it, and goes out to sea in one beam. ";
        for (var steps = 1; steps <= 8; steps++)
        {
            File.Delete(_path);
            Write(Lines.Prompt("How does an oil lamp work?", "u1"), Lines.Answer($"**Short:** it burns.\n\n## Oil\n\n{string.Concat(Enumerable.Repeat(Sentence, 11))}\n\n## Child\n\n{Sentence}", "a1"),
                Lines.Prompt("And a lighthouse?", "u2"), Lines.Answer(string.Join("\n\n", Enumerable.Repeat(string.Concat(Enumerable.Repeat(Sentence, 5)), 5)), "a2"));
            Write(Enumerable.Range(0, steps).SelectMany(i => (string[])[Lines.Prompt("Run it", $"r{i}"), Lines.Bash($"t{i}", "dotnet test")]));
            Write(Lines.Prompt("Ask me", "u3"), Lines.Tool("q1", "AskUserQuestion", new { questions = new[] { new { question = "Which colour?", options = new[] { new { label = "Red" }, new { label = "Blue" }, new { label = "Green" } } } } }));
            using var rig = new Rig(_path);
            rig.View.Width = 1570;
            rig.View.Height = 915;
            StaThread.PumpUntil(() => rig.Chat.Items.Count > 0);
            Rig.Settle();

            foreach (var height in (double[])[620, 915, 640, 878, 680, 915])
            {
                rig.View.Height = height;
                rig.View.UpdateLayout();
                Rig.Settle();
                (rig.View.Scroller.ScrollableHeight - rig.View.Scroller.VerticalOffset).ShouldBeLessThanOrEqualTo(2, $"{steps} steps, {height} high");
            }

            rig.View.NewMessages.Visibility.ShouldBe(Visibility.Collapsed);
        }
    });

    [Fact]
    public Task Scrolled_up_it_goes_to_the_end_when_the_user_writes() => StaThread.RunAsync(() =>
    {
        Write(Talk(0, 120));
        using var rig = new Rig(_path);
        rig.TickUntil(() => rig.IsAtEnd);
        rig.Wheel(6);
        rig.IsAtEnd.ShouldBeFalse();

        rig.Chat.ShowEnd();
        Rig.Settle();

        rig.IsAtEnd.ShouldBeTrue();
    });

    [Fact]
    public Task Scrolled_up_the_text_stays_as_the_chat_writes_on() => StaThread.RunAsync(() =>
    {
        Write(Talk(0, 120));
        using var rig = new Rig(_path);
        StaThread.PumpUntil(() => rig.Chat.Items.Count == 120);
        Rig.Settle();
        rig.Wheel(12);
        rig.IsAtEnd.ShouldBeFalse();
        var (id, top) = rig.First();

        Write(Talk(120, 10));
        rig.TickUntil(() => rig.Chat.Items.Count == 130);
        Rig.Settle();

        rig.First().Id.ShouldBe(id);
        rig.First().Top.ShouldBe(top, 1);
        rig.View.NewMessages.Visibility.ShouldBe(Visibility.Visible);

        rig.View.NewMessages.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Rig.Settle();
        rig.IsAtEnd.ShouldBeTrue();
        rig.View.NewMessages.Visibility.ShouldBe(Visibility.Collapsed);
    });

    /// <summary>#530: the answer is drawn as it is written.</summary>
    [Fact]
    public Task Scrolled_up_the_text_stays_as_the_answer_grows() => StaThread.RunAsync(() =>
    {
        Write(Talk(0, 120));
        using var rig = new Rig(_path);
        StaThread.PumpUntil(() => rig.Chat.Items.Count == 120);
        Rig.Settle();
        Grow(3);
        rig.IsAtEnd.ShouldBeTrue("at the end it is followed");

        rig.Wheel(12);
        var (id, top) = rig.First();
        Grow(40);
        Write(Lines.Answer(string.Join("\n\n", Enumerable.Repeat("word", 40)), "live-1"));
        rig.Chat.ShowLive("", "live-1");
        StaThread.PumpUntil(() => rig.Chat.Shows("live-1#0"));
        Rig.Settle();

        rig.First().Id.ShouldBe(id);
        rig.First().Top.ShouldBe(top, 1);
        rig.Chat.Items.Count.ShouldBe(121);

        void Grow(int words)
        {
            for (var i = 1; i <= words; i++)
            {
                rig.Chat.ShowLive(string.Join("\n\n", Enumerable.Repeat("word", i)), null);
                Rig.Settle();
            }
        }
    });

    [Fact]
    public Task Older_items_leave_the_text_where_it_is() => StaThread.RunAsync(() =>
    {
        Write(Talk(0, 400));
        using var rig = new Rig(_path, pageBytes: 16 * 1024);
        StaThread.PumpUntil(() => rig.Chat.Items.Count > 0);
        Rig.Settle();
        var before = rig.Chat.Items.Count;
        rig.Chat.HasOlder.ShouldBeTrue();
        rig.View.LoadsOlder = false; // by hand below, to know what stood in view just before
        for (var i = 0; i < 400 && rig.View.Scroller.VerticalOffset > 200; i++)
        {
            rig.Wheel(1);
        }

        var (id, top) = rig.First();

        _ = rig.Chat.LoadOlderAsync();
        StaThread.PumpUntil(() => rig.Chat.Items.Count > before);
        Rig.Settle();

        rig.First().Id.ShouldBe(id);
        rig.First().Top.ShouldBe(top, 1);
    });

    [Fact]
    public Task Scrolling_up_brings_the_whole_conversation() => StaThread.RunAsync(() =>
    {
        Write(Talk(0, 160));
        using var rig = new Rig(_path, pageBytes: 8 * 1024);
        StaThread.PumpUntil(() => rig.Chat.Items.Count > 0);

        StaThread.PumpUntil(() =>
        {
            rig.View.Scroller.ScrollToVerticalOffset(rig.View.Scroller.VerticalOffset - 400);
            Rig.Settle();
            return !rig.Chat.HasOlder && rig.View.Scroller.VerticalOffset == 0;
        });

        rig.Chat.Items.Count.ShouldBe(160);
        rig.First().Id.ShouldStartWith("u0");
    });

    /// <summary>The first notch up must hold, though the items above turn out taller than WPF guessed.</summary>
    [Fact]
    public Task Each_notch_of_the_wheel_moves_the_text_by_as_much() => StaThread.RunAsync(() =>
    {
        Write(Talk(0, 120));
        using var rig = new Rig(_path);
        StaThread.PumpUntil(() => rig.Chat.Items.Count == 120);
        Rig.Settle();

        for (var i = 0; i < 40; i++)
        {
            var (id, top) = rig.First();
            rig.Wheel(1);
            rig.TopOf(id).ShouldBe(top + rig.Notch, 1, $"notch {i}");
        }
    });

    [Fact]
    public Task Another_chat_is_shown_at_its_end() => StaThread.RunAsync(() =>
    {
        Write(Talk(0, 120));
        using var rig = new Rig(_path);
        StaThread.PumpUntil(() => rig.Chat.Items.Count == 120);
        Rig.Settle();
        rig.Wheel(12);

        using var other = new ChatViewModel("s2", new ConversationFile(_path), _ => false, new Here(Dispatcher.CurrentDispatcher), rig.Time, NullLogger<ChatViewModel>.Instance);
        rig.View.DataContext = other;
        _ = other.LoadAsync(CancellationToken.None);
        StaThread.PumpUntil(() => other.Items.Count == 120);
        Rig.Settle();

        rig.IsAtEnd.ShouldBeTrue();
    });

    /// <summary>An answer's text takes the wheel for itself, unless it is handed on.</summary>
    [Fact]
    public Task The_wheel_scrolls_the_conversation_over_an_answer_too() => StaThread.RunAsync(() =>
    {
        Write(Talk(0, 120));
        using var rig = new Rig(_path);
        StaThread.PumpUntil(() => rig.Chat.Items.Count == 120);
        Rig.Settle();
        var answer = Of<RichTextBox>(rig.View).First();
        var (id, top) = rig.First();

        answer.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, 120) { RoutedEvent = UIElement.PreviewMouseWheelEvent });
        Rig.Settle();

        rig.TopOf(id).ShouldBe(top + rig.Notch, 1);
        rig.IsAtEnd.ShouldBeFalse();
    });

    [Fact]
    public Task Each_kind_of_item_shows_its_words() => StaThread.RunAsync(() =>
    {
        Write(Lines.Prompt("my words"), Lines.Answer("its **answer**"), Lines.Bash("t1", "dotnet build", "Build it"), Lines.Result("t1", "0 errors"),
            Lines.Compacted(100_000, 9_000));
        using var rig = new Rig(_path);
        StaThread.PumpUntil(() => rig.Chat.Items.Count == 4);
        Rig.Settle();

        var texts = Of<TextBlock>(rig.View).Where(t => t.IsVisible).Select(t => t.Text).Concat(Of<TextBox>(rig.View).Where(t => t.IsVisible).Select(t => t.Text)).ToList();
        texts.ShouldContain("my words");
        texts.ShouldContain("Bash");
        texts.ShouldContain(t => t.Contains("Build it"));
        texts.ShouldNotContain("0 errors", "only on a click");
        var document = Of<RichTextBox>(rig.View).ShouldHaveSingleItem().Document;
        new TextRange(document.ContentStart, document.ContentEnd).Text.Trim().ShouldBe("its answer");

        rig.Chat.Items[2].ToggleCommand.Execute(null);
        Rig.Settle();
        Of<TextBox>(rig.View).Where(t => t.IsVisible).Select(t => t.Text).ShouldContain("0 errors");
    });

    [Fact]
    public Task Without_a_chat_it_says_nothing() => StaThread.RunAsync(() =>
    {
        var view = new ChatView { Width = 800, Height = 600 };
        using var window = KeyboardFocusCollection.NewWindow(view);
        Rig.Settle();

        Of<TextBlock>(view).Where(t => t.IsVisible).Select(t => t.Text).ShouldBeEmpty();
    });

    private static IEnumerable<T> Of<T>(DependencyObject under)
        where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(under); i++)
        {
            var child = VisualTreeHelper.GetChild(under, i);
            if (child is T found)
            {
                yield return found;
            }

            foreach (var within in Of<T>(child))
            {
                yield return within;
            }
        }
    }

    /// <summary>A click into a text gives it the keyboard, and it would keep the keys for a caret that nobody sees.</summary>
    [Fact]
    public Task The_keys_scroll_the_conversation_from_within_a_text_too() => StaThread.RunAsync(() =>
    {
        Write(Talk(0, 120));
        using var rig = new Rig(_path);
        StaThread.PumpUntil(() => rig.Chat.Items.Count == 120);
        Rig.Settle();
        var answer = Of<RichTextBox>(rig.View).First();
        var (id, top) = rig.First();

        rig.Press(answer, Key.Up).ShouldBeTrue();
        rig.TopOf(id).ShouldBe(top + 16, 1);
        rig.Press(answer, Key.Down).ShouldBeTrue();
        rig.TopOf(id).ShouldBe(top, 1);

        rig.Press(answer, Key.PageUp).ShouldBeTrue();
        rig.IsAtEnd.ShouldBeFalse();
        rig.Press(Of<RichTextBox>(rig.View).First(), Key.PageDown).ShouldBeTrue();
        rig.IsAtEnd.ShouldBeTrue();

        rig.Press(Of<RichTextBox>(rig.View).First(), Key.Left).ShouldBeFalse("the text's own");
    });

    /// <summary>The bar tells of its end after the scroll that came of it, or before.</summary>
    [Fact]
    public Task Dragged_back_to_the_end_it_follows_again() => StaThread.RunAsync(() =>
    {
        Write(Talk(0, 120));
        using var rig = new Rig(_path);
        StaThread.PumpUntil(() => rig.Chat.Items.Count == 120);
        Rig.Settle();
        rig.Wheel(12);

        rig.Drag(ScrollEventType.ThumbTrack);
        rig.View.Scroller.ScrollToEnd();
        Rig.Settle();
        rig.IsAtEnd.ShouldBeTrue();
        rig.Drag(ScrollEventType.EndScroll);
        Write(Talk(120, 10));
        rig.TickUntil(() => rig.Chat.Items.Count == 130);
        Rig.Settle();

        rig.IsAtEnd.ShouldBeTrue();
        rig.View.NewMessages.Visibility.ShouldBe(Visibility.Collapsed);
    });

    [Theory]
    [InlineData("the arrow down of the bar")]
    [InlineData("Home without Ctrl, which moves nothing")]
    [InlineData("Page down")]
    public Task At_the_end_what_does_not_leave_it_goes_on_following(string what) => StaThread.RunAsync(() =>
    {
        Write(Talk(0, 120));
        using var rig = new Rig(_path);
        StaThread.PumpUntil(() => rig.Chat.Items.Count == 120);
        Rig.Settle();

        switch (what[0])
        {
            case 't':
                rig.Drag(ScrollEventType.SmallIncrement);
                break;
            case 'H':
                rig.Press(rig.View.Scroller, Key.Home);
                break;
            default:
                rig.Press(rig.View.Scroller, Key.PageDown);
                break;
        }

        Write(Talk(120, 10));
        rig.TickUntil(() => rig.Chat.Items.Count == 130);
        Rig.Settle();

        rig.IsAtEnd.ShouldBeTrue();
    });

    /// <summary>A short chat cannot be scrolled up: nobody left its end.</summary>
    [Fact]
    public Task A_chat_that_fits_the_view_follows_once_it_does_not() => StaThread.RunAsync(() =>
    {
        Write(Talk(0, 3));
        using var rig = new Rig(_path);
        StaThread.PumpUntil(() => rig.Chat.Items.Count == 3);
        Rig.Settle();
        rig.Wheel(2);
        rig.Press(rig.View.Scroller, Key.PageUp);

        Write(Talk(3, 60));
        rig.TickUntil(() => rig.Chat.Items.Count == 63);
        Rig.Settle();

        rig.IsAtEnd.ShouldBeTrue();
    });

    private static IEnumerable<string> LongStep(string id) =>
        [Lines.Bash(id, "dotnet test"), Lines.Result(id, string.Join('\n', Enumerable.Range(0, 100).Select(i => $"line {i}")))];

    private static IEnumerable<string> LongChange(string id, int lines) =>
        [Lines.Tool(id, "Write", new { file_path = @"C:\repo\Lamp.cs", content = "x" }),
            Lines.Result(id, "done", toolUseResult: new { content = string.Join('\n', Enumerable.Range(0, lines).Select(i => $"line {i}")), structuredPatch = Array.Empty<object>() })];

    [Fact]
    public Task What_the_user_opens_at_the_end_stays_where_they_clicked() => StaThread.RunAsync(() =>
    {
        Write([.. Talk(0, 120), .. LongStep("long")]);
        using var rig = new Rig(_path);
        StaThread.PumpUntil(() => rig.Chat.Items.Count == 121);
        Rig.Settle();
        var top = rig.TopOf("long");

        rig.Click("long");
        rig.Chat.Items[^1].IsExpanded.ShouldBeTrue();
        rig.TopOf("long").ShouldBe(top, 1);
        rig.IsAtEnd.ShouldBeFalse();

        rig.Click("long");
        rig.IsAtEnd.ShouldBeTrue();
        Write(Talk(120, 10));
        rig.TickUntil(() => rig.Chat.Items.Count == 131);
        Rig.Settle();
        rig.IsAtEnd.ShouldBeTrue("closed again, the user is at the end as before");
    });

    /// <summary>The button that closes a long change stands below it, far from its beginning.</summary>
    [Fact]
    public Task A_long_change_closed_from_its_foot_is_still_in_view() => StaThread.RunAsync(() =>
    {
        Write([.. Talk(0, 60), .. LongChange("long", 300), .. Talk(60, 60)]);
        using var rig = new Rig(_path);
        StaThread.PumpUntil(() => rig.Chat.Items.Count == 121);
        Rig.Settle();
        for (var i = 0; i < 200 && !(rig.IsBuilt("long") && rig.TopOf("long") > 0); i++)
        {
            rig.Wheel(1);
        }

        var top = rig.TopOf("long");
        rig.Click("long");
        rig.TopOf("long").ShouldBe(top, 1);

        rig.View.Scroller.ScrollToVerticalOffset(rig.View.Scroller.VerticalOffset + 4300); // near its foot
        Rig.Settle();
        rig.TopOf("long").ShouldBeLessThan(-1000);
        rig.Click("long");

        rig.TopOf("long").ShouldBe(0, 1);
    });

    [Fact]
    public Task Back_at_the_end_by_closing_an_item_nothing_new_is_announced() => StaThread.RunAsync(() =>
    {
        Write([.. Talk(0, 120), .. LongStep("long")]);
        using var rig = new Rig(_path);
        StaThread.PumpUntil(() => rig.Chat.Items.Count == 121);
        Rig.Settle();
        rig.Click("long");
        rig.Wheel(-6);
        Write(Lines.Prompt("next", "next"));
        rig.TickUntil(() => rig.Chat.Items.Count == 122);
        Rig.Settle();
        rig.View.NewMessages.Visibility.ShouldBe(Visibility.Visible);

        rig.Click("long");

        rig.IsAtEnd.ShouldBeTrue();
        rig.View.NewMessages.Visibility.ShouldBe(Visibility.Collapsed);
    });

    /// <summary>With Shift the keys mark text, and the view stays.</summary>
    [Theory]
    [InlineData(Key.Up)]
    [InlineData(Key.PageUp)]
    public Task Marking_text_at_the_end_goes_on_following(Key key) => StaThread.RunAsync(() =>
    {
        Write(Talk(0, 120));
        using var rig = new Rig(_path);
        StaThread.PumpUntil(() => rig.Chat.Items.Count == 120);
        Rig.Settle();

        rig.Press(Of<RichTextBox>(rig.View).First(), key, new Keys(held: Key.LeftShift)).ShouldBeFalse("the text's own");
        Write(Talk(120, 10));
        rig.TickUntil(() => rig.Chat.Items.Count == 130);
        Rig.Settle();

        rig.IsAtEnd.ShouldBeTrue();
    });

    /// <summary>A keyboard with only this key held. The real one is not asked: whoever types on this PC meanwhile may hold Shift.</summary>
    private sealed class Keys(Key held = Key.None) : KeyboardDevice(InputManager.Current)
    {
        protected override KeyStates GetKeyStatesFromSystem(Key key) => key == held ? KeyStates.Down : KeyStates.None;
    }

    /// <summary>#517: Raven shows a place; it comes to the middle and stays there while the chat writes on.</summary>
    [Theory]
    [InlineData("u40")]
    [InlineData("u116")] // near the end
    public Task Pointing_stops_the_view_from_following(string prompt) => StaThread.RunAsync(() =>
    {
        Write(Talk(0, 120));
        using var rig = new Rig(_path);
        StaThread.PumpUntil(() => rig.Chat.Items.Count == 120);
        Rig.Settle();
        var item = rig.Chat.Items.First(i => i.Id.StartsWith(prompt, StringComparison.Ordinal));

        var pointing = rig.Chat.PointAtAsync(item.Id, CancellationToken.None);
        StaThread.PumpUntil(() => pointing.IsCompleted);
        Rig.Settle();

        rig.IsBuilt(item.Id).ShouldBeTrue();
        var top = rig.TopOf(item.Id);
        top.ShouldBeInRange(150, 500, "about the middle of the 600 there are");
        Of<Border>(rig.View.List.ItemContainerGenerator.ContainerFromItem(item)).Single(b => b.Name == "Frame").Visibility.ShouldBe(Visibility.Visible);

        Write(Talk(120, 10));
        rig.TickUntil(() => rig.Chat.Items.Count == 130);
        Rig.Settle();
        rig.TopOf(item.Id).ShouldBe(top, 1);
        rig.View.NewMessages.Visibility.ShouldBe(Visibility.Visible);

        rig.Time.Advance(ChatViewModel.PointedFor);
        Rig.Settle();
        Of<Border>(rig.View.List.ItemContainerGenerator.ContainerFromItem(item)).Single(b => b.Name == "Frame").Visibility.ShouldNotBe(Visibility.Visible);
        rig.TopOf(item.Id).ShouldBe(top, 1);
    });

    /// <summary>Taller than the view, it is read from its beginning.</summary>
    [Fact]
    public Task A_tall_item_pointed_at_begins_at_the_top() => StaThread.RunAsync(() =>
    {
        Write([.. Talk(0, 60), .. LongStep("long"), .. Talk(60, 60)]);
        using var rig = new Rig(_path);
        StaThread.PumpUntil(() => rig.Chat.Items.Count == 121);
        Rig.Settle();

        var pointing = rig.Chat.PointAtAsync("long", CancellationToken.None);
        StaThread.PumpUntil(() => pointing.IsCompleted);
        Rig.Settle();

        rig.TopOf("long").ShouldBe(0, 1);
    });

    /// <summary>The view meets a chat that was pointed at before it showed it.</summary>
    [Fact]
    public Task A_chat_pointed_at_before_it_shows_opens_at_that_place() => StaThread.RunAsync(() =>
    {
        Write(Talk(0, 120));
        using var rig = new Rig(_path);
        StaThread.PumpUntil(() => rig.Chat.Items.Count == 120);
        rig.View.DataContext = null;
        Rig.Settle();
        var item = rig.Chat.Items[40];
        var pointing = rig.Chat.PointAtAsync(item.Id, CancellationToken.None);
        StaThread.PumpUntil(() => pointing.IsCompleted);

        rig.View.DataContext = rig.Chat;
        Rig.Settle();

        rig.TopOf(item.Id).ShouldBeInRange(150, 500);
    });

    [Fact]
    public Task A_question_says_where_to_answer_it_unless_its_card_stands_below() => StaThread.RunAsync(() =>
    {
        File.WriteAllLines(_path, [Lines.Prompt("Make it", "u1"), Lines.Tool("t1", "AskUserQuestion", new { questions = new[] { new { question = "Which colour?" } } })]);
        using var rig = new Rig(_path);
        rig.Chat.IsAtWork = true;
        StaThread.PumpUntil(() => rig.Chat.Items.Count == 2);
        bool Says() => Of<TextBlock>(rig.View).Any(t => t.IsVisible && t.Text.StartsWith("Waits for your answer", StringComparison.Ordinal));
        Rig.Settle();
        Says().ShouldBeTrue();

        rig.Chat.IsHosted = true;
        Rig.Settle();
        Says().ShouldBeFalse();
    });
}
