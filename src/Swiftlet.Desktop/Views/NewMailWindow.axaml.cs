using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;

namespace Swiftlet.Desktop.Views;

/// <summary>
/// The pop-up announcing new mail, in the bottom right corner of the primary screen.
/// </summary>
public sealed partial class NewMailWindow : Window
{
    /// <summary>
    /// The distance to the edges of the screen, in device-independent units.
    /// </summary>
    private const double EdgeMargin = 16;

    /// <summary>
    /// The view model whose copy requests this window serves.
    /// </summary>
    private ViewModels.NewMailViewModel? _viewModel;

    /// <summary>
    /// Initializes a new instance of the <see cref="NewMailWindow"/> class.
    /// </summary>
    public NewMailWindow()
    {
        InitializeComponent();
        Opened += (_, _) => MoveToCorner();

        // The height follows the content, so the window moves when a longer subject arrives.
        SizeChanged += (_, _) => MoveToCorner();
        DataContextChanged += OnDataContextChanged;
        Closed += (_, _) => Detach();
    }

    /// <summary>
    /// Detaches this window from the view model it serves, so nothing calls a closed window.
    /// </summary>
    private void Detach()
    {
        if (_viewModel is not null)
        {
            _viewModel.CopyHandler = null;
            _viewModel = null;
        }
    }

    /// <summary>
    /// Serves the copy requests of the new view model.
    /// </summary>
    /// <param name="sender">The event sender.</param>
    /// <param name="e">The event arguments.</param>
    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        Detach();
        _viewModel = DataContext as ViewModels.NewMailViewModel;
        if (_viewModel is not null)
        {
            _viewModel.CopyHandler = CopyToClipboardAsync;
        }
    }

    /// <summary>
    /// Puts a verification code on the clipboard. This window's own clipboard is used, because the pop-up is never the
    /// active window.
    /// </summary>
    /// <param name="code">The code.</param>
    /// <returns><see langword="true"/> if the clipboard took it.</returns>
    private async Task<bool> CopyToClipboardAsync(string code)
    {
        if (Clipboard is not { } clipboard)
        {
            return false;
        }

        try
        {
            await clipboard.SetTextAsync(code);
            return true;
        }
#pragma warning disable CA1031 // Another program holding the clipboard fails in platform specific ways; the pop-up then says so.
        catch (Exception)
#pragma warning restore CA1031
        {
            return false;
        }
    }

    /// <summary>
    /// Computes where a window sits in the bottom right corner of a screen.
    /// </summary>
    /// <param name="workingArea">The usable part of the screen, in pixels.</param>
    /// <param name="size">The window size, in device-independent units.</param>
    /// <param name="scaling">The pixels per device-independent unit.</param>
    /// <returns>The position of the top left corner, in pixels.</returns>
    internal static PixelPoint CornerPosition(PixelRect workingArea, Size size, double scaling)
    {
        var width = (int)Math.Ceiling((size.Width + EdgeMargin) * scaling);
        var height = (int)Math.Ceiling((size.Height + EdgeMargin) * scaling);
        return new PixelPoint(workingArea.Right - width, workingArea.Bottom - height);
    }

    /// <summary>
    /// Places the window; some window systems (Wayland) ignore the request.
    /// </summary>
    private void MoveToCorner()
    {
        if ((Screens.Primary ?? (Screens.All.Count > 0 ? Screens.All[0] : null)) is { } screen)
        {
            Position = CornerPosition(screen.WorkingArea, Bounds.Size, screen.Scaling);
        }
    }
}
