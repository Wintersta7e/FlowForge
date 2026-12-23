using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using FlowForge.Core.Models;

namespace FlowForge.UI.ViewModels;

/// <summary>
/// The rows of one results tab. They come in as files finish, up to a cap; <see cref="PutInOrder"/> then stands them
/// original by original and shows the first of the whole run, not the first to finish.
/// </summary>
internal sealed class ResultRows : ObservableCollection<FileJobLogEntryViewModel>
{
    private const int MaxRows = 5000;

    // Every file of the run, also those past the cap; let go once the rows are in order.
    private readonly List<(FileJob Job, DateTime EndedAt)> _files = [];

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
    /// Does nothing when they stand in order already.
    /// </summary>
    public void PutInOrder(RunFolders folders)
    {
        (FileJob Job, DateTime EndedAt)[] files = [.. _files];
        _files.Clear();
        _files.TrimExcess();

        // Two sources can find one file, and it is one original all the same.
        var firstFound = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach ((FileJob job, _) in files)
        {
            firstFound[job.OriginalPath] = firstFound.TryGetValue(job.OriginalPath, out int earlier) ? Math.Min(earlier, job.OriginalNumber) : job.OriginalNumber;
        }

        // The errors of the run itself come after its files, so the first rows are the first files.
        int shown = Math.Min(files.Length, MaxRows);
        int[] order = Enumerable.Range(0, files.Length)
            .OrderBy(i => firstFound[files[i].Job.OriginalPath])
            .ThenBy(i => files[i].Job.OutputNumber ?? int.MaxValue)
            .ThenBy(i => files[i].Job.DestinationPath, StringComparer.Ordinal)
            .Take(shown)
            .ToArray();
        if (order.SequenceEqual(Enumerable.Range(0, shown)))
        {
            return;
        }

        FileJobLogEntryViewModel[] rows =
        [
            .. order.Select(i => i < shown ? Items[i] : new FileJobLogEntryViewModel(files[i].Job, folders, files[i].EndedAt)),
            .. Items.Skip(shown),
        ];
        for (int i = 0; i < rows.Length; i++)
        {
            Items[i] = rows[i];
        }

        OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }

    protected override void ClearItems()
    {
        _files.Clear();
        base.ClearItems();
    }
}
