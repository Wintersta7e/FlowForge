using System;
using System.Collections.Generic;
using System.Linq;
using FlowForge.Core.Execution;
using FlowForge.Core.Pipeline;

namespace FlowForge.UI.ViewModels;

/// <summary>One line about what works differently since a file was saved: the steps it is about, by the names they have on the canvas, and what changed.</summary>
/// <param name="Steps">The steps' names, each once, with a colon behind them; empty when the change is about the whole pipeline.</param>
/// <param name="Text">What changed.</param>
public sealed record LoadNoticeViewModel(string Steps, string Text)
{
    /// <summary>A line for every change, in the order they came; steps that changed alike share one.</summary>
    internal static IReadOnlyList<LoadNoticeViewModel> From(IEnumerable<CompatNotice> notices, NodeRegistry registry) => notices
        .GroupBy(notice => notice.Message, StringComparer.Ordinal)
        .Select(same => new LoadNoticeViewModel(NamesOf(same.Select(notice => notice.TypeKey), registry), same.Key))
        .ToList();

    private static string NamesOf(IEnumerable<string?> typeKeys, NodeRegistry registry)
    {
        string names = string.Join(", ", typeKeys.OfType<string>().Distinct(StringComparer.Ordinal).Select(registry.GetDisplayName));
        return names.Length == 0 ? string.Empty : $"{names}: ";
    }
}
