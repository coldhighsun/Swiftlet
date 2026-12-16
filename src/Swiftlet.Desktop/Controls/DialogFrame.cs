using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;

namespace Swiftlet.Desktop.Controls;

/// <summary>
/// The frame of a dialog: a title row drawn by the application, with the window title and a close button, above the
/// content. As the content of a window it replaces the system title bar; the system still draws the window border and
/// resizes the window. A dialog that ends in buttons lists them in <see cref="Footer"/>; the frame draws the bar below the
/// content, gives every button the same width and puts them at the right, so the dialogs look alike.
/// </summary>
public sealed class DialogFrame : ContentControl
{
    /// <summary>
    /// Identifies the <see cref="Title"/> property.
    /// </summary>
    public static readonly StyledProperty<string?> TitleProperty =
        AvaloniaProperty.Register<DialogFrame, string?>(nameof(Title));

    /// <summary>
    /// Identifies the <see cref="CloseCommand"/> property.
    /// </summary>
    public static readonly StyledProperty<ICommand?> CloseCommandProperty =
        AvaloniaProperty.Register<DialogFrame, ICommand?>(nameof(CloseCommand));

    /// <summary>
    /// The height of the title row the frame draws, in device independent pixels.
    /// </summary>
    private const double TitleRowHeight = 40;

    /// <summary>
    /// The binding of <see cref="Title"/> to the title of the window.
    /// </summary>
    private IDisposable? _titleBinding;

    /// <summary>
    /// Whether the window heights already lost the title row, so that attaching again does not take it off twice.
    /// </summary>
    private bool _heightsAdjusted;

    /// <summary>
    /// The close button of the applied template.
    /// </summary>
    private Button? _closeButton;

    /// <summary>
    /// The bar of the applied template that holds <see cref="Footer"/>.
    /// </summary>
    private Border? _footerBar;

    /// <summary>
    /// Initializes a new instance of the <see cref="DialogFrame"/> class.
    /// </summary>
    public DialogFrame()
    {
        Footer.CollectionChanged += (_, _) => UpdateFooterBar();
    }

    /// <summary>
    /// Gets the buttons of the dialog, in the order they appear from left to right: cancel first, the main action last.
    /// The bar is hidden while there are none.
    /// </summary>
    public Avalonia.Controls.Controls Footer { get; } = [];

    /// <summary>
    /// Gets the text of the title row; it follows the title of the window.
    /// </summary>
    public string? Title
    {
        get => GetValue(TitleProperty);
        private set => SetValue(TitleProperty, value);
    }

    /// <summary>
    /// Gets or sets what the close button does. Without a command it closes the window; a dialog that may hold a close
    /// back sets one, because a close requested by code is not the close of the user.
    /// </summary>
    public ICommand? CloseCommand
    {
        get => GetValue(CloseCommandProperty);
        set => SetValue(CloseCommandProperty, value);
    }

    /// <inheritdoc />
    protected override void OnAttachedToLogicalTree(LogicalTreeAttachmentEventArgs e)
    {
        base.OnAttachedToLogicalTree(e);

        // The logical tree is attached as soon as the content is assigned, so this happens before the window is shown.
        if (Parent is not Window window)
        {
            return;
        }

        // There is no button to restore a maximized dialog, so a double click on the title row must not maximize it.
        window.CanMaximize = false;

        if (UsesCustomChrome(OperatingSystem.IsMacOS()))
        {
            window.WindowDecorations = WindowDecorations.BorderOnly;
            window.ExtendClientAreaToDecorationsHint = true;
            _titleBinding = Bind(TitleProperty, window.GetObservable(Window.TitleProperty));
            return;
        }

        // macOS keeps its own title bar with the window buttons. Fixed heights were written with the title row in them, and
        // the system title bar is not part of the client area, so the row's height comes off again.
        if (_heightsAdjusted)
        {
            return;
        }

        _heightsAdjusted = true;
        window.Height = WithoutTitleRow(window.Height);
        window.MinHeight = WithoutTitleRow(window.MinHeight);
        window.MaxHeight = WithoutTitleRow(window.MaxHeight);
    }

    /// <summary>
    /// Tells whether the frame draws its own title row. macOS dialogs keep the system title bar, because a copy of it
    /// would sit on the wrong side and lack the window states of the system.
    /// </summary>
    /// <param name="isMacOS">Whether the application runs on macOS.</param>
    /// <returns><see langword="true"/> when the frame draws the title row.</returns>
    internal static bool UsesCustomChrome(bool isMacOS) => !isMacOS;

    /// <summary>
    /// Takes the height of the title row off a window height; unset and unbounded values stay as they are.
    /// </summary>
    /// <param name="height">The height.</param>
    /// <returns>The height without the title row.</returns>
    internal static double WithoutTitleRow(double height) =>
        double.IsNaN(height) || double.IsInfinity(height) || height <= TitleRowHeight ? height : height - TitleRowHeight;

    /// <inheritdoc />
    protected override void OnDetachedFromLogicalTree(LogicalTreeAttachmentEventArgs e)
    {
        _titleBinding?.Dispose();
        _titleBinding = null;
        base.OnDetachedFromLogicalTree(e);
    }

    /// <inheritdoc />
    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnApplyTemplate(e);
        if (_closeButton is not null)
        {
            _closeButton.Click -= OnCloseClick;
        }

        _closeButton = e.NameScope.Find<Button>("TitleCloseButton");
        if (_closeButton is not null)
        {
            _closeButton.Click += OnCloseClick;
        }

        if (e.NameScope.Find<Border>("PART_TitleRow") is { } titleRow)
        {
            titleRow.IsVisible = UsesCustomChrome(OperatingSystem.IsMacOS());
        }

        _footerBar = e.NameScope.Find<Border>("PART_Footer");
        if (e.NameScope.Find<ItemsControl>("PART_FooterItems") is { } items)
        {
            items.ItemsSource = Footer;
        }

        UpdateFooterBar();
    }

    /// <summary>
    /// Shows the footer bar only while there are buttons in it.
    /// </summary>
    private void UpdateFooterBar()
    {
        _footerBar?.IsVisible = Footer.Count > 0;
    }

    /// <summary>
    /// Runs the close command, or closes the window when there is none.
    /// </summary>
    /// <param name="sender">The close button.</param>
    /// <param name="e">The event data.</param>
    private void OnCloseClick(object? sender, RoutedEventArgs e)
    {
        if (CloseCommand is { } command)
        {
            if (command.CanExecute(null))
            {
                command.Execute(null);
            }

            return;
        }

        (Parent as Window)?.Close();
    }
}
