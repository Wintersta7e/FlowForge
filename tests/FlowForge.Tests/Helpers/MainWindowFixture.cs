using FlowForge.Core.Execution;
using FlowForge.Core.Settings;
using FlowForge.UI.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace FlowForge.Tests.Helpers;

/// <summary>The main window's view model without its window, on a temp folder; counts how often a runner is asked for.</summary>
internal sealed class MainWindowFixture : IDisposable
{
    private readonly ServiceProvider _services;

    private MainWindowFixture(NodeRegistry registry)
    {
        var services = new ServiceCollection();
        services.AddTransient(_ =>
        {
            RunnersAskedFor++;
            return new PipelineRunner(registry, NullLogger<PipelineRunner>.Instance, stagingRoot: Temp.StagingRoot);
        });
        _services = services.BuildServiceProvider();
        var settings = new AppSettingsManager(Path.Combine(Temp.Path, "settings.json"), NullLogger<AppSettingsManager>.Instance);
        var editor = new EditorViewModel(NullLogger<EditorViewModel>.Instance, registry);
        ViewModel = new MainWindowViewModel(NullLogger<MainWindowViewModel>.Instance, settings, registry, editor, Dialogs, _services);
    }

    public TempDirectory Temp { get; } = new();

    public StubDialogService Dialogs { get; } = new();

    public MainWindowViewModel ViewModel { get; }

    public int RunnersAskedFor { get; private set; }

    public static async Task<MainWindowFixture> CreateAsync(NodeRegistry? registry = null)
    {
        var fixture = new MainWindowFixture(registry ?? NodeRegistry.CreateDefault(NullLoggerFactory.Instance));
        await fixture.ViewModel.InitializeAsync();
        return fixture;
    }

    public void Dispose()
    {
        _services.Dispose();
        Temp.Dispose();
    }
}
