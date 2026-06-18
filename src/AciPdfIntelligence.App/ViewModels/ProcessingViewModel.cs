using System.Windows;
using System.Collections.ObjectModel;
using AciPdfIntelligence.App.Commands;
using AciPdfIntelligence.Core.Contracts;

namespace AciPdfIntelligence.App.ViewModels;

public sealed class ProcessingViewModel : ObservableObject
{
    private readonly Action _cancel;
    private string _stage = "Idle";
    private string _message = "No active processing job.";
    private double _progress;
    private bool _isRunning;
    private string _projectPath = "No active project";
    private bool _hasError;
    private string _errorDetails = string.Empty;

    public ProcessingViewModel(Action cancel)
    {
        _cancel = cancel;
        Logs = new ObservableCollection<LogEntryViewModel>();
        CancelCommand = new RelayCommand(() => _cancel(), () => IsRunning);
        CopyErrorDetailsCommand = new RelayCommand(CopyErrorDetails, () => HasError && !string.IsNullOrWhiteSpace(ErrorDetails));
    }

    public ObservableCollection<LogEntryViewModel> Logs { get; }

    public RelayCommand CancelCommand { get; }

    public RelayCommand CopyErrorDetailsCommand { get; }

    public string Stage
    {
        get => _stage;
        set => SetProperty(ref _stage, value);
    }

    public string Message
    {
        get => _message;
        set => SetProperty(ref _message, value);
    }

    public double Progress
    {
        get => _progress;
        set => SetProperty(ref _progress, value);
    }

    public bool IsRunning
    {
        get => _isRunning;
        set
        {
            if (SetProperty(ref _isRunning, value))
            {
                CancelCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string ProjectPath
    {
        get => _projectPath;
        set => SetProperty(ref _projectPath, value);
    }

    public bool HasError
    {
        get => _hasError;
        set
        {
            if (SetProperty(ref _hasError, value))
            {
                CopyErrorDetailsCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string ErrorDetails
    {
        get => _errorDetails;
        set
        {
            if (SetProperty(ref _errorDetails, value))
            {
                CopyErrorDetailsCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public void BeginRun(string projectPath)
    {
        Logs.Clear();
        Stage = "Preparing";
        Message = "Creating project workspace and launching worker commands...";
        Progress = 0;
        ProjectPath = projectPath;
        IsRunning = true;
        HasError = false;
        ErrorDetails = string.Empty;
    }

    public void ApplyProgress(WorkerProgressEvent progressEvent)
    {
        Stage = string.IsNullOrWhiteSpace(progressEvent.Stage) ? Stage : progressEvent.Stage;
        Message = string.IsNullOrWhiteSpace(progressEvent.Message) ? Message : progressEvent.Message;
        Progress = progressEvent.Progress;
        Logs.Add(new LogEntryViewModel
        {
            Stage = progressEvent.Stage,
            Message = progressEvent.Message,
            IsError = progressEvent.IsError
        });

        if (progressEvent.IsError)
        {
            AppendErrorDetails(progressEvent.Message);
        }
    }

    public void MarkComplete()
    {
        Stage = "Completed";
        Message = "The project is ready for exploration and querying.";
        Progress = 1;
        IsRunning = false;
        HasError = false;
    }

    public void MarkFailed(string error, string? details = null)
    {
        Stage = "Failed";
        Message = error;
        Logs.Add(new LogEntryViewModel
        {
            Stage = "error",
            Message = error,
            IsError = true
        });
        IsRunning = false;
        HasError = true;

        if (!string.IsNullOrWhiteSpace(details))
        {
            ErrorDetails = details;
        }
        else
        {
            AppendErrorDetails(error);
        }
    }

    private void AppendErrorDetails(string error)
    {
        HasError = true;

        if (string.IsNullOrWhiteSpace(ErrorDetails))
        {
            ErrorDetails = error;
            return;
        }

        if (!ErrorDetails.Contains(error, StringComparison.Ordinal))
        {
            ErrorDetails = $"{ErrorDetails}{Environment.NewLine}{Environment.NewLine}-----{Environment.NewLine}{Environment.NewLine}{error}";
        }
    }

    private void CopyErrorDetails()
    {
        if (string.IsNullOrWhiteSpace(ErrorDetails))
        {
            return;
        }

        Clipboard.SetText(ErrorDetails);
    }
}
