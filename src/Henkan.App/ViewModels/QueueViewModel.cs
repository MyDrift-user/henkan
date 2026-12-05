using System.Collections.ObjectModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Henkan.App.Services;
using Henkan.Core.Conversion;
using Microsoft.UI.Dispatching;

namespace Henkan.App.ViewModels;

/// <summary>
/// The queue page: what has run, what is running, and what went wrong.
/// </summary>
/// <remarks>
/// Conversions are started from the Explorer menu, so this is a record rather
/// than a control panel. It keeps failures in view until they are cleared,
/// because a failure noticed a day later is still better than one never noticed.
/// Each job shows its own state, so the page has no summary line of its own.
/// </remarks>
public sealed partial class QueueViewModel : ObservableObject
{
    private readonly DispatcherQueue dispatcher = DispatcherQueue.GetForCurrentThread();

    public QueueViewModel()
    {
        AppServices.Queue.JobFinished += (_, _) => this.dispatcher.TryEnqueue(this.Refresh);
        this.Jobs.CollectionChanged += (_, _) => this.dispatcher.TryEnqueue(this.Refresh);
        this.Refresh();
    }

    public ObservableCollection<ConversionJob> Jobs => AppServices.Queue.Jobs;

    public bool IsEmpty => this.Jobs.Count == 0;

    private bool AnyRunning => this.Jobs.Any(j => !j.IsFinished);

    private bool AnyFinished => this.Jobs.Any(j => j.IsFinished);

    [RelayCommand]
    private void CancelJob(ConversionJob job) => AppServices.Queue.Cancel(job);

    [RelayCommand(CanExecute = nameof(AnyRunning))]
    private void CancelAll() => AppServices.Queue.CancelAll();

    [RelayCommand(CanExecute = nameof(AnyFinished))]
    private void ClearFinished() => AppServices.Queue.ClearFinished();

    [RelayCommand]
    private void OpenOutput(ConversionJob job)
    {
        ArgumentNullException.ThrowIfNull(job);

        if (job.OutputPath is null || !File.Exists(job.OutputPath))
        {
            ErrorReport.Show(App.Current.Window, "Nothing to open", "The result of this conversion is not there any more.");
            return;
        }

        this.Start(new ProcessStartInfo(job.OutputPath) { UseShellExecute = true }, "open the result");
    }

    [RelayCommand]
    private void OpenOutputFolder(ConversionJob job)
    {
        ArgumentNullException.ThrowIfNull(job);

        string? result = job.OutputPath is not null && File.Exists(job.OutputPath) ? job.OutputPath : null;
        string arguments = result is null
            ? $"\"{Path.GetDirectoryName(job.InputPath)}\""
            : $"/select,\"{result}\"";

        this.Start(new ProcessStartInfo("explorer.exe", arguments) { UseShellExecute = true }, "open Explorer");
    }

    private void Start(ProcessStartInfo startInfo, string what)
    {
        try
        {
            Process.Start(startInfo)?.Dispose();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or FileNotFoundException)
        {
            ErrorReport.Show(App.Current.Window, $"Could not {what}", ex.Message, ex);
        }
    }

    private void Refresh()
    {
        this.OnPropertyChanged(nameof(this.IsEmpty));
        this.CancelAllCommand.NotifyCanExecuteChanged();
        this.ClearFinishedCommand.NotifyCanExecuteChanged();
    }
}
