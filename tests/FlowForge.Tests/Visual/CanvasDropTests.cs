using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Platform.Storage;
using FluentAssertions;
using Xunit.Abstractions;

namespace FlowForge.Tests.Visual;

/// <summary>The canvas takes what the library drags and nothing else a desktop can drop on it.</summary>
[Collection(VisualCollection.Name)]
public sealed class CanvasDropTests
{
    private readonly ITestOutputHelper _output;

    public CanvasDropTests(ITestOutputHelper output) => _output = output;

    [AvaloniaTheory]
    [InlineData("text")]
    [InlineData("empty text")]
    [InlineData("file")]
    [InlineData("two folders")]
    public async Task What_names_no_station_changes_nothing(string dropped)
    {
        using var session = VisualSession.Open(_output);
        session.LoadTemplate(VisualSession.WebExportTemplate);
        var before = session.ViewModel.Editor.Nodes.ToList();

        DragDropEffects offered = Drop(session, await DataAsync(session, dropped));

        _output.WriteLine($"[drop] {dropped}: offered={offered} stations={session.ViewModel.Editor.Nodes.Count}");
        offered.Should().Be(DragDropEffects.None, "the pointer says the canvas does not take it");
        session.ViewModel.Editor.Nodes.Should().Equal(before);
        session.ViewModel.Editor.UndoRedo.CanUndo.Should().BeFalse();
    }

    [AvaloniaFact]
    public void Text_that_names_a_station_adds_it()
    {
        using var session = VisualSession.Open(_output);
        session.LoadTemplate(VisualSession.WebExportTemplate);
        int before = session.ViewModel.Editor.Nodes.Count;

        DragDropEffects offered = Drop(session, TextData("Sort"));

        offered.Should().Be(DragDropEffects.Copy);
        session.ViewModel.Editor.Nodes.Should().HaveCount(before + 1);
        session.ViewModel.Editor.Nodes[^1].TypeKey.Should().Be("Sort");
    }

    private static DragDropEffects Drop(VisualSession session, DataTransfer data)
    {
        Point at = session.OpenCanvasPoint();
        DragDropEffects offered = DragDropEffects.Link;
        session.Window.AddHandler(DragDrop.DragOverEvent, (_, e) => offered = e.DragEffects, handledEventsToo: true);
        session.Window.DragDrop(at, RawDragEventType.DragEnter, data, DragDropEffects.Copy, RawInputModifiers.None);
        session.Window.DragDrop(at, RawDragEventType.DragOver, data, DragDropEffects.Copy, RawInputModifiers.None);
        session.Window.DragDrop(at, RawDragEventType.Drop, data, DragDropEffects.Copy, RawInputModifiers.None);
        session.Pump();
        return offered;
    }

    private static async Task<DataTransfer> DataAsync(VisualSession session, string dropped)
    {
        switch (dropped)
        {
            case "text":
                return TextData("holiday photos");
            case "empty text":
                return TextData(string.Empty);
            case "file":
                string file = Path.Combine(session.Temp.Path, "a.txt");
                await File.WriteAllTextAsync(file, "a");
                return FileData((await session.Window.StorageProvider.TryGetFileFromPathAsync(file))!);
            default:
                var folders = new List<IStorageItem>();
                foreach (string name in new[] { "one", "two" })
                {
                    string folder = Directory.CreateDirectory(Path.Combine(session.Temp.Path, name)).FullName;
                    folders.Add((await session.Window.StorageProvider.TryGetFolderFromPathAsync(folder))!);
                }

                return FileData([.. folders]);
        }
    }

    private static DataTransfer TextData(string text)
    {
        var data = new DataTransfer();
        data.Add(DataTransferItem.CreateText(text));
        return data;
    }

    private static DataTransfer FileData(params IStorageItem[] items)
    {
        items.Should().NotContainNulls();
        var data = new DataTransfer();
        foreach (IStorageItem item in items)
        {
            data.Add(DataTransferItem.CreateFile(item));
        }

        return data;
    }
}
