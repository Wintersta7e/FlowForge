using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using Avalonia;
using CommunityToolkit.Mvvm.Input;
using FlowForge.Core.Execution;
using FlowForge.Core.Pipeline;
using FlowForge.Core.Pipeline.Templates;
using FlowForge.UI.UndoRedo;
using FlowForge.UI.UndoRedo.Commands;
using Microsoft.Extensions.Logging;

namespace FlowForge.UI.ViewModels;

public partial class EditorViewModel : ViewModelBase
{
    private readonly ILogger<EditorViewModel> _logger;
    private readonly NodeRegistry _registry;
    private readonly HashSet<PipelineNodeViewModel> _subscribedNodes = new();
    private Dictionary<PipelineNodeViewModel, Point>? _dragStartPositions;
    private string _graphName = "Untitled Pipeline";
    private bool _validitySuspended;

    private static readonly (string Key, string Fallback)[] CardMarks =
        [("MwMoltenHi", "#ffd080"), ("MwLime", "#c3ff3e"), ("MwPurple", "#b23eff"), ("MwMag", "#ff2e88")];

    // What each station's node said about its settings, and the settings it was asked about.
    private Dictionary<PipelineNodeViewModel, (string Settings, GraphIssue? Refusal)> _settingsChecked = new();

    // What the folder check said when a run was last tried, until its reason has gone.
    private IReadOnlyList<GraphIssue> _folderRefusals = [];

    // The page as opened: a deleted station's targets come back from here with the station.
    private PipelinePage? _openedPage;

    public ObservableCollection<PipelineNodeViewModel> Nodes { get; } = new();
    public bool HasNodes => Nodes.Count > 0;
    public ObservableCollection<PipelineConnectionViewModel> Connections { get; } = new();
    public PipelinePendingConnectionViewModel PendingConnection { get; }
    public UndoRedoManager UndoRedo { get; } = new();

    /// <summary>One card per library template that asks for one, shown on the empty canvas.</summary>
    public IReadOnlyList<TemplateCardViewModel> TemplateCards { get; }

    /// <summary>
    /// Raised when any graph content changes (node config edits, structural changes).
    /// </summary>
    public event EventHandler? GraphChanged;

    /// <summary>
    /// Raised to request the view to execute FitToScreen on the NodifyEditor.
    /// </summary>
    public event EventHandler? FitToScreenRequested;

    public void RequestFitToScreen() => FitToScreenRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>
    /// The pipeline's page, with only the targets whose station is still there; null when it has none, or no question is left.
    /// </summary>
    public PipelinePage? Page { get; private set; }

    private PipelineNodeViewModel? _selectedNode;
    public PipelineNodeViewModel? SelectedNode
    {
        get => _selectedNode;
        set => SetProperty(ref _selectedNode, value);
    }

    public EditorViewModel(ILogger<EditorViewModel> logger, NodeRegistry registry)
    {
        _logger = logger;
        _registry = registry;
        PendingConnection = new PipelinePendingConnectionViewModel(this);
        TemplateCards = BuildTemplateCards();
        Nodes.CollectionChanged += OnNodesCollectionChanged;
        Nodes.CollectionChanged += OnNodesHasNodesChanged;
        Nodes.CollectionChanged += OnNodesGraphChanged;
        Connections.CollectionChanged += OnConnectionsGraphChanged;
        UndoRedo.StateChanged += OnUndoRedoStateChanged;
    }

    // Every config edit, and its undo and redo, passes through the history after mutating the config.
    private void OnUndoRedoStateChanged(object? sender, EventArgs e)
    {
        foreach (PipelineNodeViewModel node in Nodes)
        {
            node.RefreshConfigPreview();
        }

        ShowValidity();
    }

    /// <summary>The check that reads folders. A test puts its own in place to count how often it is asked.</summary>
    internal Func<PipelineGraph, NodeRegistry, IReadOnlyList<GraphIssue>> FolderCheck { get; set; } = FolderPatternCheck.Check;

