using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Swiftlet.Desktop.ViewModels.Ai;
using Swiftlet.Desktop.ViewModels.Compose;

namespace Swiftlet.Desktop.Views;

/// <summary>
/// The window for composing a message.
/// </summary>
public partial class ComposeWindow : Window
{
    /// <summary>
    /// The smallest height while the writing help is open, so the message being written stays visible above it.
    /// </summary>
    private const double MinHeightWithAssist = 620;

    /// <summary>
    /// The smallest height without the writing help, as set in the markup.
    /// </summary>
    private readonly double _minHeight;

    /// <summary>
    /// The writing help being followed, if any.
    /// </summary>
    private ComposeAssistViewModel? _assist;

    /// <summary>
    /// How often the draft is saved while the content changes.
    /// </summary>
    private static readonly TimeSpan AutoSaveInterval = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Runs the draft saves.
    /// </summary>
    private readonly DispatcherTimer _autoSaveTimer;

    /// <summary>
    /// Whether the draft was saved while closing, so the next close goes through.
    /// </summary>
    private bool _flushed;

    /// <summary>
    /// Whether the window is already preparing to close, so another close request is ignored.
    /// </summary>
    private bool _closing;

    /// <summary>
    /// Whether closing already failed to save the draft once; the next close then goes through anyway.
    /// </summary>
    private bool _flushFailedOnce;

    /// <summary>
    /// The view model being followed, if any.
    /// </summary>
    private ComposeViewModel? _viewModel;

    /// <summary>
    /// Initializes a new instance of the <see cref="ComposeWindow"/> class.
    /// </summary>
    public ComposeWindow()
    {
        InitializeComponent();
        _minHeight = MinHeight;

        // The drag events only bubble (a tunnelling handler is never called for them), and the text boxes inside the card
        // take drags for themselves and mark them handled, hence also handled events.
        const RoutingStrategies Bubble = RoutingStrategies.Bubble;
        AddHandler(DragDrop.DragOverEvent, OnFileDragOver, Bubble, handledEventsToo: true);
        AddHandler(DragDrop.DragLeaveEvent, OnFileDragLeave, Bubble, handledEventsToo: true);
        AddHandler(DragDrop.DropEvent, OnFileDrop, Bubble, handledEventsToo: true);
        _autoSaveTimer = new DispatcherTimer { Interval = AutoSaveInterval };
        _autoSaveTimer.Tick += OnAutoSaveTick;
    }

