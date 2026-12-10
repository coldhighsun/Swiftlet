using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Swiftlet.Desktop.Controls;
using Avalonia.VisualTree;
using Swiftlet.Desktop.Hosting;
using Swiftlet.Desktop.ViewModels.Main;

namespace Swiftlet.Desktop.Views;

/// <summary>
/// The main application window.
/// </summary>
public partial class MainWindow : Window
{
    /// <summary>
    /// How often the view reloads the cache, so messages synchronized in the background appear.
    /// </summary>
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(30);

    /// <summary>
    /// How long the search box has to rest before the typed text is searched.
    /// </summary>
    private static readonly TimeSpan SearchDebounce = TimeSpan.FromMilliseconds(400);

    /// <summary>
    /// The timer that starts the search once typing paused.
    /// </summary>
    private readonly DispatcherTimer _searchTimer;

    /// <summary>
    /// The timer that periodically refreshes the view.
    /// </summary>
    private DispatcherTimer? _refreshTimer;

    /// <summary>
    /// Shows the preview of the attachment the pointer rests on.
    /// </summary>
    private readonly AttachmentHoverController _attachmentHover;

    /// <summary>
    /// Whether the message list still has to take the keyboard focus once the window is active again.
    /// </summary>
    private bool _focusListOnActivation;

