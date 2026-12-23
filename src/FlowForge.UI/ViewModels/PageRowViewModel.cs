using System.Collections.Generic;

namespace FlowForge.UI.ViewModels;

/// <summary>Questions that stand side by side on a job's page: number boxes in pairs, any other question alone.</summary>
/// <param name="Questions">The questions, left to right.</param>
/// <param name="Columns">How many columns the row has; a single number box still takes only one of two.</param>
public sealed record PageRowViewModel(IReadOnlyList<PageQuestionViewModel> Questions, int Columns);
