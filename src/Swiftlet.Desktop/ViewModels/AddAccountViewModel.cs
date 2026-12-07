using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Swiftlet.Application.Abstractions;
using Swiftlet.Application.Accounts;
using Swiftlet.Application.Queries;
using Swiftlet.Desktop.Localization;
using Swiftlet.Desktop.Services;
using Swiftlet.Domain.Accounts;

namespace Swiftlet.Desktop.ViewModels;

/// <summary>
/// The view model of the add-account dialog.
/// </summary>
public sealed partial class AddAccountViewModel : ObservableObject
{
    /// <summary>
    /// The IMAP host that identifies a Google mailbox, whether filled from the preset or typed for a custom domain.
    /// </summary>
    private const string GmailImapHost = "imap.gmail.com";

    /// <summary>
    /// The IMAP host that identifies an iCloud mailbox.
    /// </summary>
    private const string ICloudImapHost = "imap.mail.me.com";

    /// <summary>
    /// The Google page where the user creates an app password.
    /// </summary>
    private static readonly Uri GmailAppPasswordPage = new("https://myaccount.google.com/apppasswords");

    /// <summary>
    /// The Apple account page, whose sign-in and security section creates app-specific passwords.
    /// </summary>
    private static readonly Uri ICloudAppPasswordPage = new("https://account.apple.com/");

    /// <summary>
    /// The request dispatcher.
    /// </summary>
    private readonly IRequestDispatcher _dispatcher;

    /// <summary>
    /// The localizer.
    /// </summary>
    private readonly ILocalizer _localizer;

    /// <summary>
    /// The logger; <see langword="null"/> when there is none.
    /// </summary>
    private readonly ILogger<AddAccountViewModel>? _logger;

    /// <summary>
    /// Cancels the pending browser sign-in, if any.
    /// </summary>
    private CancellationTokenSource? _signInCancellation;

    /// <summary>
    /// Whether the advanced section was opened automatically because the provider is unknown.
    /// </summary>
    private bool _advancedOpenedAutomatically;

    /// <summary>
    /// The preset whose servers were filled in last, until the address stops matching a provider.
    /// </summary>
    private ProviderPreset? _filledPreset;

    /// <summary>
    /// Initializes a new instance of the <see cref="AddAccountViewModel"/> class.
    /// </summary>
    /// <param name="dispatcher">The request dispatcher.</param>
    /// <param name="localizer">The localizer.</param>
    /// <param name="logger">The logger; optional.</param>
    public AddAccountViewModel(IRequestDispatcher dispatcher, ILocalizer localizer, ILogger<AddAccountViewModel>? logger = null)
    {
        _logger = logger;
        _dispatcher = dispatcher;
        _localizer = localizer;
        DisplayName = string.Empty;
        Email = string.Empty;
        Password = string.Empty;
        ImapHost = string.Empty;
        ImapPort = "993";
        ImapUseSsl = true;
        SmtpHost = string.Empty;
        SmtpPort = "465";
        SmtpUseSsl = true;
        ProviderHint = string.Empty;
        ErrorMessage = string.Empty;
    }

    /// <summary>
    /// Raised when the dialog should close; the argument is <see langword="true"/> if an account was added.
    /// </summary>
    public event EventHandler<bool>? CloseRequested;

    /// <summary>
    /// Gets or sets the display name.
    /// </summary>
    [ObservableProperty]
    public partial string DisplayName { get; set; }

    /// <summary>
    /// Gets the colors offered for the account.
    /// </summary>
    public IReadOnlyList<string> ColorOptions { get; } = AccountColors.Palette;

    /// <summary>
    /// Gets or sets the color of the account as <c>#RRGGBB</c>, or <see langword="null"/> to have one picked when the
    /// account is added.
    /// </summary>
    [ObservableProperty]
    public partial string? Color { get; set; }

    /// <summary>
    /// Gets or sets the email address.
    /// </summary>
    [ObservableProperty]
    public partial string Email { get; set; }

    /// <summary>
    /// Gets or sets the password or app-specific password.
    /// </summary>
    [ObservableProperty]
    public partial string Password { get; set; }

    /// <summary>
    /// Gets or sets the IMAP host.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AppPasswordPage), nameof(AppPasswordLinkText), nameof(ShowAppPasswordLink))]
    public partial string ImapHost { get; set; }

    /// <summary>
    /// Gets the page where the provider of the IMAP server creates app passwords, or <see langword="null"/> if none is known.
    /// </summary>
    public Uri? AppPasswordPage =>
        UsesImapHost(GmailImapHost) ? GmailAppPasswordPage
        : UsesImapHost(ICloudImapHost) ? ICloudAppPasswordPage
        : null;

    /// <summary>
    /// Gets the text of the app password link; empty when no link is shown.
    /// </summary>
    public string AppPasswordLinkText =>
        UsesImapHost(GmailImapHost) ? _localizer["AddAccount_CreateGmailAppPassword"]
        : UsesImapHost(ICloudImapHost) ? _localizer["AddAccount_CreateICloudAppPassword"]
        : string.Empty;

