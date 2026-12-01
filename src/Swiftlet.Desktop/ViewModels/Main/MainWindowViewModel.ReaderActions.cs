using System.Windows.Input;

namespace Swiftlet.Desktop.ViewModels.Main;

/// <summary>
/// The part of the main window view model that feeds the shared message action bar with the selected message.
/// </summary>
public sealed partial class MainWindowViewModel : IReaderActionSource
{
    /// <inheritdoc />
    ICommand IReaderActionSource.ReplyCommand => ReplyCommand;

    /// <inheritdoc />
    ICommand IReaderActionSource.ForwardCommand => ForwardCommand;

    /// <inheritdoc />
    ICommand IReaderActionSource.ToggleFlagCommand => ToggleFlagCommand;

    /// <inheritdoc />
    ICommand IReaderActionSource.DeleteMessageCommand => DeleteSelectedCommand;

    /// <inheritdoc />
    ICommand IReaderActionSource.ArchiveMessageCommand => ArchiveSelectedCommand;

    /// <inheritdoc />
    public MessageItemViewModel? ActionMessage => SelectedMessage;
}