    /// <summary>
    /// The stations whose node refuses its settings, in the order of the pipeline and in the node's own words. Only a
    /// station whose settings changed since the last call is asked again. No folder is read: what
    /// <see cref="FolderPatternCheck"/> says is added only while a refused run left it on show.
    /// </summary>
    public IReadOnlyList<GraphIssue> SettingRefusals()
    {
        var current = new Dictionary<PipelineNodeViewModel, (string Settings, GraphIssue? Refusal)>();
        foreach (PipelineNodeViewModel node in Nodes)
        {
            string settings = SettingText.Of(node.Config);
            current[node] = _settingsChecked.TryGetValue(node, out (string Settings, GraphIssue? Refusal) last) && string.Equals(last.Settings, settings, StringComparison.Ordinal)
                ? last
                : (settings, NodeConfigCheck.Check(new PipelineGraph { Nodes = [DefinitionOf(node)] }, _registry).SingleOrDefault());
        }

        _settingsChecked = current;
        return [.. Nodes.Select(node => current[node].Refusal).OfType<GraphIssue>(), .. _folderRefusals];
    }

    /// <summary>
    /// Asks the disk whether the folders and the new names go together, for a run about to start, and marks the stations.
    /// Never asked for a mere edit: a network folder that does not answer would hold up the window at every change.
    /// </summary>
    public IReadOnlyList<GraphIssue> CheckFolders()
    {
        _folderRefusals = FolderCheck(BuildGraph(), _registry);
        MarkIssues();
        return _folderRefusals;
    }

    private static List<TemplateCardViewModel> BuildTemplateCards() => PipelineTemplateLibrary.Templates
        .Where(template => template.OnStartScreen)
        .Select((template, i) => new TemplateCardViewModel(
            template.Id,
            string.Create(CultureInfo.InvariantCulture, $"TPL.{i + 1:00}"),
            template.ShortName,
            template.Description,
            template.Graph.Nodes.Count,
            ThemeHelper.GetBrush(CardMarks[i % CardMarks.Length].Key, CardMarks[i % CardMarks.Length].Fallback),
            IsFirst: i == 0))
        .ToList();

