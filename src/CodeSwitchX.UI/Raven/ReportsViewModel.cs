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

    partial void OnIsOpenChanged(bool value)
    {
        Notice = null;
        foreach (var item in Items)
        {
            item.IsAsking = false;
        }
    }

    private void Show()
    {
        List<ReportItem> kept = [.. Items]; // one the user is about to delete goes on asking
        Items.Clear();
        foreach (var report in _reports.All.Reverse())
        {
            Items.Add(kept.Find(i => ReferenceEquals(i.Report, report)) ?? new ReportItem(report, DeleteAsync));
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
