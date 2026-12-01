using AetheriumForge.App.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Serilog;

namespace AetheriumForge.App.Shell;

/// <summary>
/// Builds the app's DI host: Serilog file logging, Core services, the shared app services and one view model per page.
/// </summary>
/// <remarks>
/// <para>M4 sessions each own one registration block below (marked <c>── PAGE: X ──</c>) and replace the placeholder with their real
/// view model and services. Keep edits inside your own block to avoid merge conflicts.</para>
/// </remarks>
public static class AppHost
{
    /// <summary>The per-user app data folder: <c>%LOCALAPPDATA%\AetheriumForge</c>.</summary>
    public static string AppDataFolder { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AetheriumForge");

    /// <summary>Builds the host (not started).</summary>
    /// <returns>The host.</returns>
    public static IHost Build()
    {
        var builder = Host.CreateApplicationBuilder();

        // The minimum level is live: Models & GPU → Settings → Logging changes it through this switch (IForgeSettingsService).
        builder.Services.AddSingleton(new Serilog.Core.LoggingLevelSwitch(ForgeSettingLimits.DefaultLogLevel));
        builder.Services.AddSerilog((sp, logger) => logger
            .MinimumLevel.ControlledBy(sp.GetRequiredService<Serilog.Core.LoggingLevelSwitch>())
            .WriteTo.File(Path.Combine(AppDataFolder, "logs", "app-.log"), formatProvider: System.Globalization.CultureInfo.InvariantCulture, rollingInterval: RollingInterval.Day, retainedFileCountLimit: 14)
            .WriteTo.Sink(sp.GetRequiredService<ForgeRunnerLogSink>()));

        var services = builder.Services;
        services.AddSingleton(TimeProvider.System);

        // ── CORE: packaging writers (M6) ── BSA archive and ESL plugin writers (IMPLEMENTATION_GUIDE §6, §7).
        services.AddSingleton<Core.Packaging.IBsaArchiveWriter>(sp => new Core.Archives.BsaWriter(sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<Core.Archives.BsaWriter>>()));
        services.AddSingleton<Core.Packaging.IPluginWriter>(sp => new Core.Packaging.EslPluginWriter(sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<Core.Packaging.EslPluginWriter>>()));

        // ── SHELL: app settings (app.db), theme, navigation guards (M5b) ──
        // app.db replaces app-settings.json and models-page.json; it imports them once on first use. AppSettingsStartup runs first so the
        // window opens in the stored theme.
        services.AddSingleton(sp => new AppSettingsDatabase(
            Path.Combine(AppDataFolder, AppSettingsDatabase.FileName),
            LegacySettingsFiles.In(AppDataFolder),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<AppSettingsDatabase>>()));
        services.AddSingleton<IAppSettingsDatabase>(sp => sp.GetRequiredService<AppSettingsDatabase>());

        // ── 3D PREVIEW (M9): NIF reader, texture-to-mesh index factory, light presets in app.db ──
        Core.Meshes.MeshPreviewServiceCollectionExtensions.AddMeshPreview(services);
        services.AddSingleton<Rendering.Lighting.ILightRigStore>(sp => new AppSettingsLightRigStore(sp.GetRequiredService<IAppSettingsDatabase>()));
        services.AddSingleton<IThemeService>(sp => new ThemeService(sp.GetRequiredService<IAppSettingsDatabase>(), logger: sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<ThemeService>>()));
        services.AddHostedService<AppSettingsStartup>();
        services.AddSingleton<ILeavePrompt, AvaloniaLeavePrompt>();
        services.AddSingleton<IDiscardPrompt, AvaloniaDiscardPrompt>();

        // Resolved late: the Scan page depends on the guard, and the guard reads the pages (one tracker per step: the workspaces).
        services.AddSingleton<IUnsavedChangesGuard>(sp => new UnsavedChangesGuard(
            () =>
            {
                var pages = sp.GetRequiredService<IReadOnlyDictionary<AppPage, object>>();
                return AppSteps.Workflow.Append(AppStep.ModelsGpu).SelectMany(AppSteps.PagesOf).Select(page => pages.GetValueOrDefault(page)).OfType<IUnsavedChangesTracker>();
            },
            sp.GetRequiredService<IDiscardPrompt>()));
        services.AddSingleton<INavigationService>(sp => new NavigationService(
            page => sp.GetRequiredService<IReadOnlyDictionary<AppPage, object>>().GetValueOrDefault(page),
            sp.GetRequiredService<ILeavePrompt>(),
            sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<NavigationService>>()));
        services.AddSingleton(sp => new ShellStatusViewModel(
            sp.GetService<IProjectSession>(),
            sp.GetService<IForgeRunner>(),
            sp.GetService<Core.Gpu.IGpuAdapterProvider>(),
            timeProvider: sp.GetRequiredService<TimeProvider>(),
            gpuPollInterval: ShellStatusViewModel.GpuPollInterval,
            logger: sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<ShellStatusViewModel>>(),
            selectAdapter: adapters => sp.GetRequiredService<IForgeSettingsService>().SelectAdapter(adapters)));

        // ── SETTINGS: Models & GPU → Settings (M7) ──
        // One settings service (app.db) that the runner, pre-flight, Models page, model store and texconv lookup read. Registered before the
        // pages so its hosted loader runs before the first-run model prompt reads the models folder.
        services.AddSingleton<IForgeSettingsService>(sp => new ForgeSettingsService(
            sp.GetRequiredService<IAppSettingsDatabase>(),
            adapters => new Core.Gpu.GpuProfiler(sp.GetRequiredService<Core.Gpu.IGpuAdapterProvider>()).SelectAdapter(adapters),
            sp.GetService<Core.Models.ModelSourceOptions>(),
            sp.GetRequiredService<Serilog.Core.LoggingLevelSwitch>(),
            logger: sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<ForgeSettingsService>>()));
        services.AddHostedService<ForgeSettingsStartup>();
        services.AddSingleton<Pages.Settings.ISettingsPageServices>(sp => new Pages.Settings.AvaloniaSettingsPageServices(
            sp.GetService<Microsoft.Extensions.Logging.ILogger<Pages.Settings.AvaloniaSettingsPageServices>>()));
        services.AddSingleton(sp => new Pages.Settings.SettingsViewModel(
            sp.GetRequiredService<IForgeSettingsService>(),
            sp.GetRequiredService<Core.Gpu.IGpuAdapterProvider>(),
            sp.GetRequiredService<Pages.Models.ModelsViewModel>(),
            sp.GetRequiredService<Pages.Settings.ISettingsPageServices>(),
            Path.Combine(AppDataFolder, "logs"),
            sp.GetService<IThemeService>(),
            sp.GetService<IForgeRunner>(),
            sp.GetRequiredService<INavigationService>(),
            () => sp.GetRequiredService<ModelDownloadCoordinator>().HasActiveDownloads,
            post: action => Avalonia.Threading.Dispatcher.UIThread.Post(action),
            logger: sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<Pages.Settings.SettingsViewModel>>()));

        // ── PAGE: Scan (also owns IProjectSession) ──
        services.AddSingleton<IAppSettingsStore>(sp => new DatabaseAppSettingsStore(
            sp.GetRequiredService<IAppSettingsDatabase>(),
            sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<DatabaseAppSettingsStore>>()));
        services.AddSingleton(sp => new ProjectSession(sp.GetRequiredService<IAppSettingsStore>(), sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<ProjectSession>>()));
        services.AddSingleton<IScanProjectSession>(sp => sp.GetRequiredService<ProjectSession>());
        services.AddSingleton<IProjectSession>(sp => sp.GetRequiredService<ProjectSession>());
        services.AddHostedService<ProjectSessionStartup>();
        services.AddSingleton<Pages.Scan.IScanEnvironment>(sp => new Pages.Scan.ScanEnvironment(
            new Core.Discovery.GameLocator(
                new Core.Discovery.WindowsRegistryReader(),
                new Core.Discovery.WindowsFileSystemProbe(),
                Core.Discovery.GameLocator.DefaultEpicManifestsFolder,
                sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<Core.Discovery.GameLocator>>()),
            new Core.Discovery.ProfileLocator(),
            new Core.Textures.TextureScanner(sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<Core.Textures.TextureScanner>>())));
        services.AddSingleton<Pages.Scan.IFolderPicker, Pages.Scan.StorageFolderPicker>();
        services.AddSingleton(sp => new Pages.Scan.ScanViewModel(
            sp.GetRequiredService<Pages.Scan.IScanEnvironment>(),
            sp.GetRequiredService<IScanProjectSession>(),
            sp.GetRequiredService<INavigationService>(),
            sp.GetRequiredService<Pages.Scan.IFolderPicker>(),
            sp.GetService<IForgeRunner>(),
            sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<Pages.Scan.ScanViewModel>>(),
            unsaved: sp.GetRequiredService<IUnsavedChangesGuard>(),
            prototypeImport: sp.GetService<Pages.Scan.PrototypeImportViewModel>(),
            meshIndex: sp.GetService<IMeshIndexBuilder>()));
        services.AddSingleton<ScanPagePlaceholder>(sp => new ScanPagePlaceholder(sp.GetRequiredService<Pages.Scan.ScanViewModel>()));

        // ── PAGE: Queue ──
        // IProjectSession and IForgeRunner are resolved optionally: without a session the page shows "no project", without a runner
        // its actions are never blocked by a run.
        services.AddSingleton<Pages.Queue.QueueViewModel>(sp => new Pages.Queue.QueueViewModel(
            sp.GetService<IProjectSession>(),
            sp.GetService<IForgeRunner>(),
            sp.GetRequiredService<INavigationService>(),
            sp.GetRequiredService<TimeProvider>(),
            new Pages.Queue.AvaloniaUiDispatcher(),
            () => Core.Imaging.ModelCatalog.Discover(sp.GetRequiredService<IForgeSettingsService>().ModelsFolder),
            sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<Pages.Queue.QueueViewModel>>()));
        services.AddSingleton<QueuePagePlaceholder>(sp => new QueuePagePlaceholder(sp.GetRequiredService<Pages.Queue.QueueViewModel>()));

        // ── PAGE: Run (also owns IForgeRunner) ──
        // ForgeRunner (IForgeRunner), the log-tail sink (wired into the Serilog configuration above) and RunViewModel.
        services.AddForgeRunPage();
        services.AddSingleton<RunPagePlaceholder>(sp => new RunPagePlaceholder(sp.GetRequiredService<Pages.Run.RunViewModel>()));

        // ── PAGE: Models ──
        // AddModelsPage: AddModelDownloads, IGpuAdapterProvider (DXGI), GpuProfiler, GpuProfileStore and the GpuWorkLock singleton
        // (TryAdd: shared with Run), the download coordinator, the dialogs, the view model and the first-run prompt.
        services.AddModelsPage();
        services.AddSingleton<ModelsPagePlaceholder>(sp => new ModelsPagePlaceholder(sp.GetRequiredService<Pages.Models.ModelsViewModel>()));

        // ── PAGE: Rules (M5) ──
        // IStyleSelection is shared with Compare (TryAdd, so whichever block registers it first wins and both get the same instance).
        Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions.TryAddSingleton<AetheriumForge.App.Pages.Rules.IStyleSelection, AetheriumForge.App.Pages.Rules.StyleSelection>(services);
        services.AddSingleton<AetheriumForge.App.Pages.Rules.IRulesPageServices, AetheriumForge.App.Pages.Rules.AvaloniaRulesPageServices>();
        services.AddSingleton<AetheriumForge.App.Pages.Rules.RulesViewModel>();
        services.AddSingleton<RulesPagePlaceholder>(sp => new RulesPagePlaceholder(sp.GetRequiredService<AetheriumForge.App.Pages.Rules.RulesViewModel>()));

        // ── PAGE: Compare (M5) ──
        Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions.TryAddSingleton<AetheriumForge.App.Pages.Rules.IStyleSelection, AetheriumForge.App.Pages.Rules.StyleSelection>(services);
        services.AddSingleton(sp => new Pages.Compare.ProjectPreviewBackend(sp.GetService<IProjectSession>(), sp.GetService<Microsoft.Extensions.Logging.ILoggerFactory>(), settings: sp.GetService<IForgeSettingsService>(), adapters: sp.GetService<Core.Gpu.IGpuAdapterProvider>()));
        services.AddSingleton(sp =>
        {
            // The runner is optional (the Run page registers it); without one there is no run to yield the GPU to.
            return new Pages.Compare.PreviewEngine(
                sp.GetRequiredService<Pages.Compare.ProjectPreviewBackend>(),
                () => sp.GetService<IForgeRunner>()?.State ?? Core.Pipeline.PipelineState.Idle,
                logger: sp.GetService<Microsoft.Extensions.Logging.ILogger<Pages.Compare.PreviewEngine>>(),
                gpuLock: sp.GetService<Core.Concurrency.GpuWorkLock>() is { } gpuLock ? new Pages.Compare.GpuWorkLockGate(gpuLock) : null);
        });

        // The preview keeps GPU sessions (video memory) between upscales; calibration and forge runs release them first through the releaser.
        services.AddSingleton<IGpuSessionOwner>(sp => sp.GetRequiredService<Pages.Compare.PreviewEngine>());
        services.AddSingleton<IAppGpuReleaser>(sp => new AppGpuReleaser(
            () => sp.GetServices<IGpuSessionOwner>(),
            sp.GetService<Microsoft.Extensions.Logging.ILogger<AppGpuReleaser>>()));
        services.AddSingleton<Pages.Compare.ICompareProjectData>(sp => new Pages.Compare.SessionCompareProjectData(sp.GetService<IProjectSession>()));
        services.AddSingleton<Pages.Compare.ICompareDialogs, Pages.Compare.AvaloniaCompareDialogs>();
        services.AddSingleton(sp => new Pages.Compare.CompareViewModel(
            sp.GetRequiredService<Pages.Compare.PreviewEngine>(),
            sp.GetRequiredService<Pages.Compare.ICompareProjectData>(),
            sp.GetRequiredService<Pages.Compare.ICompareDialogs>(),
            logger: sp.GetService<Microsoft.Extensions.Logging.ILogger<Pages.Compare.CompareViewModel>>(),
            runner: sp.GetService<IForgeRunner>(),
            selection: sp.GetService<AetheriumForge.App.Pages.Rules.IStyleSelection>()));
        services.AddSingleton<ComparePagePlaceholder>(sp => new ComparePagePlaceholder(sp.GetRequiredService<Pages.Compare.CompareViewModel>()));

        // ── WORKSPACE: Style (M5b phase B) ── Rules and Compare in one page.
        services.AddSingleton(sp => new Pages.Style.StyleWorkspaceViewModel(
            sp.GetRequiredService<AetheriumForge.App.Pages.Rules.RulesViewModel>(),
            sp.GetRequiredService<Pages.Compare.CompareViewModel>(),
            sp.GetService<AetheriumForge.App.Pages.Rules.IStyleSelection>(),
            sp.GetRequiredService<Pages.Compare.ICompareDialogs>(),
            sp.GetRequiredService<INavigationService>(),
            sp.GetRequiredService<Pages.Compare.PreviewEngine>(),
            sp.GetRequiredService<Pages.Style.MeshPreviewViewModel>()));

        // ── M9d: the 3D mesh preview of Style ── the mesh index lives in the open project's forge.db; built after a scan or on request.
        services.AddSingleton(sp => new ProjectMeshService(
            sp.GetRequiredService<IProjectSession>(),
            sp.GetRequiredService<Core.Meshes.TextureMeshIndexFactory>(),
            sp.GetRequiredService<Core.Meshes.INifReader>(),
            () => sp.GetRequiredService<Pages.Compare.ProjectPreviewBackend>().Codec,
            sp.GetService<Microsoft.Extensions.Logging.ILogger<ProjectMeshService>>()));
        services.AddSingleton<IProjectMeshes>(sp => sp.GetRequiredService<ProjectMeshService>());
        services.AddSingleton<IMeshIndexBuilder>(sp => sp.GetRequiredService<ProjectMeshService>());
        services.AddSingleton(sp => new Pages.Style.MeshPreviewViewModel(
            sp.GetRequiredService<IProjectMeshes>(),
            new Pages.Style.PreviewMeshTextureUpscaler(sp.GetRequiredService<Pages.Compare.PreviewEngine>(), sp.GetRequiredService<Pages.Compare.ICompareProjectData>()),
            sp.GetService<Rendering.Lighting.ILightRigStore>(),
            sp.GetService<Microsoft.Extensions.Logging.ILogger<Pages.Style.MeshPreviewViewModel>>()));

        // ── WORKSPACE: Forge (M5b phase B) ── pre-flight, Run and Queue in one page.
        services.AddSingleton<Pages.Forge.IPreflightProbe>(sp => new Pages.Forge.PreflightProbe(
            sp.GetRequiredService<Core.Gpu.IGpuAdapterProvider>(),
            sp.GetRequiredService<Core.Gpu.GpuProfileStore>(),
            sp.GetService<IForgeSettingsService>()));
        services.AddSingleton(sp => new Pages.Forge.PreflightViewModel(
            sp.GetService<IProjectSession>(),
            sp.GetRequiredService<Pages.Forge.IPreflightProbe>(),
            sp.GetRequiredService<INavigationService>(),
            () => sp.GetRequiredService<Pages.Run.RunViewModel>().SelectedModel?.Name,
            sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<Pages.Forge.PreflightViewModel>>(),
            calibrate: family => sp.GetRequiredService<Pages.Models.ModelsViewModel>().CalibrateFamilyAsync(family)));
        services.AddSingleton(sp => new Pages.Forge.ForgeWorkspaceViewModel(
            sp.GetRequiredService<Pages.Run.RunViewModel>(),
            sp.GetRequiredService<Pages.Queue.QueueViewModel>(),
            sp.GetRequiredService<Pages.Forge.PreflightViewModel>(),
            sp.GetRequiredService<INavigationService>(),
            sp.GetService<IProjectSession>(),
            sp.GetService<IForgeRunner>(),
            sp.GetService<Pages.Package.IPackageBuildState>()));

        // ── PAGE: Package (M6) ──
        // IPackageBuilder is registered by the packaging builder work; until then it resolves to null and the page says packaging is
        // unavailable. The view model is also IPackageBuildState: Forge locks Start and the window asks before closing during a build.
        services.AddSingleton<Pages.Package.IPackagePageServices>(sp => new Pages.Package.AvaloniaPackagePageServices(
            sp.GetService<Microsoft.Extensions.Logging.ILogger<Pages.Package.AvaloniaPackagePageServices>>()));
        services.AddSingleton(sp => new Pages.Package.PackageViewModel(
            sp.GetService<Core.Packaging.IPackageBuilder>(),
            sp.GetService<IProjectSession>(),
            sp.GetService<IForgeRunner>(),
            sp.GetRequiredService<INavigationService>(),
            sp.GetRequiredService<Pages.Package.IPackagePageServices>(),
            logger: sp.GetService<Microsoft.Extensions.Logging.ILogger<Pages.Package.PackageViewModel>>()));
        services.AddSingleton<Pages.Package.IPackageBuildState>(sp => sp.GetRequiredService<Pages.Package.PackageViewModel>());

        // ── CORE: Package builder (M6) ──
        // IPackageBuilder only; the archive and plugin writers (IBsaArchiveWriter, IPluginWriter) are registered in their own block.
        Core.Packaging.PackagingServiceCollectionExtensions.AddPackageBuilder(services);

        // ── FEATURE: Prototype import (M7) ──
        // IPrototypeImporter and the Project step's "Import from prototype…" view model (resolved optionally by the Scan page).
        Core.Jobs.PrototypeImportServiceCollectionExtensions.AddPrototypeImporter(services);
        services.AddSingleton(sp => new Pages.Scan.PrototypeImportViewModel(
            sp.GetService<Core.Jobs.IPrototypeImporter>(),
            sp.GetRequiredService<IProjectSession>(),
            sp.GetRequiredService<Pages.Scan.IFolderPicker>(),
            sp.GetService<IForgeRunner>(),
            sp.GetService<Microsoft.Extensions.Logging.ILogger<Pages.Scan.PrototypeImportViewModel>>()));

        services.AddSingleton<IReadOnlyDictionary<AppPage, object>>(sp => new Dictionary<AppPage, object>
        {
            [AppPage.Scan] = sp.GetRequiredService<ScanPagePlaceholder>().ViewModel,
            [AppPage.Queue] = sp.GetRequiredService<QueuePagePlaceholder>().ViewModel,
            [AppPage.Run] = sp.GetRequiredService<RunPagePlaceholder>().ViewModel,
            [AppPage.Models] = sp.GetRequiredService<ModelsPagePlaceholder>().ViewModel,
            [AppPage.Rules] = sp.GetRequiredService<RulesPagePlaceholder>().ViewModel,
            [AppPage.Compare] = sp.GetRequiredService<ComparePagePlaceholder>().ViewModel,
            [AppPage.Package] = sp.GetRequiredService<Pages.Package.PackageViewModel>(),
            [AppPage.Style] = sp.GetRequiredService<Pages.Style.StyleWorkspaceViewModel>(),
            [AppPage.Forge] = sp.GetRequiredService<Pages.Forge.ForgeWorkspaceViewModel>(),
            [AppPage.Settings] = sp.GetRequiredService<Pages.Settings.SettingsViewModel>(),
        });
        services.AddSingleton(sp => new WalkthroughViewModel(
            sp.GetRequiredService<INavigationService>(),
            sp.GetRequiredService<ShellStatusViewModel>(),
            sp.GetRequiredService<Pages.Forge.ForgeWorkspaceViewModel>(),
            sp.GetRequiredService<IAppSettingsDatabase>(),
            sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<WalkthroughViewModel>>()));
        services.AddSingleton(sp => new MainWindowViewModel(
            sp.GetRequiredService<INavigationService>(),
            sp.GetRequiredService<IReadOnlyDictionary<AppPage, object>>(),
            sp.GetRequiredService<ShellStatusViewModel>(),
            sp.GetRequiredService<WalkthroughViewModel>(),
            sp.GetService<IProjectMeshes>()));
        services.AddSingleton<MainWindow>();

        return builder.Build();
    }

    // Holder types give each page a distinct DI key, so each session swaps exactly one registration and one dictionary line.
    internal sealed record ScanPagePlaceholder(object ViewModel);

    internal sealed record QueuePagePlaceholder(object ViewModel);

    internal sealed record RunPagePlaceholder(object ViewModel);

    internal sealed record ModelsPagePlaceholder(object ViewModel);

    internal sealed record RulesPagePlaceholder(object ViewModel);

    internal sealed record ComparePagePlaceholder(object ViewModel);
}