    private void OnNodesHasNodesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        OnPropertyChanged(nameof(HasNodes));
    }

    private void OnNodesGraphChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        RefreshPage();
        ShowValidity();
        GraphChanged?.Invoke(this, EventArgs.Empty);
    }

    private void RefreshPage()
    {
        if (_validitySuspended)
        {
            return;
        }

        PipelinePage? page = WithoutMissingTargets(_openedPage);
        if (!ReferenceEquals(page, Page))
        {
            Page = page;
            OnPropertyChanged(nameof(Page));
        }
    }

    private PipelinePage? WithoutMissingTargets(PipelinePage? page)
    {
        var present = Nodes.Select(node => node.Id).ToHashSet();
        if (page is null || page.Questions.All(q => q.Targets.All(t => present.Contains(t.Node))))
        {
            return page;
        }

        var questions = page.Questions
            .Select(q => q with { Targets = q.Targets.Where(t => present.Contains(t.Node)).ToList() })
            .Where(q => q.Targets.Count > 0)
            .ToList();
        return questions.Count > 0 ? page with { Questions = questions } : null;
    }

    private void OnConnectionsGraphChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        ShowValidity();
        GraphChanged?.Invoke(this, EventArgs.Empty);
    }

    public void RaiseGraphChanged()
    {
        ShowValidity();
        GraphChanged?.Invoke(this, EventArgs.Empty);
    }

    // Puts what the graph check and the stations' own settings check report on the nodes and connections they name. Issues naming a
    // connection go to every pipe between its two nodes; issues naming the whole graph are not shown.
    private void ShowValidity()
    {
        if (_validitySuspended)
        {
            return;
        }

        // Asked again only while a refusal is on show, so that it goes once its reason has gone.
        if (_folderRefusals.Count > 0)
        {
            _folderRefusals = FolderCheck(BuildGraph(), _registry);
        }

        MarkIssues();
    }

    private void MarkIssues()
    {
        List<GraphIssue> issues = [.. PipelineGraphValidator.Validate(BuildGraph(), _registry).Issues, .. SettingRefusals()];
        foreach (PipelineNodeViewModel node in Nodes)
        {
            node.ValidationMessage = JoinMessages(issues.Where(i => i.FromNode is null && i.NodeId == node.Id));
        }

        foreach (PipelineConnectionViewModel connection in Connections)
        {
            connection.ValidationMessage = JoinMessages(issues.Where(i =>
                i.FromNode == connection.Source.Node.Id && i.ToNode == connection.Target.Node.Id));
        }
    }

    private static string? JoinMessages(IEnumerable<GraphIssue> issues)
    {
        string joined = string.Join('\n', issues.Select(i => i.Message));
        return joined.Length == 0 ? null : joined;
    }

    private void UnsubscribeAllNodes()
    {
        foreach (PipelineNodeViewModel node in _subscribedNodes)
        {
            node.PropertyChanged -= OnNodePropertyChanged;
        }

        _subscribedNodes.Clear();
    }

    private void OnNodesCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.NewItems is not null)
        {
            foreach (PipelineNodeViewModel node in e.NewItems)
            {
                node.PropertyChanged += OnNodePropertyChanged;
                _subscribedNodes.Add(node);

                // A node put back by undo keeps the selection it was removed with, but that flag
                // was set while it was unsubscribed, so the inspector would not follow it.
                if (node.IsSelected)
                {
                    SelectedNode = node;
                }
            }
        }

        if (e.OldItems is not null)
        {
            foreach (PipelineNodeViewModel node in e.OldItems)
            {
                node.PropertyChanged -= OnNodePropertyChanged;
                _subscribedNodes.Remove(node);
            }
        }

        if (e.Action == NotifyCollectionChangedAction.Reset)
        {
            // Nodes collection is already empty at this point;
            // use _subscribedNodes to unsubscribe from the old nodes
            UnsubscribeAllNodes();
            SelectedNode = null;
        }
    }

    private void OnNodePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (string.Equals(e.PropertyName, nameof(PipelineNodeViewModel.IsSelected), StringComparison.Ordinal) && sender is PipelineNodeViewModel node)
        {
            if (node.IsSelected)
            {
                SelectedNode = node;
            }
            else if (SelectedNode == node)
            {
                SelectedNode = null;
            }
        }
    }

    public void ClearAll()
    {
        _validitySuspended = true;
        try
        {
            UnsubscribeAllNodes();
            Nodes.Clear();
            Connections.Clear();
            SelectedNode = null;
            _graphName = "Untitled Pipeline";
            _openedPage = null;
            _folderRefusals = [];
            UndoRedo.Clear();
        }
        finally
        {
            _validitySuspended = false;
        }

        RefreshPage();
        ShowValidity();
    }

    // The graph is checked once, after every node and connection is in place.
    public int LoadGraph(PipelineGraph graph, NodeRegistry registry)
    {
        _validitySuspended = true;
        int droppedConnections;
        try
        {
            droppedConnections = LoadNodesAndConnections(graph, registry);
        }
        finally
        {
            _validitySuspended = false;
        }

        RefreshPage();
        ShowValidity();
        return droppedConnections;
    }

    private int LoadNodesAndConnections(PipelineGraph graph, NodeRegistry registry)
    {
        // Made before anything is taken away: a step this version does not know throws, and the open pipeline stays.
        var loaded = graph.Nodes.Select(nodeDef => new PipelineNodeViewModel(nodeDef, registry)).ToList();

        UnsubscribeAllNodes();
        Nodes.Clear();
        Connections.Clear();

        _graphName = graph.Name;
        _openedPage = graph.Page;
        _folderRefusals = [];

        int droppedConnections = 0;

        Dictionary<Guid, PipelineNodeViewModel> nodeMap = new();
        foreach (PipelineNodeViewModel nodeVm in loaded)
        {
            nodeMap[nodeVm.Id] = nodeVm;
            Nodes.Add(nodeVm);
        }

        // Create connection VMs
        foreach (Connection conn in graph.Connections)
        {
            if (!nodeMap.TryGetValue(conn.FromNode, out PipelineNodeViewModel? fromNode) ||
                !nodeMap.TryGetValue(conn.ToNode, out PipelineNodeViewModel? toNode))
            {
                _logger.LogWarning("LoadGraph: dropping connection — node not found (From={FromNode}, To={ToNode})",
                    conn.FromNode, conn.ToNode);
                droppedConnections++;
                continue;
            }

            PipelineConnectorViewModel? sourceConnector = fromNode.Output.Count > 0 ? fromNode.Output[0] : null;
            PipelineConnectorViewModel? targetConnector = toNode.Input.Count > 0 ? toNode.Input[0] : null;

            if (sourceConnector is null || targetConnector is null)
            {
                _logger.LogWarning("LoadGraph: dropping connection — missing connector (From={FromType}, To={ToType})",
                    fromNode.TypeKey, toNode.TypeKey);
                droppedConnections++;
                continue;
            }

            sourceConnector.IsConnected = true;
            targetConnector.IsConnected = true;

            Connections.Add(new PipelineConnectionViewModel(sourceConnector, targetConnector));
        }

        UndoRedo.Clear();
        return droppedConnections;
    }

    public PipelineGraph BuildGraph()
    {
        PipelineGraph graph = new()
        {
            Name = _graphName,
            Nodes = new List<NodeDefinition>(),
            Connections = new List<Connection>(),
            Page = Page
        };

        foreach (PipelineNodeViewModel nodeVm in Nodes)
        {
            graph.Nodes.Add(DefinitionOf(nodeVm));
        }

        foreach (PipelineConnectionViewModel connVm in Connections)
        {
            Connection conn = new()
            {
                FromNode = connVm.Source.Node.Id,
                FromPin = "out",
                ToNode = connVm.Target.Node.Id,
                ToPin = "in"
            };
            graph.Connections.Add(conn);
        }

        return graph;
    }

    private static NodeDefinition DefinitionOf(PipelineNodeViewModel node) => new()
    {
        Id = node.Id,
        TypeKey = node.TypeKey,
        Position = new CanvasPosition(node.Location.X, node.Location.Y),
        // A copy: the run configures nodes off the UI thread while the inspector can
        // still edit the node's own dictionary.
        Config = new Dictionary<string, JsonElement>(node.Config, StringComparer.Ordinal),
    };

    public void Undo() => UndoRedo.Undo();
    public void Redo() => UndoRedo.Redo();

    public void AddNode(string typeKey, Point position, NodeRegistry registry)
    {
        NodeDefinition definition = new()
        {
            TypeKey = typeKey,
            Position = new CanvasPosition(position.X, position.Y)
        };

        PipelineNodeViewModel nodeVm = new(definition, registry);
        UndoRedo.Execute(new AddNodeCommand(Nodes, nodeVm));
    }

    public void RemoveSelectedNodes()
    {
        var selected = Nodes.Where(n => n.IsSelected).ToList();
        if (selected.Count == 0)
        {
            return;
        }

        var attachedConnections = Connections
            .Where(c => selected.Contains(c.Source.Node) || selected.Contains(c.Target.Node))
            .ToList();

        UndoRedo.Execute(new RemoveNodesCommand(Nodes, Connections, selected, attachedConnections));
        SelectedNode = null;
    }

    // Alt+click on a port: every pipe on it goes, as one undo step.
    [RelayCommand]
    private void DisconnectConnector(PipelineConnectorViewModel connector)
    {
        var attached = Connections.Where(c => c.Source == connector || c.Target == connector).ToList();
        if (attached.Count == 0)
        {
            return;
        }

        UndoRedo.Execute(new DisconnectCommand(Connections, attached));
    }

    [RelayCommand]
    private void ItemsDragStarted()
    {
        _dragStartPositions = Nodes
            .Where(n => n.IsSelected)
            .ToDictionary(n => n, n => n.Location);
    }

    [RelayCommand]
    private void ItemsDragCompleted()
    {
        if (_dragStartPositions is null)
        {
            return;
        }

        var moves = new List<IUndoableCommand>();
        foreach (KeyValuePair<PipelineNodeViewModel, Point> kvp in _dragStartPositions)
        {
            PipelineNodeViewModel node = kvp.Key;
            Point oldPos = kvp.Value;
            Point newPos = node.Location;

            if (oldPos != newPos)
            {
                moves.Add(new MoveNodeCommand(node, oldPos, newPos));
            }
        }

        if (moves.Count == 1)
        {
            UndoRedo.PushExecuted(moves[0]);
        }
        else if (moves.Count > 1)
        {
            UndoRedo.PushExecuted(new CompositeCommand(moves, $"Move {moves.Count} nodes"));
        }

        _dragStartPositions = null;
    }
}
