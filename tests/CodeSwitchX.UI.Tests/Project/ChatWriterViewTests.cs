using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using CodeSwitchX.Chats;
using CodeSwitchX.Chats.Protocol;
using CodeSwitchX.UI.Project;
using CodeSwitchX.UI.Tests.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace CodeSwitchX.UI.Tests.Project;

/// <summary>The box a chat is written to with, as it is typed in (#530).</summary>
[Collection(KeyboardFocusCollection.Name)]
public sealed class ChatWriterViewTests
{
    private sealed class Rig : IDisposable
    {
        private readonly HwndSource _window;
        private readonly ChatViewModel _chat;

        public Rig()
        {
            var (ui, time) = (new ImmediateDispatcher(), new FakeTimeProvider());
            Hosted.Put(new HostedChat("a", Guid.NewGuid(), @"C:\lamp", time.GetUtcNow(), FakeHostedChats.Status("a")));
            _chat = new ChatViewModel("a", new ConversationFile(() => null), _ => false, ui, time, NullLogger<ChatViewModel>.Instance);
            Writer = new ChatWriterViewModel(_chat, Hosted, ui, time);
            View = new ChatWriterView { DataContext = Writer };
            _window = KeyboardFocusCollection.NewWindow(new Grid { Width = 800, Height = 600, Children = { View } });
            Settle();
        }

        public FakeHostedChats Hosted { get; } = new();

        public ChatWriterViewModel Writer { get; }

        public ChatWriterView View { get; }

        /// <summary>Whether the view took the key before the box would.</summary>
        public bool Press(Key key, Key held = Key.None)
        {
            var args = new KeyEventArgs(new Keys(held), _window, Environment.TickCount, key) { RoutedEvent = UIElement.PreviewKeyDownEvent };
            View.Box.RaiseEvent(args);
            Settle();
            return args.Handled;
        }

        public void Settle()
        {
            View.UpdateLayout();
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        }

        public void Dispose()
        {
            Writer.Dispose();
            _chat.Dispose();
            _window.Dispose();
        }
    }

    private sealed class Keys(Key held) : KeyboardDevice(InputManager.Current)
    {
        protected override KeyStates GetKeyStatesFromSystem(Key key) => key == held ? KeyStates.Down : KeyStates.None;
    }

    [Fact]
    public Task Enter_sends_and_Shift_Enter_starts_a_line() => StaThread.RunAsync(() =>
    {
        using var rig = new Rig();
        rig.View.Box.Text = "Brighter";

        rig.Press(Key.Enter, held: Key.LeftShift).ShouldBeFalse("it is the box's: a new line");
        rig.View.Box.AcceptsReturn.ShouldBeTrue();
        rig.Hosted.Asked.ShouldBeEmpty();

        rig.Press(Key.Enter).ShouldBeTrue();
        rig.Hosted.Asked.ShouldBe(["send a: Brighter"]);
        rig.View.Box.Text.ShouldBe("");
    });

    [Fact]
    public Task The_box_grows_with_its_text_and_then_scrolls() => StaThread.RunAsync(() =>
    {
        using var rig = new Rig();
        rig.View.MostHeight = 200;
        rig.Settle();
        var low = rig.View.Box.ActualHeight;

        rig.View.Box.Text = "one\ntwo\nthree\nfour";
        rig.Settle();
        rig.View.Box.ActualHeight.ShouldBeGreaterThan(low);

        rig.View.Box.Text = string.Join('\n', Enumerable.Range(0, 100));
        rig.Settle();
        rig.View.Box.ActualHeight.ShouldBe(200, 1);
    });

    [Fact]
    public Task Stop_and_what_went_wrong_show_when_there_is_any() => StaThread.RunAsync(() =>
    {
        using var rig = new Rig();
        (rig.View.StopButton.IsVisible, rig.View.ProblemText.IsVisible, rig.View.WaitingList.Items.Count).ShouldBe((false, false, 0));

        rig.Hosted.Put(rig.Hosted.Get("a")! with
        {
            Status = FakeHostedChats.Status("a", HostedState.Working) with { Waiting = [new WaitingMessage("m", "Brighter", default)] }, Trouble = "It broke.",
        });
        rig.Settle();

        (rig.View.StopButton.IsVisible, rig.View.ProblemText.IsVisible, rig.View.WaitingList.Items.Count).ShouldBe((true, true, 1));
    });
}
