using System.Collections.ObjectModel;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Swiftlet.Desktop.Formatting;
using Swiftlet.Desktop.Localization;
using Swiftlet.Domain.Accounts;
using Swiftlet.Domain.Folders;
using Swiftlet.Domain.Labels;
using Swiftlet.Domain.Messages;

namespace Swiftlet.Desktop.ViewModels.Main;

/// <summary>
/// An account node in the folder tree.
/// </summary>
/// <param name="account">The account.</param>
public sealed partial class AccountNodeViewModel(MailAccount account) : ObservableObject
{
    /// <summary>
    /// Gets or sets the number of unread messages downloaded into the account's inbox.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UnreadText))]
    [NotifyPropertyChangedFor(nameof(HasUnread))]
    public partial int UnreadCount { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the node is expanded in the tree.
    /// </summary>
    [ObservableProperty]
    public partial bool IsExpanded { get; set; } = true;

    /// <summary>
    /// Raised when the user expands or collapses the node; not raised by <see cref="SetExpandedSilently"/>.
    /// </summary>
    public event EventHandler? ExpandedChanged;

    /// <summary>
    /// Gets the badge text.
    /// </summary>
    public string UnreadText => UnreadBadge.Format(UnreadCount);

    /// <summary>
    /// Gets a value indicating whether the badge is shown.
    /// </summary>
    public bool HasUnread => UnreadCount > 0;

    /// <summary>
    /// Whether <see cref="ExpandedChanged"/> is suppressed because the state is being set from stored data rather than by
    /// the user.
    /// </summary>
    private bool _isLoadingExpanded;

    /// <summary>
    /// Sets the expanded state from stored data without announcing it as a user change.
    /// </summary>
    /// <param name="expanded">Whether the node is expanded.</param>
    public void SetExpandedSilently(bool expanded)
    {
        _isLoadingExpanded = true;
        try
        {
            IsExpanded = expanded;
        }
        finally
        {
            _isLoadingExpanded = false;
        }
    }

    /// <summary>
    /// Announces a change of <see cref="IsExpanded"/> made by the user.
    /// </summary>
    /// <param name="value">The new value.</param>
    partial void OnIsExpandedChanged(bool value)
    {
        if (!_isLoadingExpanded)
        {
            ExpandedChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// Gets the account.
    /// </summary>
    public MailAccount Account { get; private set; } = account;

    /// <summary>
    /// Gets the text shown in the tree: the name the user gave the account, otherwise its address.
    /// </summary>
    public string DisplayName => AddressText.AccountName(Account);

    /// <summary>
    /// Gets the initial shown in the account's avatar; taken from the text the tree shows.
    /// </summary>
    public string Initial => Avatar.Initial(DisplayName, Account.EmailAddress);

    /// <summary>
    /// The brush of the account color, once asked for; cleared when the color changes.
    /// </summary>
    private SolidColorBrush? _avatarBrush;

    /// <summary>
    /// Gets the brush of the account color; created on first use so view models stay creatable off the UI thread.
    /// </summary>
    public IBrush AvatarBrush => _avatarBrush ??= new SolidColorBrush(Color.Parse(Account.EffectiveColor));

    /// <summary>
    /// Gets a value indicating whether the account signs in with OAuth 2.0 and can therefore be signed in again.
    /// </summary>
    public bool CanReauthenticate => Account.AuthMethod == AuthMethod.OAuth2;

    /// <summary>
    /// Gets the folders of the account.
    /// </summary>
    public ObservableCollection<FolderNodeViewModel> Folders { get; } = [];

    /// <summary>
    /// Replaces the account with a newer read of the same account, so changed settings show in the tree.
    /// </summary>
    /// <param name="updated">The account as currently stored.</param>
    public void Update(MailAccount updated)
    {
        ArgumentNullException.ThrowIfNull(updated);
        Account = updated;

        // Compared with the brush, because the caller may pass the same instance with new values.
        if (_avatarBrush is not null && _avatarBrush.Color != Color.Parse(updated.EffectiveColor))
        {
            _avatarBrush = null;
            OnPropertyChanged(nameof(AvatarBrush));
        }

        OnPropertyChanged(nameof(Account));
        OnPropertyChanged(nameof(DisplayName));
        OnPropertyChanged(nameof(Initial));
    }
}

/// <summary>
/// A folder node in the folder tree.
/// </summary>
/// <param name="folder">The folder.</param>
/// <param name="account">The owning account.</param>
/// <param name="localizer">The localizer used for well-known folder names.</param>
public sealed partial class FolderNodeViewModel(MailFolder folder, MailAccount account, ILocalizer localizer) : ObservableObject
{
    /// <summary>
    /// Gets the folder, as last read from the database.
    /// </summary>
    public MailFolder Folder { get; private set; } = folder;

    /// <summary>
    /// Gets a value indicating whether the server no longer lists the folder. Its messages are read-only then.
    /// </summary>
    public bool IsDeletedOnServer => Folder.IsDeletedOnServer;

    /// <summary>
    /// Gets or sets the number of unread messages downloaded into the folder.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UnreadText))]
    [NotifyPropertyChangedFor(nameof(HasUnread))]
    [NotifyPropertyChangedFor(nameof(CanMarkAllRead))]
    public partial int UnreadCount { get; set; }

    /// <summary>
    /// Gets the badge text.
    /// </summary>
    public string UnreadText => UnreadBadge.Format(UnreadCount);

    /// <summary>
    /// Gets a value indicating whether the badge is shown.
    /// </summary>
    public bool HasUnread => UnreadCount > 0;

    /// <summary>
    /// Gets the owning account.
    /// </summary>
    public MailAccount Account { get; } = account;

    /// <summary>
    /// Gets a value indicating whether all messages of the folder can be deleted at once. All Mail cannot: it mirrors every
    /// other folder, so emptying it would delete the whole mailbox.
    /// </summary>
    public bool CanEmpty => Folder.Role != FolderRole.AllMail && !IsDeletedOnServer;

    /// <summary>
    /// Gets a value indicating whether "mark all as read" can be used: there is unread mail, and the folder still exists on
    /// the server, which a change of the read state has to reach.
    /// </summary>
    public bool CanMarkAllRead => HasUnread && !IsDeletedOnServer;

    /// <summary>
    /// Takes over the state the database holds now, so a mark set or removed by a sync shows without rebuilding the tree.
    /// </summary>
    /// <param name="fresh">The folder as read from the database.</param>
    public void Refresh(MailFolder fresh)
    {
        ArgumentNullException.ThrowIfNull(fresh);
        Folder = fresh;
        OnPropertyChanged(nameof(Folder));
        OnPropertyChanged(nameof(IsDeletedOnServer));
        OnPropertyChanged(nameof(CanEmpty));
        OnPropertyChanged(nameof(CanMarkAllRead));
    }

    /// <summary>
    /// Gets the text shown in the tree; well-known folders use localized names.
    /// </summary>
    public string Name => Folder.Role switch
    {
        FolderRole.Inbox => localizer["Folder_Inbox"],
        FolderRole.Sent => localizer["Folder_Sent"],
        FolderRole.Drafts => localizer["Folder_Drafts"],
        FolderRole.Trash => localizer["Folder_Trash"],
        FolderRole.Junk => localizer["Folder_Junk"],
        FolderRole.Archive => localizer["Folder_Archive"],
        FolderRole.AllMail => localizer["Folder_AllMail"],
        _ => Folder.Name,
    };

    /// <summary>
    /// Gets the resource key of the folder's icon.
    /// </summary>
    public string IconKey => Folder.Role switch
    {
        FolderRole.Inbox => "Icon.Inbox",
        FolderRole.Sent => "Icon.Sent",
        FolderRole.Drafts => "Icon.Drafts",
        FolderRole.Trash => "Icon.Trash",
        FolderRole.Junk => "Icon.Junk",
        FolderRole.Archive => "Icon.Archive",
        FolderRole.AllMail => "Icon.AllMail",
        _ => "Icon.Folder",
    };

    /// <summary>
    /// Gets the sort rank: well-known folders first, then the rest alphabetically.
    /// </summary>
    public int SortRank => Folder.Role switch
    {
        FolderRole.Inbox => 0,
        FolderRole.Drafts => 1,
        FolderRole.Sent => 2,
        FolderRole.Archive => 3,
        FolderRole.AllMail => 3,
        FolderRole.Junk => 4,
        FolderRole.Trash => 5,
        _ => 6,
    };

    /// <summary>
    /// Re-reads the name after the UI language changed.
    /// </summary>
    public void RefreshLanguage()
    {
        OnPropertyChanged(nameof(Name));
    }
}

/// <summary>
/// The tree node listing the inboxes of all accounts together.
/// </summary>
/// <param name="localizer">The localizer used for the node name.</param>
public sealed partial class UnifiedInboxNodeViewModel(ILocalizer localizer) : ObservableObject
{
    /// <summary>
    /// Gets or sets the number of unread messages downloaded into all inboxes.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UnreadText))]
    [NotifyPropertyChangedFor(nameof(HasUnread))]
    public partial int UnreadCount { get; set; }

    /// <summary>
    /// Gets the badge text.
    /// </summary>
    public string UnreadText => UnreadBadge.Format(UnreadCount);

    /// <summary>
    /// Gets a value indicating whether the badge is shown.
    /// </summary>
    public bool HasUnread => UnreadCount > 0;

    /// <summary>
    /// Gets or sets a value indicating whether the node is expanded in the tree; the main view model saves it.
    /// </summary>
    [ObservableProperty]
    public partial bool IsExpanded { get; set; } = true;

    /// <summary>
    /// Gets the per-account nodes shown below this node, in the order of the accounts.
    /// </summary>
    public ObservableCollection<UnifiedInboxAccountNodeViewModel> Children { get; } = [];

    /// <summary>
    /// Gets the text shown in the tree.
    /// </summary>
    public string Name => localizer["Folder_UnifiedInbox"];

    /// <summary>
    /// Re-reads the name after the UI language changed.
    /// </summary>
    public void RefreshLanguage()
    {
        OnPropertyChanged(nameof(Name));
    }
}

/// <summary>
/// A node below the unified inbox that lists the inbox of a single account.
/// </summary>
/// <param name="account">The account node this node stands for.</param>
public sealed partial class UnifiedInboxAccountNodeViewModel(AccountNodeViewModel account) : ObservableObject
{
    /// <summary>
    /// Gets the account node this node stands for.
    /// </summary>
    public AccountNodeViewModel AccountNode { get; } = account;

    /// <summary>
    /// Gets the account.
    /// </summary>
    public MailAccount Account => AccountNode.Account;

    /// <summary>
    /// Gets the inbox folder node of the account, or <see langword="null"/> while no inbox is cached.
    /// It is looked up every time, because a reload replaces the folder nodes.
    /// </summary>
    public FolderNodeViewModel? InboxFolder => AccountNode.Folders.FirstOrDefault(f => f.Folder.Role == FolderRole.Inbox);

    /// <summary>
    /// Gets or sets the number of unread messages downloaded into the account's inbox.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UnreadText))]
    [NotifyPropertyChangedFor(nameof(HasUnread))]
    public partial int UnreadCount { get; set; }

    /// <summary>
    /// Gets the badge text.
    /// </summary>
    public string UnreadText => UnreadBadge.Format(UnreadCount);

    /// <summary>
    /// Gets a value indicating whether the badge is shown.
    /// </summary>
    public bool HasUnread => UnreadCount > 0;
}

/// <summary>
/// The tree node listing the drafts kept locally, for accounts whose server has no Drafts folder.
/// </summary>
/// <param name="localizer">The localizer used for the node name.</param>
public sealed partial class LocalDraftsNodeViewModel(ILocalizer localizer) : ObservableObject
{
    /// <summary>
    /// Gets or sets the number of local drafts.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CountText))]
    public partial int Count { get; set; }

    /// <summary>
    /// Gets the badge text.
    /// </summary>
    public string CountText => UnreadBadge.Format(Count);

    /// <summary>
    /// Gets the text shown in the tree.
    /// </summary>
    public string Name => localizer["Folder_LocalDrafts"];

    /// <summary>
    /// Re-reads the name after the UI language changed.
    /// </summary>
    public void RefreshLanguage()
    {
        OnPropertyChanged(nameof(Name));
    }
}

/// <summary>
/// Common part of the nodes of the label tree: a path, children and a fold state that is remembered.
/// </summary>
/// <param name="path">The full path of the node; empty for the "Labels" section.</param>
public abstract partial class LabelTreeNode(string path) : ObservableObject
{
    /// <summary>
    /// Whether <see cref="ExpandedChanged"/> is suppressed because the state is being set from stored data.
    /// </summary>
    private bool _isLoadingExpanded;

    /// <summary>
    /// Gets or sets a value indicating whether the node is expanded in the tree.
    /// </summary>
    [ObservableProperty]
    public partial bool IsExpanded { get; set; } = true;

    /// <summary>
    /// Gets or sets the number of unread messages carrying the label, or any label below the node.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UnreadText))]
    [NotifyPropertyChangedFor(nameof(HasUnread))]
    public partial int UnreadCount { get; set; }

    /// <summary>
    /// Gets or sets the number of messages carrying the label, or any label below the node.
    /// </summary>
    [ObservableProperty]
    public partial int TotalCount { get; set; }

    /// <summary>
    /// Gets the badge text.
    /// </summary>
    public string UnreadText => UnreadBadge.Format(UnreadCount);

    /// <summary>
    /// Gets a value indicating whether the badge is shown.
    /// </summary>
    public bool HasUnread => UnreadCount > 0;

    /// <summary>
    /// Raised when the user expands or collapses the node; not raised by <see cref="SetExpandedSilently"/>.
    /// </summary>
    public event EventHandler? ExpandedChanged;

    /// <summary>
    /// Gets the full path of the node, the label name or its group prefix such as <c>Work/Projects</c>; empty for the "Labels" section.
    /// </summary>
    public string Path { get; } = path;

    /// <summary>
    /// Gets the text shown in the tree: the last part of the path.
    /// </summary>
    public virtual string DisplayName => Path[(Path.LastIndexOf(LabelTreeBuilder.Separator) + 1)..];

    /// <summary>
    /// Gets the nodes below this one: label nodes and groups.
    /// </summary>
    public ObservableCollection<LabelTreeNode> Children { get; } = [];

    /// <summary>
    /// Sets the expanded state from stored data without announcing it as a user change.
    /// </summary>
    /// <param name="expanded">Whether the node is expanded.</param>
    public void SetExpandedSilently(bool expanded)
    {
        _isLoadingExpanded = true;
        try
        {
            IsExpanded = expanded;
        }
        finally
        {
            _isLoadingExpanded = false;
        }
    }

    /// <summary>
    /// Announces a change of <see cref="IsExpanded"/> made by the user.
    /// </summary>
    /// <param name="value">The new value.</param>
    partial void OnIsExpandedChanged(bool value)
    {
        if (!_isLoadingExpanded)
        {
            ExpandedChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}

/// <summary>
/// A node of the label tree that is no label of its own: the common prefix of several labels, such as <c>Work</c> for
/// <c>Work/Projects</c>. Selecting it lists nothing; it only folds.
/// </summary>
/// <param name="path">The full path of the group.</param>
public sealed class LabelGroupNodeViewModel(string path) : LabelTreeNode(path)
{
    /// <summary>
    /// Gets the number of labels at or below the group.
    /// </summary>
    public int LabelCount => LabelTreeBuilder.Labels(this).Count();
}

/// <summary>
/// The "Labels" node that holds the whole label tree, so the section can be folded as one.
/// </summary>
/// <param name="title">The text of the node.</param>
public sealed class LabelSectionNodeViewModel(string title) : LabelTreeNode(string.Empty)
{
    /// <summary>
    /// The text of the node.
    /// </summary>
    private string _title = title;

    /// <summary>
    /// Gets the text shown in the tree.
    /// </summary>
    public override string DisplayName => _title;

    /// <summary>
    /// Changes the text of the node, for example after the UI language changed.
    /// </summary>
    /// <param name="value">The new text.</param>
    public void SetTitle(string value)
    {
        _title = value;
        OnPropertyChanged(nameof(DisplayName));
    }
}

/// <summary>
/// A label node in the tree; selecting it lists the messages carrying the label.
/// </summary>
/// <param name="label">The label.</param>
public sealed class LabelNodeViewModel(Label label) : LabelTreeNode(LabelTreeBuilder.Normalize(label.Name))
{
    /// <summary>
    /// Gets the label.
    /// </summary>
    public Label Label { get; } = label;

    /// <summary>
    /// Gets the label name.
    /// </summary>
    public string Name => Label.Name;

    /// <summary>
    /// Gets the label color as <c>#RRGGBB</c>.
    /// </summary>
    public string Color => Label.Color;

    /// <summary>
    /// Gets the brush used to paint the label color; created on first use so view models stay creatable off the UI thread.
    /// </summary>
    public IBrush Brush => field ??= new SolidColorBrush(Avalonia.Media.Color.Parse(Label.Color));
}

/// <summary>
/// A colored label chip shown on a message list item.
/// </summary>
/// <param name="Name">The label name.</param>
/// <param name="Color">The label color as <c>#RRGGBB</c>.</param>
public sealed record LabelChipViewModel(string Name, string Color)
{
    /// <summary>
    /// Gets the brush used to paint the chip; created on first use so view models stay creatable off the UI thread.
    /// </summary>
    public IBrush Brush => field ??= new SolidColorBrush(Avalonia.Media.Color.Parse(Color));

    /// <summary>
    /// Gets the light background of the chip: the label color mostly see-through, so the text stays readable on any color.
    /// </summary>
    public IBrush TintBrush => field ??= Tint(Avalonia.Media.Color.Parse(Color));

    /// <summary>
    /// Creates the see-through brush of a color.
    /// </summary>
    /// <param name="color">The color.</param>
    /// <returns>The brush.</returns>
    private static SolidColorBrush Tint(Avalonia.Media.Color color)
    {
        return new SolidColorBrush(Avalonia.Media.Color.FromArgb(0x26, color.R, color.G, color.B));
    }
}