    /// <inheritdoc />
    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        _autoSaveTimer.Start();
    }

    /// <summary>
    /// Saves the draft when the content changed since the last save.
    /// </summary>
    /// <param name="sender">The event sender.</param>
    /// <param name="e">The event arguments.</param>
    private async void OnAutoSaveTick(object? sender, EventArgs e)
    {
        if (_viewModel is not null)
        {
            await _viewModel.AutoSaveDraftAsync();
        }
    }

    /// <summary>
    /// Saves the draft before the window closes. The window closes at once; the draft is uploaded in the background.
    /// </summary>
    /// <param name="e">The event arguments.</param>
    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        _autoSaveTimer.Stop();
        if (e.Cancel || _flushed || _viewModel is not { HasUnsavedDraft: true } viewModel)
        {
            return;
        }

        if (_flushFailedOnce)
        {
            // The editor could not be read before and the user closes again: leave without a draft.
            return;
        }

        e.Cancel = true;
        if (_closing)
        {
            // A second click on close while the editor is being read.
            return;
        }

        _closing = true;
        if (await viewModel.PrepareCloseAsync())
        {
            // The window goes at once; uploading the draft takes a network round trip and goes on without it.
            _flushed = true;
            _ = viewModel.FlushDraftInBackgroundAsync();
            Close();
        }
        else
        {
            // Keeping the window open lets the user copy the text; closing again goes through.
            _flushFailedOnce = true;
            _closing = false;
            _autoSaveTimer.Start();
        }
    }

    /// <summary>
    /// Accepts files dragged over the window and outlines the message card to show where they land.
    /// </summary>
    /// <param name="sender">The event sender.</param>
    /// <param name="e">The event arguments.</param>
    private void OnFileDragOver(object? sender, DragEventArgs e)
    {
        if (HasFiles(e))
        {
            // The effect has to be one the drag source allows: Explorer offers only a link for some items, and answering
            // with another effect makes the drop impossible.
            var allowed = e.DragEffects;
            e.DragEffects = allowed.HasFlag(DragDropEffects.Copy)
                ? DragDropEffects.Copy
                : allowed.HasFlag(DragDropEffects.Link) ? DragDropEffects.Link : allowed & DragDropEffects.Move;
            // A style class paints the outline, so the accent brush is resolved for the current theme by the style.
            Card.Classes.Set("dropTarget", true);

            e.Handled = true;
        }
    }

    /// <summary>
    /// Tells whether a drag carries files. Asking for the files is the reliable test: the format list of a system drag is
    /// not always reported as <see cref="DataFormat.File"/>.
    /// </summary>
    /// <param name="e">The event arguments.</param>
    /// <returns><see langword="true"/> if there is at least one file.</returns>
    private static bool HasFiles(DragEventArgs e)
    {
        return e.DataTransfer.Contains(DataFormat.File) || e.DataTransfer.TryGetFiles() is { Length: > 0 };
    }

    /// <summary>
    /// Removes the outline when the drag leaves the window.
    /// </summary>
    /// <param name="sender">The event sender.</param>
    /// <param name="e">The event arguments.</param>
    private void OnFileDragLeave(object? sender, DragEventArgs e)
    {
        Card.Classes.Set("dropTarget", false);
    }

    /// <summary>
    /// Adds the dropped files as attachments.
    /// </summary>
    /// <param name="sender">The event sender.</param>
    /// <param name="e">The event arguments.</param>
    private void OnFileDrop(object? sender, DragEventArgs e)
    {
        Card.Classes.Set("dropTarget", false);
        var files = e.DataTransfer.TryGetFiles();
        if (files is null || _viewModel is null)
        {
            return;
        }

        // Items without a local path (for example virtual files) cannot be read from disk; the view model refuses them.
        _viewModel.AddAttachmentPaths(files.Select(f => f.TryGetLocalPath()));
        e.Handled = true;
    }

    /// <inheritdoc />
    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_assist is not null)
        {
            _assist.PropertyChanged -= OnAssistChanged;
        }

        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= OnViewModelChanged;
            _viewModel.ReadEditorAsync = null;
        }

        _viewModel = DataContext as ComposeViewModel;
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged += OnViewModelChanged;
            _viewModel.ReadEditorAsync = HtmlEditor.ReadAsync;
        }

        _assist = _viewModel?.Assist;
        if (_assist is not null)
        {
            _assist.PropertyChanged += OnAssistChanged;
        }
    }

    /// <summary>
    /// Moves to the Cc field when it appears.
    /// </summary>
    /// <param name="sender">The event sender.</param>
    /// <param name="e">The event arguments.</param>
    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ComposeViewModel.IsCcBccShown) && _viewModel!.IsCcBccShown)
        {
            // Posted, because the field cannot take the focus before the binding has made it visible.
            Dispatcher.UIThread.Post(() => CcBox.Focus());
        }
    }

    /// <summary>
    /// Makes the selected text bold.
    /// </summary>
    /// <param name="sender">The event sender.</param>
    /// <param name="e">The event arguments.</param>
    private async void OnBold(object? sender, RoutedEventArgs e)
    {
        await HtmlEditor.ExecuteAsync("bold");
    }

    /// <summary>
    /// Makes the selected text italic.
    /// </summary>
    /// <param name="sender">The event sender.</param>
    /// <param name="e">The event arguments.</param>
    private async void OnItalic(object? sender, RoutedEventArgs e)
    {
        await HtmlEditor.ExecuteAsync("italic");
    }

    /// <summary>
    /// Turns the selected lines into a bulleted list.
    /// </summary>
    /// <param name="sender">The event sender.</param>
    /// <param name="e">The event arguments.</param>
    private async void OnBulletList(object? sender, RoutedEventArgs e)
    {
        await HtmlEditor.ExecuteAsync("insertUnorderedList");
    }

    /// <summary>
    /// Turns the selected lines into a numbered list.
    /// </summary>
    /// <param name="sender">The event sender.</param>
    /// <param name="e">The event arguments.</param>
    private async void OnNumberList(object? sender, RoutedEventArgs e)
    {
        await HtmlEditor.ExecuteAsync("insertOrderedList");
    }

    /// <summary>
    /// Turns the selected lines into a quotation, or back.
    /// </summary>
    /// <param name="sender">The event sender.</param>
    /// <param name="e">The event arguments.</param>
    private async void OnQuote(object? sender, RoutedEventArgs e)
    {
        await HtmlEditor.ExecuteAsync("quote");
    }

    /// <summary>
    /// Sets the selected text as code.
    /// </summary>
    /// <param name="sender">The event sender.</param>
    /// <param name="e">The event arguments.</param>
    private async void OnCode(object? sender, RoutedEventArgs e)
    {
        await HtmlEditor.ExecuteAsync("code");
    }

    /// <summary>
    /// Makes room when the writing help opens.
    /// </summary>
    /// <param name="sender">The event sender.</param>
    /// <param name="e">The event arguments.</param>
    private void OnAssistChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(ComposeAssistViewModel.IsOpen))
        {
            return;
        }

        MinHeight = _assist!.IsOpen ? MinHeightWithAssist : _minHeight;
        if (Bounds.Height < MinHeight)
        {
            Height = MinHeight;
        }
    }
}