    /// <summary>
    /// Gets a value indicating whether the app password link is shown.
    /// </summary>
    public bool ShowAppPasswordLink => AppPasswordPage is not null;

    /// <summary>
    /// Gets or sets the IMAP port as text.
    /// </summary>
    [ObservableProperty]
    public partial string ImapPort { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether IMAP uses implicit TLS (otherwise STARTTLS).
    /// </summary>
    [ObservableProperty]
    public partial bool ImapUseSsl { get; set; }

    /// <summary>
    /// Gets or sets the SMTP host.
    /// </summary>
    [ObservableProperty]
    public partial string SmtpHost { get; set; }

    /// <summary>
    /// Gets or sets the SMTP port as text.
    /// </summary>
    [ObservableProperty]
    public partial string SmtpPort { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether SMTP uses implicit TLS (otherwise STARTTLS).
    /// </summary>
    [ObservableProperty]
    public partial bool SmtpUseSsl { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the server settings are shown.
    /// </summary>
    [ObservableProperty]
    public partial bool ShowAdvanced { get; set; }

    /// <summary>
    /// Gets or sets the hint about the detected provider.
    /// </summary>
    [ObservableProperty]
    public partial string ProviderHint { get; set; }

    /// <summary>
    /// Gets or sets the last error to show to the user.
    /// </summary>
    [ObservableProperty]
    public partial string ErrorMessage { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the account is being verified.
    /// </summary>
    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    /// <summary>
    /// Preselects a random color no account uses; call it before the dialog is shown.
    /// </summary>
    /// <returns>A task that completes when the color is selected.</returns>
    public async Task LoadAsync()
    {
        try
        {
            var accounts = await _dispatcher.SendAsync(new GetAccountsQuery());
            Color = AccountColors.PickUnused(accounts.Select(a => a.EffectiveColor), Random.Shared);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The dialog works without a preselection: adding the account picks a color itself.
            _logger?.LogWarning(ex, "Could not preselect an account color");
        }
    }

    /// <summary>
    /// Verifies the login and adds the account.
    /// </summary>
    /// <returns>A task that completes when the account was added or the attempt failed.</returns>
    [RelayCommand(CanExecute = nameof(CanAdd))]
    private async Task AddAsync()
    {
        ErrorMessage = string.Empty;
        if (!int.TryParse(ImapPort, out var imapPort) || !int.TryParse(SmtpPort, out var smtpPort))
        {
            ErrorMessage = _localizer["AddAccount_PortMustBeNumber"];
            ShowAdvanced = true;
            return;
        }

        IsBusy = true;
        try
        {
            var email = Email.Trim();
            var command = new AddAccountCommand(
                DisplayName.Trim(),
                email,
                Password,
                new ServerEndpoint(ImapHost.Trim(), imapPort, ImapUseSsl),
                new ServerEndpoint(SmtpHost.Trim(), smtpPort, SmtpUseSsl),
                Color);
            await _dispatcher.SendAsync(command);
            CloseRequested?.Invoke(this, true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Login or validation failures are shown inside the dialog so the user can correct the input.
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// Signs in with Google in the browser and adds the account.
    /// </summary>
    /// <returns>A task that completes when the sign-in finished, failed or was cancelled.</returns>
    [RelayCommand(CanExecute = nameof(CanSignIn))]
    private Task SignInWithGoogleAsync()
    {
        return SignInAsync(OAuthProvider.Google);
    }

    /// <summary>
    /// Signs in with Microsoft in the browser and adds the account.
    /// </summary>
    /// <returns>A task that completes when the sign-in finished, failed or was cancelled.</returns>
    [RelayCommand(CanExecute = nameof(CanSignIn))]
    private Task SignInWithMicrosoftAsync()
    {
        return SignInAsync(OAuthProvider.Microsoft);
    }

    /// <summary>
    /// Closes the dialog without adding an account, abandoning a sign-in that is waiting for the browser.
    /// </summary>
    [RelayCommand]
    private void Cancel()
    {
        _signInCancellation?.Cancel();
        CloseRequested?.Invoke(this, false);
    }

    /// <summary>
    /// Runs the browser sign-in of a provider and closes the dialog on success.
    /// </summary>
    /// <param name="provider">The identity provider.</param>
    /// <returns>A task that completes when the sign-in finished, failed or was cancelled.</returns>
    private async Task SignInAsync(OAuthProvider provider)
    {
        ErrorMessage = string.Empty;
        ProviderHint = _localizer["AddAccount_WaitingBrowser"];
        IsBusy = true;
        using var cancellation = new CancellationTokenSource();
        _signInCancellation = cancellation;
        try
        {
            var name = string.IsNullOrWhiteSpace(DisplayName) ? null : DisplayName.Trim();
            await _dispatcher.SendAsync(new AddOAuthAccountCommand(provider, name, Color), cancellation.Token);
            CloseRequested?.Invoke(this, true);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            // The user cancelled the dialog while the browser sign-in was pending; nothing to report.
        }
        catch (OAuthNotConfiguredException ex)
        {
            ErrorMessage = _localizer.Format("AddAccount_OAuthNotConfigured", ex.Provider, ex.Hint);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Sign-in, verification or saving failed; show the reason so the user can retry.
            ErrorMessage = _localizer.Format("AddAccount_SignInFailed", ex.Message);
        }
        finally
        {
            _signInCancellation = null;
            IsBusy = false;
            ProviderHint = HintForEmail();
        }
    }

    /// <summary>
    /// Toggles the visibility of the server settings.
    /// </summary>
    [RelayCommand]
    private void ToggleAdvanced()
    {
        ShowAdvanced = !ShowAdvanced;
        _advancedOpenedAutomatically = false;
    }

    /// <summary>
    /// Gets a value indicating whether a browser sign-in can be started.
    /// </summary>
    private bool CanSignIn => !IsBusy;

    /// <summary>
    /// Gets a value indicating whether the entered data is sufficient to attempt adding the account.
    /// </summary>
    private bool CanAdd =>
        !IsBusy
        && Email.Contains('@', StringComparison.Ordinal)
        && !string.IsNullOrEmpty(Password)
        && !string.IsNullOrWhiteSpace(ImapHost)
        && !string.IsNullOrWhiteSpace(SmtpHost)
        && !NeedsMicrosoftSignIn;

    /// <summary>
    /// Gets a value indicating whether the entered address and server only accept the Microsoft sign-in. A server
    /// typed by hand is left to the user.
    /// </summary>
    private bool NeedsMicrosoftSignIn =>
        ProviderPresets.TryGet(Email, out var preset)
        && preset.RequiresMicrosoftSignIn
        && UsesImapHost(preset.Imap.Host);

    /// <summary>
    /// Determines whether the entered IMAP server is the given host.
    /// </summary>
    /// <param name="host">The host name to compare with.</param>
    /// <returns><see langword="true"/> if the entered server matches, ignoring case and surrounding spaces.</returns>
    private bool UsesImapHost(string host)
    {
        return string.Equals(ImapHost.Trim(), host, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Re-evaluates the add command whenever an input changes and applies provider presets on email edits.
    /// </summary>
    /// <param name="e">The change details.</param>
    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName == nameof(Email))
        {
            ApplyPreset();
        }

        AddCommand.NotifyCanExecuteChanged();
        SignInWithGoogleCommand.NotifyCanExecuteChanged();
        SignInWithMicrosoftCommand.NotifyCanExecuteChanged();
    }

    /// <summary>
    /// Fills the server settings from the provider preset of the entered email address, or reveals them for unknown providers.
    /// </summary>
    private void ApplyPreset()
    {
        if (ProviderPresets.TryGet(Email, out var preset))
        {
            ImapHost = preset.Imap.Host;
            ImapPort = preset.Imap.Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
            ImapUseSsl = preset.Imap.UseSsl;
            SmtpHost = preset.Smtp.Host;
            SmtpPort = preset.Smtp.Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
            SmtpUseSsl = preset.Smtp.UseSsl;
            _filledPreset = preset;
            ProviderHint = HintForEmail();
            if (_advancedOpenedAutomatically)
            {
                ShowAdvanced = false;
                _advancedOpenedAutomatically = false;
            }

            return;
        }

        ClearFilledServers();
        ProviderHint = HintForEmail();
        if (ProviderHint.Length > 0 && !ShowAdvanced)
        {
            ShowAdvanced = true;
            _advancedOpenedAutomatically = true;
        }
    }

    /// <summary>
    /// Takes back the servers of a preset that no longer matches, for example <c>mail.com</c> on the way to typing
    /// <c>mail.company.com</c>, so the password is never sent to another provider. A server the user changed stays.
    /// </summary>
    private void ClearFilledServers()
    {
        if (_filledPreset is not { } filled)
        {
            return;
        }

        _filledPreset = null;
        var culture = System.Globalization.CultureInfo.InvariantCulture;
        if (ImapHost == filled.Imap.Host && ImapPort == filled.Imap.Port.ToString(culture) && ImapUseSsl == filled.Imap.UseSsl)
        {
            ImapHost = string.Empty;
            ImapPort = "993";
            ImapUseSsl = true;
        }

        if (SmtpHost == filled.Smtp.Host && SmtpPort == filled.Smtp.Port.ToString(culture) && SmtpUseSsl == filled.Smtp.UseSsl)
        {
            SmtpHost = string.Empty;
            SmtpPort = "465";
            SmtpUseSsl = true;
        }
    }

    /// <summary>
    /// Describes the provider of the entered email address.
    /// </summary>
    /// <returns>The hint; empty while the domain is incomplete.</returns>
    private string HintForEmail()
    {
        if (ProviderPresets.TryGet(Email, out var preset))
        {
            return preset switch
            {
                { RequiresMicrosoftSignIn: true } => _localizer.Format("AddAccount_HintMicrosoftSignIn", preset.Name),
                { RequiresAppPassword: true } => _localizer.Format("AddAccount_HintAppPassword", preset.Name),
                _ => preset.Name,
            };
        }

        var at = Email.IndexOf('@', StringComparison.Ordinal);
        return at >= 0 && Email[(at + 1)..].Contains('.', StringComparison.Ordinal)
            ? _localizer["AddAccount_HintUnknown"]
            : string.Empty;
    }
}
