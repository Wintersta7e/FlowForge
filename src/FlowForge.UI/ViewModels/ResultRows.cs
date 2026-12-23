using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using FlowForge.Core.Models;

namespace FlowForge.UI.ViewModels;

/// <summary>
/// The rows of one results tab. They come in as files finish, up to a cap; <see cref="PutInOrderAsync"/> then stands them
/// original by original and shows the first of the whole run, not the first to finish.
/// </summary>
internal sealed class ResultRows : ObservableCollection<FileJobLogEntryViewModel>
{
    private const int MaxRows = 5000;

    // Every file of the run, also those past the cap; let go once the rows are in order.
    private List<(FileJob Job, DateTime EndedAt)> _files = [];

    public void AddFile(FileJob job, RunFolders folders)
    {
        DateTime now = DateTime.Now;
        _files.Add((job, now));
        if (Count < MaxRows)
        {
            Add(new FileJobLogEntryViewModel(job, folders, now));
        }
    }

    public void AddRunError(string message)
    {
        if (Count < MaxRows)
        {
            Add(FileJobLogEntryViewModel.ForRunError(message));
        }
    }

    /// <summary>
    /// Orders the files by original and then by output, as one change of the list; what ended the run stays last.
    /// Does nothing when they stand in order already. A long run takes too long to order for the thread that calls, so
    /// only the change itself is made there.
    /// </summary>
    public async Task PutInOrderAsync(RunFolders folders)
    {
        List<(FileJob Job, DateTime EndedAt)> files = _files;
        _files = [];
        if (files.Count == 0 || await Task.Run(() => InOrder(files, folders)) is not { } ordered)
        {
            return;
        }

        FileJobLogEntryViewModel[] rows = [.. ordered.Select(row => row.New ?? Items[row.Arrival]), .. Items.Skip(ordered.Count)];
        for (int i = 0; i < rows.Length; i++)
        {
            Items[i] = rows[i];
        }

        OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }

    // The rows to show, each by its place among the arrivals; one past the cap was never made and is new. Null when
    // they stand in order already.
    private static List<(int Arrival, FileJobLogEntryViewModel? New)>? InOrder(List<(FileJob Job, DateTime EndedAt)> files, RunFolders folders)
    {
        // Two sources can find one file, and it is one original all the same.
        var firstFound = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach ((FileJob job, _) in files)
        {
            firstFound[job.OriginalPath] = firstFound.TryGetValue(job.OriginalPath, out int earlier) ? Math.Min(earlier, job.OriginalNumber) : job.OriginalNumber;
        }

        // The errors of the run itself come after its files, so the first rows are the first files.
        int shown = Math.Min(files.Count, MaxRows);
        int[] order = Enumerable.Range(0, files.Count)
            .OrderBy(i => firstFound[files[i].Job.OriginalPath])
            .ThenBy(i => files[i].Job.OutputNumber ?? int.MaxValue)
            .ThenBy(i => files[i].Job.DestinationPath, StringComparer.Ordinal)
            .Take(shown)
            .ToArray();
        return order.SequenceEqual(Enumerable.Range(0, shown))
            ? null
            : [.. order.Select(i => (i, i < shown ? null : new FileJobLogEntryViewModel(files[i].Job, folders, files[i].EndedAt)))];
    }

    protected override void ClearItems()
    {
        _files.Clear();
        base.ClearItems();
    }
}