    /// <summary>
    /// Initializes a new instance of the <see cref="MainWindow"/> class.
    /// </summary>
    public MainWindow()
    {
        InitializeComponent();

        _searchTimer = new DispatcherTimer(SearchDebounce, DispatcherPriority.Normal, OnSearchTimerTick);
        _searchTimer.Stop();
        SearchBox.TextChanged += (_, _) =>
        {
            // Restarting the timer waits for a pause in typing.
            _searchTimer.Stop();
            _searchTimer.Start();
        };

        // Enter searches at once through the key binding, so the pending delayed search would only repeat it.
        SearchBox.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                _searchTimer.Stop();
            }
        }, RoutingStrategies.Tunnel);

        // Only tried on Windows; other systems keep their title bar above the top row.
        MergedTitleBar.Apply(this, OperatingSystem.IsWindows());
        AccountTreeBehavior.Attach(FolderTree, AccountDropLine, (node, index) => (DataContext as MainWindowViewModel)?.MoveAccountAsync(node, index) ?? Task.CompletedTask);

        // After the account behavior: it answers its own drags first, this one every other drag.
        LabelDragBehavior.Attach(
            FolderTree,
            AccountDropLine,
            node => (DataContext as MainWindowViewModel)?.GetLabelSiblings(node),
            (node, index) => (DataContext as MainWindowViewModel)?.MoveLabelAsync(node, index) ?? Task.CompletedTask);
        Opened += OnOpenedAsync;
        Closed += OnClosed;
        Activated += OnActivated;

        // Tunnelling runs before the list changes its selection, which is what the view model has to know in advance.
        MessageList.AddHandler(PointerPressedEvent, OnMessagePressed, RoutingStrategies.Tunnel);

        // The key labelled "delete" on a Mac keyboard sends Backspace; Key.Delete is only fn+delete there.
        if (OperatingSystem.IsMacOS())
        {
            MessageList.KeyDown += OnMessageListKeyDown;
        }

        _attachmentHover = AttachmentHoverBehavior.Attach(this, () => DataContext as MainWindowViewModel);
    }

    /// <summary>
    /// Follows the view model, so the list can take back the keyboard focus after rows were removed.
    /// </summary>
    /// <param name="e">The event arguments.</param>
    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is MainWindowViewModel viewModel)
        {
            viewModel.MessageListFocusRequested -= OnMessageListFocusRequested;
            viewModel.MessageListFocusRequested += OnMessageListFocusRequested;
            viewModel.MessageMenuCloseRequested -= OnMessageMenuCloseRequested;
            viewModel.MessageMenuCloseRequested += OnMessageMenuCloseRequested;
        }
    }

    /// <summary>
    /// Closes the message context menu when the view model reports that no message is left for its entries to act on.
    /// </summary>
    /// <param name="sender">The view model.</param>
    /// <param name="e">The event arguments.</param>
    private void OnMessageMenuCloseRequested(object? sender, EventArgs e)
    {
        MessageList.ContextMenu?.Close();
    }

    /// <summary>
    /// Deletes the selected messages on Backspace, which is the "delete" key of a Mac keyboard.
    /// </summary>
    /// <param name="sender">The event sender.</param>
    /// <param name="e">The event arguments.</param>
    private void OnMessageListKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Back && e.KeyModifiers == KeyModifiers.None
            && DataContext is MainWindowViewModel viewModel
            && viewModel.DeleteSelectedCommand.CanExecute(null))
        {
            viewModel.DeleteSelectedCommand.Execute(null);
            e.Handled = true;
        }
    }

    /// <summary>
    /// Gives the keyboard focus to the message list, unless the user is typing somewhere else. The window may still be
    /// inactive while a confirmation dialog closes, so the focus is set again once it is activated.
    /// </summary>
    /// <param name="sender">The view model.</param>
    /// <param name="e">The event arguments.</param>
    private void OnMessageListFocusRequested(object? sender, EventArgs e)
    {
        _focusListOnActivation = true;

        // Posted, because a dialog that asked for the deletion hands the focus back to the window as it closes.
        Dispatcher.UIThread.Post(FocusMessageList, DispatcherPriority.Background);
    }

    /// <summary>
    /// Focuses the message list when a deletion asked for it and the user is not typing in a text box.
    /// </summary>
    private void FocusMessageList()
    {
        if (FocusManager?.GetFocusedElement() is TextBox)
        {
            _focusListOnActivation = false;
            return;
        }

        // Focus the selected row (the focused row is what the key binding of the list sees); fall back to the list itself.
        var container = MessageList.SelectedItem is { } selected ? MessageList.ContainerFromItem(selected) : null;
        _ = container?.Focus() ?? MessageList.Focus();
        if (IsActive)
        {
            _focusListOnActivation = false;
        }
    }

    /// <summary>
    /// Completes a focus request that arrived while the window was inactive (the dialog was still closing).
    /// </summary>
    /// <param name="sender">The window.</param>
    /// <param name="e">The event arguments.</param>
    private void OnActivated(object? sender, EventArgs e)
    {
        if (_focusListOnActivation)
        {
            Dispatcher.UIThread.Post(FocusMessageList, DispatcherPriority.Background);
        }
    }

    /// <summary>
    /// Loads the data once the window is shown and starts the periodic refresh.
    /// </summary>
    /// <param name="sender">The event sender.</param>
    /// <param name="e">The event arguments.</param>
    private async void OnOpenedAsync(object? sender, EventArgs e)
    {
        // Opened is raised again whenever a window hidden in the tray is shown, but loading happens only once.
        Opened -= OnOpenedAsync;
        if (DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }

        _refreshTimer = new DispatcherTimer(RefreshInterval, DispatcherPriority.Background, async (_, _) => await viewModel.RefreshAsync());
        _refreshTimer.Start();
        await viewModel.InitializeAsync();
    }

    /// <summary>
    /// Searches the typed text once typing has paused.
    /// </summary>
    /// <param name="sender">The event sender.</param>
    /// <param name="e">The event arguments.</param>
    private async void OnSearchTimerTick(object? sender, EventArgs e)
    {
        _searchTimer.Stop();
        if (DataContext is MainWindowViewModel viewModel)
        {
            await viewModel.SearchIfChangedAsync();
        }
    }

    /// <summary>
    /// Puts the cursor into the search box and selects its text, as the "Search" menu entry does.
    /// </summary>
    public void FocusSearch()
    {
        if (SearchBox.IsEffectivelyVisible)
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
        }
    }

    /// <summary>
    /// Hands the focus to the button that shows the search conditions again, since the focused button is about to leave
    /// with them.
    /// </summary>
    /// <param name="sender">The button that hides the conditions.</param>
    /// <param name="e">The event arguments.</param>
    private void OnCollapseFiltersClick(object? sender, RoutedEventArgs e)
    {
        FilterToggle.Focus();
    }

    /// <summary>
    /// Hides the search conditions on Escape, unless one of their lists or calendars is open and closes instead.
    /// </summary>
    /// <param name="sender">The panel of the conditions.</param>
    /// <param name="e">The event arguments.</param>
    private void OnSearchFiltersKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape
            || DataContext is not MainWindowViewModel viewModel
            || SearchFilters.GetVisualDescendants().Any(c => c is CalendarDatePicker { IsDropDownOpen: true } or ComboBox { IsDropDownOpen: true }))
        {
            return;
        }

        e.Handled = true;
        FilterToggle.Focus();
        viewModel.Filter.IsExpanded = false;
    }

    /// <summary>
    /// Reads the current day when a calendar of the search opens, so it offers the days up to today.
    /// </summary>
    /// <param name="sender">The date picker.</param>
    /// <param name="e">The event arguments.</param>
    private void OnSearchCalendarOpened(object? sender, EventArgs e)
    {
        (DataContext as MainWindowViewModel)?.Filter.RefreshToday();
    }

    /// <summary>
    /// Asks the view model for the next page of messages when the list is scrolled to within one screen of its end.
    /// </summary>
    /// <param name="sender">The event sender.</param>
    /// <param name="e">The event arguments.</param>
    private async void OnMessageListScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (e.Source is not ScrollViewer scroller || DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }

        var remaining = scroller.Extent.Height - scroller.Offset.Y - scroller.Viewport.Height;
        if (remaining <= scroller.Viewport.Height)
        {
            // LoadMoreAsync reports failures in the status line itself; the event handler boundary only needs the call.
            await viewModel.LoadMoreAsync();
        }
    }

    /// <summary>
    /// Opens the window of a double-clicked message. The first click has selected it already, so it counts as read; a
    /// double click that leaves another message selected (the scroll bar, taking a row out of the selection) does nothing.
    /// </summary>
    /// <param name="sender">The message list.</param>
    /// <param name="e">The event arguments.</param>
    private void OnMessageListDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is MainWindowViewModel viewModel
            && (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext is MessageItemViewModel item
            && ReferenceEquals(item, viewModel.SelectedMessage))
        {
            viewModel.OpenMessageWindow(item);
        }
    }

    /// <summary>
    /// Tells the view model how a message row was pressed: a right-click selects it without marking it read.
    /// </summary>
    /// <param name="sender">The message list.</param>
    /// <param name="e">The event arguments.</param>
    private void OnMessagePressed(object? sender, PointerPressedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel viewModel
            || (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext is not MessageItemViewModel item)
        {
            return;
        }

        var point = e.GetCurrentPoint(this).Properties;
        if (point.IsRightButtonPressed)
        {
            viewModel.BeginContextSelection(item);
        }
        else if (point.IsLeftButtonPressed && e.KeyModifiers == KeyModifiers.None)
        {
            viewModel.OpenClickedMessage(item);
        }
    }

    /// <summary>
    /// Fills the "move to" and "add to contacts" submenus for the selection the context menu was opened on.
    /// </summary>
    /// <param name="sender">The event sender.</param>
    /// <param name="e">The event arguments.</param>
    private void OnMessageMenuOpening(object? sender, CancelEventArgs e)
    {
        var viewModel = DataContext as MainWindowViewModel;
        viewModel?.RefreshMoveTargets();
        viewModel?.RefreshLabelTargets();
        viewModel?.RefreshContactTargets();
        viewModel?.RefreshAiMenu();
        viewModel?.RefreshReadMenu();
    }

    /// <summary>
    /// Stops the periodic refresh and the sync-triggered refreshes.
    /// </summary>
    /// <param name="sender">The event sender.</param>
    /// <param name="e">The event arguments.</param>
    private void OnClosed(object? sender, EventArgs e)
    {
        if (DataContext is MainWindowViewModel closing)
        {
            closing.MessageListFocusRequested -= OnMessageListFocusRequested;
            closing.MessageMenuCloseRequested -= OnMessageMenuCloseRequested;
        }

        _refreshTimer?.Stop();
        _searchTimer.Stop();
        _attachmentHover.Leave();
        (DataContext as MainWindowViewModel)?.Dispose();
    }
}
