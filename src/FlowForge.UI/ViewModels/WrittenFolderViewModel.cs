using Avalonia.Media;

namespace FlowForge.UI.ViewModels;

/// <summary>One output folder on a job's page.</summary>
/// <param name="Name">The folder's own name.</param>
/// <param name="What">What happens to a file on its way there.</param>
/// <param name="Path">The full path, or a line saying that none is chosen.</param>
/// <param name="Mark">The colour of the mark beside it.</param>
public sealed record WrittenFolderViewModel(string Name, string What, string Path, IBrush Mark);
