using System.Windows;
using System.Windows.Controls;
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

        rig.View.NewMessages.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        Rig.Settle();
        rig.IsAtEnd.ShouldBeTrue();
        rig.View.NewMessages.Visibility.ShouldBe(Visibility.Collapsed);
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
}
