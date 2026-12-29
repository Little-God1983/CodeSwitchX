using System.Windows;
using System.Windows.Controls;
using CodeSwitchX.Chats;
using CodeSwitchX.Core.Messaging;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Workspaces;
using CodeSwitchX.UI.Project;
using CodeSwitchX.UI.Tests.Infrastructure;
using CodeSwitchX.UI.Yard;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace CodeSwitchX.UI.Tests.Project;

/// <summary>"New chat", and the arrow beside it in a project of several folders (#530).</summary>
public sealed class NewChatButtonTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("csx-new-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private NewChatButton Shown(params string[] folders)
    {
        var file = Path.Combine(_folder, "shop.code-workspace");
        File.WriteAllText(file, $$"""{"folders":[{{string.Join(",", folders.Select(f => $$"""{"path":"C:/repo/{{f}}"}"""))}}]}""");
        var hosted = new FakeHostedChats();
        var time = new FakeTimeProvider();
        var ui = new ImmediateDispatcher();
        var project = new ProjectViewModel(id => new ChatViewModel(id, new ConversationFile(() => null), _ => false, ui, time, NullLogger<ChatViewModel>.Instance),
            new ChatAsks(new EventBus(NullLogger<EventBus>.Instance), time), ui, hosted, time: time);
        project.Show(new WorkspaceTileViewModel(new Workspace { Name = "Shop", RootPath = "C:/repo/" + folders[0], WorkspaceFile = file }, null!), null);
        var view = new NewChatButton { DataContext = project };
        view.Measure(new Size(240, 200)); // the width of the chat list
        view.Arrange(new Rect(0, 0, 240, view.DesiredSize.Height));
        view.UpdateLayout();
        return view;
    }

    [Fact]
    public Task One_folder_needs_no_choice() => StaThread.RunAsync(() =>
    {
        var view = Shown("shop");

        view.Start.IsEnabled.ShouldBeTrue();
        view.Choose.Visibility.ShouldBe(Visibility.Collapsed);
        view.DesiredSize.Width.ShouldBeLessThanOrEqualTo(240);
    });

    [Fact]
    public Task Several_folders_are_all_offered_and_start_the_chat_there() => StaThread.RunAsync(() =>
    {
        var view = Shown("shop", "shelf");
        view.Choose.Visibility.ShouldBe(Visibility.Visible);
        (view.Start.ActualWidth + view.Choose.ActualWidth).ShouldBeLessThanOrEqualTo(240);

        var menu = view.FoldersMenu();

        var project = (ProjectViewModel)view.DataContext;
        menu.Items.Cast<MenuItem>().Select(i => (i.Header, i.ToolTip)).ShouldBe([("shop", (object)@"C:\repo\shop"), ("shelf", @"C:\repo\shelf")]);
        var shelf = (MenuItem)menu.Items[1]!;
        shelf.Command.Execute(shelf.CommandParameter);
        project.ChatId.ShouldNotBeNull();
    });
}
