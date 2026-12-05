using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Swiftlet.Desktop.ViewModels.Ai;
using Swiftlet.Desktop.ViewModels.Main;

namespace Swiftlet.Desktop.Views;

/// <summary>
/// Shows one whole message: header, attachments and body.
/// </summary>
public partial class MessageView : UserControl
{
    /// <summary>
    /// Identifies the <see cref="AiAssist"/> property.
    /// </summary>
    public static readonly StyledProperty<AiAssistViewModel?> AiAssistProperty =
        AvaloniaProperty.Register<MessageView, AiAssistViewModel?>(nameof(AiAssist));

    /// <summary>
    /// Identifies the <see cref="Actions"/> property.
    /// </summary>
    public static readonly StyledProperty<object?> ActionsProperty =
        AvaloniaProperty.Register<MessageView, object?>(nameof(Actions));

    /// <summary>
    /// Identifies the <see cref="IsAiTextShown"/> property.
    /// </summary>
    public static readonly StyledProperty<bool> IsAiTextShownProperty =
        AvaloniaProperty.Register<MessageView, bool>(nameof(IsAiTextShown));

    /// <summary>
    /// Identifies the <see cref="BodyDocument"/> property.
    /// </summary>
    public static readonly StyledProperty<string?> BodyDocumentProperty =
        AvaloniaProperty.Register<MessageView, string?>(nameof(BodyDocument));

    /// <summary>
    /// Identifies the <see cref="IsBodyShown"/> property.
    /// </summary>
    public static readonly StyledProperty<bool> IsBodyShownProperty =
        AvaloniaProperty.Register<MessageView, bool>(nameof(IsBodyShown), true);

    /// <summary>
    /// The message whose attachments were listed last.
    /// </summary>
    private Guid? _attachmentsMessageId;

    /// <summary>
    /// The message item whose changes are followed.
    /// </summary>
    private MessageItemViewModel? _followedItem;

    /// <summary>
    /// The translated HTML this view shows instead of the original, or <see langword="null"/>.
    /// </summary>
    private string? _translatedHtml;

    /// <summary>
    /// The AI panel whose changes are followed.
    /// </summary>
    private AiAssistViewModel? _followedAssist;

    /// <summary>
    /// Initializes a new instance of the <see cref="MessageView"/> class.
    /// </summary>
    public MessageView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => SyncAiResult();
    }

    /// <summary>
    /// Gets a value indicating whether the answer of the AI is shown as text instead of the body.
    /// </summary>
    public bool IsAiTextShown
    {
        get => GetValue(IsAiTextShownProperty);
        private set => SetValue(IsAiTextShownProperty, value);
    }

    /// <summary>
    /// Gets a value indicating whether the body is shown, as opposed to the answer of the AI as text.
    /// </summary>
    public bool IsBodyShown
    {
        get => GetValue(IsBodyShownProperty);
        private set => SetValue(IsBodyShownProperty, value);
    }

    /// <summary>
    /// Gets the HTML document shown in the body: the translation when this view shows one, else the original. The
    /// translation is kept here and not on the message item, which the main window and a message window share.
    /// </summary>
    public string? BodyDocument
    {
        get => GetValue(BodyDocumentProperty);
        private set => SetValue(BodyDocumentProperty, value);
    }

    /// <summary>
    /// Gets or sets the AI panel shown above the body; <see langword="null"/> where there is none.
    /// </summary>
    public AiAssistViewModel? AiAssist
    {
        get => GetValue(AiAssistProperty);
        set => SetValue(AiAssistProperty, value);
    }

    /// <summary>
    /// Gets or sets the actions shown at the right of the header; <see langword="null"/> where there are none.
    /// </summary>
    public object? Actions
    {
        get => GetValue(ActionsProperty);
        set => SetValue(ActionsProperty, value);
    }

    /// <inheritdoc />
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == AiAssistProperty)
        {
            if (_followedAssist is not null)
            {
                _followedAssist.PropertyChanged -= OnAssistChanged;
            }

            _followedAssist = AiAssist;
            if (_followedAssist is not null)
            {
                _followedAssist.PropertyChanged += OnAssistChanged;
            }

            SyncAiResult();
        }
    }

    /// <summary>
    /// Follows the answer of the AI panel.
    /// </summary>
    /// <param name="sender">The panel.</param>
    /// <param name="e">The event arguments.</param>
    private void OnAssistChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AiAssistViewModel.ShowsTextResult)
            or nameof(AiAssistViewModel.ShowsHtmlResult)
            or nameof(AiAssistViewModel.ResultHtml)
            or nameof(AiAssistViewModel.ResultMessageId))
        {
            SyncAiResult();
        }
    }

    /// <summary>
    /// Shows the answer of the AI in place of the body: as text here, or as the translated HTML in the body's web view. An
    /// answer belongs to the message it was asked for, so another message in this view never shows it.
    /// </summary>
    private void SyncAiResult()
    {
        var item = DataContext as MessageItemViewModel;
        if (!ReferenceEquals(item, _followedItem))
        {
            if (_followedItem is not null)
            {
                _followedItem.PropertyChanged -= OnItemChanged;
            }

            _followedItem = item;
            if (_followedItem is not null)
            {
                _followedItem.PropertyChanged += OnItemChanged;
            }
        }

        var assist = AiAssist;
        var matches = item is not null && assist is not null && assist.ResultMessageId == item.Message.Id;
        IsAiTextShown = matches && assist!.ShowsTextResult;
        IsBodyShown = !IsAiTextShown;
        _translatedHtml = matches && assist!.ShowsHtmlResult ? assist.ResultHtml : null;
        BodyDocument = item?.BuildHtmlDocument(_translatedHtml);
    }

    /// <summary>
    /// Rebuilds the document when the message changes how it is shown (images, theme, colors).
    /// </summary>
    /// <param name="sender">The message item.</param>
    /// <param name="e">The event arguments.</param>
    private void OnItemChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MessageItemViewModel.HtmlDocument))
        {
            BodyDocument = _followedItem?.BuildHtmlDocument(_translatedHtml);
        }
    }

    /// <inheritdoc />
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_followedItem is not null)
        {
            _followedItem.PropertyChanged -= OnItemChanged;
            _followedItem = null;
        }
    }

    /// <inheritdoc />
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        SyncAiResult();
    }

    /// <summary>
    /// Shows the attachments of another message from the top. The reading pane reuses its controls, which would keep the
    /// scroll position; a reload of the same message keeps it on purpose.
    /// </summary>
    /// <param name="sender">The scroll viewer of the attachments.</param>
    /// <param name="e">The event arguments.</param>
    private void OnAttachmentsDataContextChanged(object? sender, EventArgs e)
    {
        if (sender is ScrollViewer { DataContext: MessageItemViewModel item } scroller && item.Message.Id != _attachmentsMessageId)
        {
            _attachmentsMessageId = item.Message.Id;
            scroller.Offset = default;
        }
    }
}
