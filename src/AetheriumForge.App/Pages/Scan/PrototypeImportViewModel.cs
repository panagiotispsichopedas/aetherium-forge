using System.Globalization;
using AetheriumForge.App.Controls;
using AetheriumForge.App.Services;
using AetheriumForge.Core.Jobs;
using AetheriumForge.Core.Pipeline;
using AetheriumForge.Core.Projects;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AetheriumForge.App.Pages.Scan;

/// <summary>
/// "Import from prototype…" on the Project step (IMPLEMENTATION_GUIDE §12, "Import"): pick the <c>TextureGapUpscale</c> folder, review a dry run,
/// confirm, then follow the progress and read the result in a banner. Locked while a scan, an import or a forge run is active.
/// </summary>
public sealed partial class PrototypeImportViewModel : ObservableObject
{
    private readonly IPrototypeImporter? _importer;
    private readonly IProjectSession _session;
    private readonly IFolderPicker _folderPicker;
    private readonly IForgeRunner? _runner;
    private readonly ILogger<PrototypeImportViewModel> _logger;
    private readonly Action<Action> _postToUi;
    private CancellationTokenSource? _cancellation;
    private string? _lastFolder;
    private string? _pendingRoot;

    /// <summary>Initializes a new instance of the <see cref="PrototypeImportViewModel"/> class.</summary>
    /// <param name="importer">The importer; <see langword="null"/> hides the action.</param>
    /// <param name="session">The project session (its store and in-process project lock).</param>
    /// <param name="folderPicker">Folder dialogs.</param>
    /// <param name="runner">The pipeline runner, when registered: importing is blocked while a run is active.</param>
    /// <param name="logger">Logger, or <see langword="null"/>.</param>
    /// <param name="postToUi">Runs an action on the UI thread; <see langword="null"/> uses <see cref="Dispatcher.UIThread"/>. Tests pass an inline runner.</param>
    public PrototypeImportViewModel(
        IPrototypeImporter? importer,
        IProjectSession session,
        IFolderPicker folderPicker,
        IForgeRunner? runner = null,
        ILogger<PrototypeImportViewModel>? logger = null,
        Action<Action>? postToUi = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(folderPicker);

        _importer = importer;
        _session = session;
        _folderPicker = folderPicker;
        _runner = runner;
        _logger = logger ?? NullLogger<PrototypeImportViewModel>.Instance;
        _postToUi = postToUi ?? (action => Dispatcher.UIThread.Post(action));
        _session.Changed += (_, _) => _postToUi(OnSessionChanged);
        if (_runner is not null)
        {
            _runner.RunStateChanged += (_, _) => _postToUi(RefreshCommands);
        }
    }

    /// <summary>Raised on the UI thread after an import saved at least one change.</summary>
    public event EventHandler? Imported;

    /// <summary>Gets a value indicating whether the importer is available.</summary>
    public bool IsAvailable => _importer is not null;

    /// <summary>Gets a value indicating whether a pipeline run is active.</summary>
    public bool IsRunActive => _runner?.State is PipelineState.Running or PipelineState.Paused or PipelineState.Stopping;

    /// <summary>Gets a value indicating whether a dry run is waiting for confirmation.</summary>
    public bool HasPending => Pending is not null;

    /// <summary>Gets a value indicating whether the import action can start.</summary>
    public bool CanStart => IsAvailable && _session.Current is not null && _session.Store is not null && !IsBusy && !IsHostBusy && !IsRunActive;

