using Microsoft.Extensions.Logging;
using Swiftlet.Application.Labels;
using Swiftlet.Desktop.Localization;
using Swiftlet.Desktop.Services;
using Swiftlet.Desktop.ViewModels.Main;
using Swiftlet.Domain.Labels;

namespace Swiftlet.Desktop.ViewModels;

/// <summary>
/// What a label operation did.
/// </summary>
/// <param name="Attempted">Whether a change was sent; <see langword="false"/> when the user cancelled or nothing changed.</param>
/// <param name="Error">The localized error to show when the change failed or was refused, otherwise <see langword="null"/>.</param>
public sealed record LabelChange(bool Attempted, string? Error)
{
    /// <summary>
    /// Gets the result of an operation that sent nothing.
    /// </summary>
    public static LabelChange None { get; } = new(false, null);
}

/// <summary>
/// Edits and deletes labels and label groups of the tree: asks the user, sends the commands and turns refusals into text.
/// The main window and the label manager share it.
/// </summary>
/// <param name="dispatcher">The request dispatcher.</param>
/// <param name="dialogs">The dialog service.</param>
/// <param name="localizer">The localizer.</param>
/// <param name="logger">Reports a failure; optional.</param>
public sealed class LabelEditor(IRequestDispatcher dispatcher, IDialogService dialogs, ILocalizer localizer, ILogger? logger = null)
{
    /// <summary>
    /// Edits the name and color of a label.
    /// </summary>
    /// <param name="node">The label node.</param>
    /// <returns>What happened.</returns>
    public async Task<LabelChange> EditAsync(LabelNodeViewModel node)
    {
        ArgumentNullException.ThrowIfNull(node);
        var edit = await dialogs.ShowEditLabelAsync(node.Name, node.Color);
        if (edit?.Color is not { } color
            || (string.Equals(edit.Name, node.Name, StringComparison.Ordinal) && string.Equals(color, node.Color, StringComparison.OrdinalIgnoreCase)))
        {
            return LabelChange.None;
        }

        return await ChangeAsync(localizer["Error_EditLabel"], () => dispatcher.SendAsync(new UpdateLabelCommand(node.Label.Id, edit.Name, color)));
    }

    /// <summary>
    /// Deletes a label after a confirmation; the messages that carried it are kept.
    /// </summary>
    /// <param name="node">The label node.</param>
    /// <returns>What happened.</returns>
    public async Task<LabelChange> DeleteAsync(LabelNodeViewModel node)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (!await dialogs.ConfirmAsync(
                localizer["LabelDelete_ConfirmTitle"],
                localizer.Format("LabelDelete_Confirm", node.Name),
                localizer["Toolbar_Delete"]))
        {
            return LabelChange.None;
        }

        return await ChangeAsync(localizer["Error_DeleteLabel"], () => dispatcher.SendAsync(new DeleteLabelCommand(node.Label.Id)));
    }

    /// <summary>
    /// Renames a group, which gives every label below it the new prefix.
    /// </summary>
    /// <param name="node">The group node.</param>
    /// <returns>What happened.</returns>
    public async Task<LabelChange> RenameGroupAsync(LabelGroupNodeViewModel node)
    {
        ArgumentNullException.ThrowIfNull(node);
        var edit = await dialogs.ShowEditLabelAsync(node.Path, null);
        if (edit is null || string.Equals(LabelPath.Normalize(edit.Name), node.Path, StringComparison.Ordinal))
        {
            return LabelChange.None;
        }

        return await ChangeAsync(localizer["Error_EditLabel"], () => dispatcher.SendAsync(new RenameLabelGroupCommand(node.Path, edit.Name)));
    }

    /// <summary>
    /// Deletes a group with every label below it, after a confirmation; the messages are kept.
    /// </summary>
    /// <param name="node">The group node.</param>
    /// <returns>What happened.</returns>
    public async Task<LabelChange> DeleteGroupAsync(LabelGroupNodeViewModel node)
    {
        ArgumentNullException.ThrowIfNull(node);
        var count = LabelTreeBuilder.Labels(node).Count();
        if (!await dialogs.ConfirmAsync(
                localizer["LabelDelete_ConfirmTitle"],
                localizer.Format("LabelGroupDelete_Confirm", node.Path, count),
                localizer["Toolbar_Delete"]))
        {
            return LabelChange.None;
        }

        return await ChangeAsync(localizer["Error_DeleteLabel"], () => dispatcher.SendAsync(new DeleteLabelGroupCommand(node.Path)));
    }

    /// <summary>
    /// Runs a change of the stored labels and turns a refusal or failure into localized text.
    /// </summary>
    /// <param name="failure">The localized text that precedes the message of an unexpected error.</param>
    /// <param name="change">The change.</param>
    /// <returns>The outcome; always an attempt.</returns>
    private async Task<LabelChange> ChangeAsync(string failure, Func<Task> change)
    {
        try
        {
            await change();
            return new LabelChange(true, null);
        }
        catch (InvalidOperationException)
        {
            // The label commands signal a duplicate name this way; the exception text is English-only, so show localized text.
            return new LabelChange(true, localizer["Labels_ErrorDuplicate"]);
        }
        catch (ArgumentException)
        {
            // The domain rejects a blank or too long name or a malformed color.
            return new LabelChange(true, localizer["Labels_ErrorInvalid"]);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // This is the UI boundary: report storage failures to the user instead of crashing the application.
            logger?.LogError(ex, "Changing the labels failed");
            return new LabelChange(true, localizer.Format("Error_Format", failure, ex.Message));
        }
    }
}
