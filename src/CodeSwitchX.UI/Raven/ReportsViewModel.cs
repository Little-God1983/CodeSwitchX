using System.Collections.ObjectModel;
using System.Globalization;
using CodeSwitchX.Core.Yard;
using CodeSwitchX.UI.Infrastructure;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CodeSwitchX.UI.Raven;

/// <summary>The page "Reports" on Raven's panel (#537), in the place of the talk: the days and weeks to read, the last first, and where one is deleted.</summary>
public sealed partial class ReportsViewModel : ObservableObject
{
    private readonly IDayReports _reports;

    /// <summary>The page is shown, and not the talk.</summary>
    [ObservableProperty] private bool _isOpen;

    /// <summary>What went wrong with the last deletion; null for nothing.</summary>
    [ObservableProperty] private string? _notice;

    public ReportsViewModel(IDayReports reports, IUiDispatcher ui)
    {
        _reports = reports;
        _reports.Changed += () => ui.Post(Show); // for as long as the app runs, as the panel does
        Show();
    }

    public ObservableCollection<ReportItem> Items { get; } = [];

    [RelayCommand]
    private void Toggle() => IsOpen = !IsOpen;

    private const string NoneYet = "No report yet. Raven writes one of every day you worked, after four in the morning, and one of every week.";

    /// <summary>What stands in the page while there is no report.</summary>
    [ObservableProperty]
    private string _empty = NoneYet;

    partial void OnIsOpenChanged(bool value)
    {
        if (!value)
        {
            Notice = null; // one that came once the page was closed is still to be read
        }

        foreach (var item in Items)
        {
            item.IsAsking = false;
        }
    }

    private void Show()
    {
        Empty = _reports.IsUnread ? "The reports could not be read from the database. They are tried again when CodeSwitchX is started again." : NoneYet;
        // Only what changed: a row the user is on keeps the keyboard, and goes on asking.
        List<DayReport> all = [.. _reports.All.Reverse()];
        for (var i = Items.Count - 1; i >= 0; i--)
        {
            if (!all.Exists(r => ReferenceEquals(r, Items[i].Report)))
            {
                Items.RemoveAt(i);
            }
        }

        for (var i = 0; i < all.Count; i++)
        {
            if (i == Items.Count || !ReferenceEquals(Items[i].Report, all[i]))
            {
                Items.Insert(i, new ReportItem(all[i], DeleteAsync));
            }
        }
    }

    private async Task DeleteAsync(ReportItem item)
    {
        Notice = null;
        if (!await _reports.DeleteAsync(item.Report.Span, item.Report.First))
        {
            Notice = $"{item.Title} could not be deleted from the database: it is back when CodeSwitchX is started again. Delete it once more then.";
        }
    }
}

/// <summary>A day or a week on the page.</summary>
public sealed partial class ReportItem(DayReport report, Func<ReportItem, Task> delete) : ObservableObject
{
    /// <summary>"Delete" was clicked: it asks before it does.</summary>
    [ObservableProperty] private bool _isAsking;

    public DayReport Report { get; } = report;

    public bool IsWeek => Report.Span == ReportSpan.Week;

    /// <summary>"Tuesday 29 December", or "Week of 21 December to 27 December".</summary>
    public string Title { get; } = report.Span == ReportSpan.Day ? DayWords.DayOf(report.First)
        : string.Create(CultureInfo.InvariantCulture, $"Week of {report.First:d MMMM} to {report.Last:d MMMM}");

    public string Year { get; } = report.First.Year.ToString(CultureInfo.InvariantCulture);

    public IReadOnlyList<ReportPart> Parts => Report.Parts;

    public string Question => IsWeek ? "The report of this week goes for good. Its days stay." : "This day goes for good: its report, and all that is written down of it.";

    [RelayCommand]
    private void Ask() => IsAsking = true;

    [RelayCommand]
    private void Keep() => IsAsking = false;

    [RelayCommand]
    private Task DeleteAsync() => delete(this);
}