    /// <summary>Gets or sets a value indicating whether the hosting page is busy (a scan runs); the Scan page sets it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStart))]
    [NotifyCanExecuteChangedFor(nameof(ChooseFolderCommand))]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand))]
    private bool _isHostBusy;

    /// <summary>Gets or sets a value indicating whether a dry run or an import runs.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStart))]
    [NotifyCanExecuteChangedFor(nameof(ChooseFolderCommand))]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand))]
    [NotifyCanExecuteChangedFor(nameof(DiscardCommand))]
    [NotifyCanExecuteChangedFor(nameof(CancelCommand))]
    private bool _isBusy;

    /// <summary>Gets or sets the dry run waiting for confirmation, or <see langword="null"/>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPending))]
    [NotifyPropertyChangedFor(nameof(PendingTitle))]
    [NotifyPropertyChangedFor(nameof(PendingSummary))]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand))]
    [NotifyCanExecuteChangedFor(nameof(DiscardCommand))]
    private PrototypeImportReport? _pending;

    /// <summary>Gets or sets a value indicating whether textures of finished jobs are replaced; changing it repeats the dry run.</summary>
    [ObservableProperty]
    private bool _force;

    /// <summary>Gets or sets the progress, 0 to 100.</summary>
    [ObservableProperty]
    private double _progressValue;

    /// <summary>Gets or sets the progress text.</summary>
    [ObservableProperty]
    private string? _progressText;

    /// <summary>Gets or sets the result or error message, or <see langword="null"/>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasResult))]
    private string? _resultMessage;

    /// <summary>Gets or sets the kind of <see cref="ResultMessage"/>.</summary>
    [ObservableProperty]
    private BannerKind _resultKind = BannerKind.Info;

    /// <summary>Gets a value indicating whether a result is shown.</summary>
    public bool HasResult => ResultMessage is not null;

    /// <summary>Gets the dry-run headline, for example <c>Ready to import 5 textures</c>.</summary>
    public string? PendingTitle => Pending is { } report
        ? string.Create(CultureInfo.CurrentCulture, $"Ready to import {report.Imported.Count:N0} texture(s) and {report.MarkedFailed.Count:N0} failure(s) from {report.ModFolder}")
        : null;

    /// <summary>Gets the dry-run details (placement and skipped entries by reason).</summary>
    public string? PendingSummary => Pending is { } report ? DescribeDryRun(report) : null;

    /// <summary>Gets the running operation (for tests).</summary>
    internal Task Operation { get; private set; } = Task.CompletedTask;

    /// <summary>Describes a dry run in a few lines.</summary>
    /// <param name="report">The dry-run report.</param>
    /// <returns>The text.</returns>
    internal static string DescribeDryRun(PrototypeImportReport report)
    {
        ArgumentNullException.ThrowIfNull(report);

        var lines = new List<string>();
        if (report.Imported.Count > 0)
        {
            lines.Add(report.LinkedCount > 0
                ? "Textures are hard-linked into the project's output folder (same drive: no extra space)."
                : "Textures are copied into the project's output folder (different drive).");
        }

        lines.Add(report.FailedListPath is null ? "No failed.txt found." : $"Failures from {report.FailedListPath}.");
        foreach (var (reason, count) in report.SkippedByReason)
        {
            lines.Add(string.Create(CultureInfo.CurrentCulture, $"Skipped, {PrototypeImporter.DescribeReason(reason)}: {count:N0}"));
        }

        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>Describes a finished import for the banner.</summary>
    /// <param name="report">The report.</param>
    /// <returns>The text.</returns>
    internal static string DescribeResult(PrototypeImportReport report)
    {
        ArgumentNullException.ThrowIfNull(report);

        var text = string.Create(
            CultureInfo.CurrentCulture,
            $"{(report.Cancelled ? "Import cancelled. Kept" : "Imported")} {report.Imported.Count:N0} texture(s) as done ({report.LinkedCount:N0} hard-linked, {report.CopiedCount:N0} copied) and {report.MarkedFailed.Count:N0} failure(s); {report.Skipped.Count:N0} skipped.");
        return report.ReportPath is null ? text : $"{text} Report: {report.ReportPath}";
    }

    /// <summary>Picks the prototype folder and runs the dry run.</summary>
    /// <returns>A task that completes when the dry run ended.</returns>
    [RelayCommand(CanExecute = nameof(CanStart))]
    private async Task ChooseFolderAsync()
    {
        var folder = await _folderPicker.PickFolderAsync("Choose the TextureGapUpscale prototype folder (the one with mod\\textures)", _lastFolder);
        if (folder is null)
        {
            return;
        }

        _lastFolder = folder;
        Pending = null;
        Operation = RunAsync(folder, dryRun: true);
        await Operation;
    }

    /// <summary>Runs the confirmed import.</summary>
    /// <returns>A task that completes when the import ended.</returns>
    [RelayCommand(CanExecute = nameof(CanConfirm))]
    private async Task ConfirmAsync()
    {
        if (Pending is not { } pending)
        {
            return;
        }

        Pending = null;
        if (!IsCurrentProject(_pendingRoot))
        {
            ShowResult(BannerKind.Warning, "The open project changed since the check; choose the prototype folder again.");
            return;
        }

        Operation = RunAsync(pending.ModFolder, dryRun: false);
        await Operation;
    }

    /// <summary>Drops the dry run without importing.</summary>
    [RelayCommand(CanExecute = nameof(CanDiscard))]
    private void Discard() => Pending = null;

    /// <summary>Cancels the running dry run or import.</summary>
    [RelayCommand(CanExecute = nameof(IsBusy))]
    private void Cancel() => _cancellation?.Cancel();

    /// <summary>Hides the result banner.</summary>
    [RelayCommand]
    private void DismissResult() => ResultMessage = null;

    private bool CanConfirm() => CanStart && Pending is { Imported.Count: > 0 } or { MarkedFailed.Count: > 0 };

    private bool CanDiscard() => !IsBusy && Pending is not null;

    partial void OnForceChanged(bool value)
    {
        if (Pending is { } pending && !IsBusy)
        {
            Operation = RunAsync(pending.ModFolder, dryRun: true);
        }
    }

    private async Task RunAsync(string folder, bool dryRun)
    {
        if (_importer is null || _session.Store is not { } store || _session.Current is not { } project)
        {
            return;
        }

        using var cancellation = new CancellationTokenSource();
        _cancellation = cancellation;
        IsBusy = true;
        ResultMessage = null;
        ProgressValue = 0;
        ProgressText = dryRun ? "Checking the prototype textures…" : "Importing…";
        var request = new PrototypeImportRequest(folder, Force, dryRun);
        var root = project.Root;
        try
        {
            var report = await Task.Run(
                () => _importer.ImportAsync(store, ProjectLayout.For(project.Root), request, new UiProgress(this), cancellation.Token),
                CancellationToken.None);
            if (dryRun)
            {
                if (report.Cancelled)
                {
                    ShowResult(BannerKind.Info, "The check was cancelled; nothing was imported.");
                }
                else if (!IsCurrentProject(root))
                {
                    ShowResult(BannerKind.Warning, "The open project changed during the check; choose the prototype folder again.");
                }
                else
                {
                    _pendingRoot = root;
                    Pending = report;
                }

                ProgressText = null;
                return;
            }

            ProgressValue = 100;
            ProgressText = null;
            ShowResult(report.Cancelled || report.Skipped.Count > 0 ? BannerKind.Warning : BannerKind.Success, DescribeResult(report));
            LogImported(_logger, report.Imported.Count, report.MarkedFailed.Count, report.Skipped.Count, report.Cancelled);
            if (report.Imported.Count > 0 || report.MarkedFailed.Count > 0)
            {
                _session.NotifyJobsChanged();
                Imported?.Invoke(this, EventArgs.Empty);
            }
        }
#pragma warning disable CA1031 // The page boundary: every failure is logged and shown inline, never thrown into the UI loop.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            ProgressText = null;
            ShowResult(BannerKind.Danger, ex.Message);
            LogFailed(_logger, ex);
        }
        finally
        {
            _cancellation = null;
            IsBusy = false;
        }
    }

    private bool IsCurrentProject(string? root) =>
        root is not null && string.Equals(_session.Current?.Root, root, StringComparison.OrdinalIgnoreCase);

    private void ShowResult(BannerKind kind, string message)
    {
        ResultKind = kind;
        ResultMessage = message;
    }

    private void OnSessionChanged()
    {
        if (!IsBusy)
        {
            Pending = null;
        }

        RefreshCommands();
    }

    private void RefreshCommands()
    {
        OnPropertyChanged(nameof(IsRunActive));
        OnPropertyChanged(nameof(CanStart));
        ChooseFolderCommand.NotifyCanExecuteChanged();
        ConfirmCommand.NotifyCanExecuteChanged();
    }

    private void ApplyProgress(PrototypeImportProgress value)
    {
        ProgressValue = value.Fraction * 100;
        ProgressText = value.Stage switch
        {
            PrototypeImportStage.Checking => string.Create(CultureInfo.CurrentCulture, $"Checking prototype textures… {value.Completed:N0} / {value.Total:N0}"),
            PrototypeImportStage.Importing => string.Create(CultureInfo.CurrentCulture, $"Linking or copying textures… {value.Completed:N0} / {value.Total:N0}"),
            _ => "Saving the failed.txt entries…",
        };
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Prototype import: {Imported} done, {Failed} failed, {Skipped} skipped, cancelled {Cancelled}")]
    private static partial void LogImported(ILogger logger, int imported, int failed, int skipped, bool cancelled);

    [LoggerMessage(EventId = 2, Level = LogLevel.Error, Message = "Prototype import failed")]
    private static partial void LogFailed(ILogger logger, Exception exception);

    /// <summary>Forwards import progress to the UI thread.</summary>
    private sealed class UiProgress(PrototypeImportViewModel owner) : IProgress<PrototypeImportProgress>
    {
        public void Report(PrototypeImportProgress value) => owner._postToUi(() => owner.ApplyProgress(value));
    }
}
