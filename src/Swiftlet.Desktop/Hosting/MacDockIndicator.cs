using System.ComponentModel;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Swiftlet.Application.Sync;
using Swiftlet.Desktop.Services;
using Swiftlet.Desktop.ViewModels;

namespace Swiftlet.Desktop.Hosting;

/// <summary>
/// Points out new mail on the macOS Dock icon: a badge with the unread inbox count, and one bounce for every arrival.
/// </summary>
public sealed class MacDockIndicator : IDisposable
{
    /// <summary>
    /// The largest count shown as a number; more is shown as this number with a plus.
    /// </summary>
    internal const int MaxShownCount = 999;

    /// <summary>
    /// The tray view model, which holds the unread inbox count.
    /// </summary>
    private readonly TrayViewModel _tray;

    /// <summary>
    /// The sync notifications.
    /// </summary>
    private readonly ISyncEvents _events;

    /// <summary>
    /// Marshals arrivals to the UI thread.
    /// </summary>
    private readonly IUiThread _uiThread;

    /// <summary>
    /// The Dock tile.
    /// </summary>
    private readonly IDockTile _tile;

    /// <summary>
    /// The logger.
    /// </summary>
    private readonly ILogger _logger;

    /// <summary>
    /// Whether the indicator was disposed.
    /// </summary>
    private volatile bool _disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="MacDockIndicator"/> class and shows the current count.
    /// </summary>
    /// <param name="tray">The tray view model.</param>
    /// <param name="events">The sync notifications.</param>
    /// <param name="uiThread">The UI thread marshaller.</param>
    /// <param name="tile">The Dock tile.</param>
    /// <param name="logger">The logger; optional.</param>
    public MacDockIndicator(TrayViewModel tray, ISyncEvents events, IUiThread uiThread, IDockTile tile, ILogger<MacDockIndicator>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(tray);
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(uiThread);
        ArgumentNullException.ThrowIfNull(tile);
        _tray = tray;
        _events = events;
        _uiThread = uiThread;
        _tile = tile;
        _logger = logger ?? NullLogger<MacDockIndicator>.Instance;
        ShowBadge();
        tray.PropertyChanged += OnTrayPropertyChanged;
        events.NewMailArrived += OnNewMailArrived;
    }

    /// <summary>
    /// Describes a count for the badge.
    /// </summary>
    /// <param name="unread">The unread count.</param>
    /// <returns>The text, or null when there is nothing unread.</returns>
    internal static string? BadgeText(int unread)
    {
        return unread <= 0 ? null : unread > MaxShownCount ? $"{MaxShownCount}+" : unread.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Stops following the unread count and the arrivals and removes the badge; call it on the UI thread.
    /// </summary>
    public void Dispose()
    {
        _disposed = true;
        _tray.PropertyChanged -= OnTrayPropertyChanged;
        _events.NewMailArrived -= OnNewMailArrived;
        _tile.SetBadge(null);
    }

    /// <summary>
    /// Shows the unread count on the icon.
    /// </summary>
    private void ShowBadge()
    {
        _tile.SetBadge(BadgeText(_tray.UnreadTotal));
    }

    /// <summary>
    /// Updates the badge after the unread count changed.
    /// </summary>
    /// <param name="sender">The event sender.</param>
    /// <param name="e">The event arguments.</param>
    private void OnTrayPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TrayViewModel.UnreadTotal))
        {
            ShowBadge();
        }
    }

    /// <summary>
    /// Bounces the icon once; may be called from any thread.
    /// </summary>
    /// <param name="sender">The event sender.</param>
    /// <param name="e">The event arguments.</param>
    private void OnNewMailArrived(object? sender, NewMailEventArgs e)
    {
        _ = BounceAsync();
    }

    /// <summary>
    /// Asks the icon to bounce on the UI thread.
    /// </summary>
    /// <returns>A task that completes when the icon was asked or the failure is logged.</returns>
    private async Task BounceAsync()
    {
        try
        {
            await _uiThread.InvokeAsync(() =>
            {
                if (!_disposed)
                {
                    _tile.RequestAttention();
                }

                return Task.CompletedTask;
            });
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException)
        {
            // The dispatcher is gone or cancelling while the application ends; the bounce is not worth more than a log line.
            _logger.LogDebug(ex, "The Dock icon could not be asked to bounce.");
        }
    }
}
