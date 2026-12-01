using System.Windows.Input;
using Swiftlet.Desktop.ViewModels.Ai;

namespace Swiftlet.Desktop.ViewModels.Main;

/// <summary>
/// What the shared message action bar needs from the view model behind it: the main window (acting on the selected
/// message) and a message window (acting on its own message) both provide it.
/// </summary>
public interface IReaderActionSource
{
    /// <summary>
    /// Gets the command that replies to the message.
    /// </summary>
    ICommand ReplyCommand { get; }

    /// <summary>
    /// Gets the command that forwards the message.
    /// </summary>
    ICommand ForwardCommand { get; }

    /// <summary>
    /// Gets the command that toggles the star of the message.
    /// </summary>
    ICommand ToggleFlagCommand { get; }

    /// <summary>
    /// Gets the command that deletes the message.
    /// </summary>
    ICommand DeleteMessageCommand { get; }

    /// <summary>
    /// Gets the command that archives the message.
    /// </summary>
    ICommand ArchiveMessageCommand { get; }

    /// <summary>
    /// Gets the message the actions apply to, or <see langword="null"/> when there is none.
    /// </summary>
    MessageItemViewModel? ActionMessage { get; }

    /// <summary>
    /// Gets the AI panel of the message, or <see langword="null"/> when there is none.
    /// </summary>
    AiAssistViewModel? AiAssist { get; }
}
