using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using FlowForge.Core.Execution;
using FlowForge.Core.Nodes.Base;
using FlowForge.UI.Services;
using FlowForge.UI.UndoRedo;

namespace FlowForge.UI.ViewModels;

public partial class PropertiesViewModel : ViewModelBase
{
    private readonly IDialogService _dialogService;

    [ObservableProperty]
    private string? _selectedNodeTitle;

    [ObservableProperty]
    private bool _hasSelection;

    /// <summary>Molten Works metadata for the selected node (header row).</summary>
    [ObservableProperty]
    private string? _mwCode;

    [ObservableProperty]
    private string? _mwSub;

    /// <summary>What the inspector says in place of fields; null for a step that has some.</summary>
    [ObservableProperty]
    private string? _note;

    [ObservableProperty]
    private Geometry? _mwIconGeometry;

    [ObservableProperty]
    private IBrush? _mwNeonBrush;

    [ObservableProperty]
    private IBrush? _mwBaseBrush;

    public ObservableCollection<ConfigFieldViewModel> Fields { get; } = new();

    /// <summary>True while a box holds text the pipeline did not take.</summary>
    public bool HasRefusedText => Fields.Any(shown => shown.HasError);

    public PropertiesViewModel(IDialogService dialogService)
    {
        _dialogService = dialogService;
    }

    public void LoadNode(PipelineNodeViewModel? node, NodeRegistry registry, Action<IUndoableCommand>? onConfigChanged = null)
    {
        Fields.Clear();
        OnPropertyChanged(nameof(HasRefusedText));

        if (node is null)
        {
            SelectedNodeTitle = null;
            HasSelection = false;
            MwCode = null;
            MwSub = null;
            Note = null;
            MwIconGeometry = null;
            MwNeonBrush = null;
            MwBaseBrush = null;
            return;
        }

        SelectedNodeTitle = node.Title;
        HasSelection = true;
        MwCode = node.MwCode;
        MwSub = node.MwSub;
        Note = MwOpsMap.Get(node.TypeKey).Note;
        MwIconGeometry = node.MwIconGeometry;
        MwNeonBrush = node.MwNeonBrush;
        MwBaseBrush = node.MwBaseBrush;

        IReadOnlyList<ConfigField> schema = registry.GetConfigSchema(node.TypeKey);
        foreach (ConfigField field in schema)
        {
            var shown = new ConfigFieldViewModel(field, node.Config, _dialogService, Changed);
            shown.PropertyChanged += OnFieldPropertyChanged;
            Fields.Add(shown);
        }

        // Whether an empty form is in order depends on the setting above it.
        void Changed(IUndoableCommand command)
        {
            onConfigChanged?.Invoke(command);
            foreach (ConfigFieldViewModel shown in Fields)
            {
                shown.Form?.CheckAgain();
            }
        }
    }

    /// <summary>Puts every box back to what the pipeline holds; false when all of them already show it.</summary>
    public bool DropRefusedText()
    {
        if (!HasRefusedText)
        {
            return false;
        }

        foreach (ConfigFieldViewModel field in Fields)
        {
            field.DropRefusedText();
        }

        return true;
    }

    private void OnFieldPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (string.Equals(e.PropertyName, nameof(ConfigFieldViewModel.HasError), StringComparison.Ordinal))
        {
            OnPropertyChanged(nameof(HasRefusedText));
        }
    }
}
