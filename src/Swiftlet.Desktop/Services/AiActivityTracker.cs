using Swiftlet.Desktop.Localization;

namespace Swiftlet.Desktop.Services;

/// <summary>
/// What an AI operation does.
/// </summary>
public enum AiActivityKind
{
    /// <summary>
    /// A summary of one message.
    /// </summary>
    Summary,

    /// <summary>
    /// A translation of one message.
    /// </summary>
    Translation,

    /// <summary>
    /// The classification the user asked for.
    /// </summary>
    Classification,

    /// <summary>
    /// The automatic classification of new mail.
    /// </summary>
    AutoClassification,
}

/// <summary>
/// Knows which AI operations are running, for the status line. It can be used from any thread; <see cref="Changed"/>
/// is raised on the thread that made the change.
/// </summary>
/// <param name="localizer">The localizer.</param>
public sealed class AiActivityTracker(ILocalizer localizer)
{
    /// <summary>
    /// Guards <see cref="_activities"/>.
    /// </summary>
    private readonly object _gate = new();

    /// <summary>
    /// The running operations, oldest first.
    /// </summary>
    private readonly List<Activity> _activities = [];

    /// <summary>
    /// Raised when the text changed.
    /// </summary>
    public event EventHandler? Changed;

    /// <summary>
    /// Gets the text for the status line, or an empty text when nothing runs.
    /// </summary>
    public string Text
    {
        get
        {
            Activity[] running;
            lock (_gate)
            {
                running = [.. _activities];
            }

            // One part per kind, from the newest operation of that kind, in the order the kinds first started.
            var parts = running
                .GroupBy(a => a.Kind)
                .Select(g => Describe(g.Last()));
            return string.Join(" · ", parts);
        }
    }

    /// <summary>
    /// Tells that an operation started.
    /// </summary>
    /// <param name="kind">What it does.</param>
    /// <param name="total">How many parts or messages it has, or 0 when not known yet.</param>
    /// <returns>The operation; dispose it when it ended, however it ended.</returns>
    public Activity Begin(AiActivityKind kind, int total = 0)
    {
        var activity = new Activity(this, kind, total);
        lock (_gate)
        {
            _activities.Add(activity);
        }

        OnChanged();
        return activity;
    }

    /// <summary>
    /// Raises <see cref="Changed"/>, for example after the language changed.
    /// </summary>
    public void Refresh()
    {
        OnChanged();
    }

    /// <summary>
    /// Describes one operation.
    /// </summary>
    /// <param name="activity">The operation.</param>
    /// <returns>The text.</returns>
    private string Describe(Activity activity)
    {
        var done = activity.Done;
        var total = activity.Total;
        return activity.Kind switch
        {
            AiActivityKind.Summary => localizer["Status_AiSummarizing"],
            AiActivityKind.Translation => total > 0
                ? localizer.Format("Status_AiTranslatingProgress", done, total)
                : localizer["Status_AiTranslating"],
            AiActivityKind.Classification => localizer.Format("Status_AiClassifying", done, total),
            _ => localizer.Format("Status_AiAutoClassifying", total),
        };
    }

    /// <summary>
    /// Takes an operation out of the list.
    /// </summary>
    /// <param name="activity">The operation.</param>
    private void End(Activity activity)
    {
        lock (_gate)
        {
            _activities.Remove(activity);
        }

        OnChanged();
    }

    /// <summary>
    /// Raises <see cref="Changed"/>.
    /// </summary>
    private void OnChanged()
    {
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// One running operation.
    /// </summary>
    public sealed class Activity : IDisposable
    {
        /// <summary>
        /// The tracker that lists this operation.
        /// </summary>
        private readonly AiActivityTracker _owner;

        /// <summary>
        /// Whether the operation ended.
        /// </summary>
        private int _ended;

        /// <summary>
        /// The parts or messages done.
        /// </summary>
        private volatile int _done;

        /// <summary>
        /// The parts or messages in all.
        /// </summary>
        private volatile int _total;

        /// <summary>
        /// Initializes a new instance of the <see cref="Activity"/> class.
        /// </summary>
        /// <param name="owner">The tracker.</param>
        /// <param name="kind">What it does.</param>
        /// <param name="total">How many parts or messages it has.</param>
        internal Activity(AiActivityTracker owner, AiActivityKind kind, int total)
        {
            _owner = owner;
            Kind = kind;
            _total = total;
        }

        /// <summary>
        /// Gets what the operation does.
        /// </summary>
        public AiActivityKind Kind { get; }

        /// <summary>
        /// Gets how many parts or messages are done.
        /// </summary>
        public int Done => _done;

        /// <summary>
        /// Gets how many parts or messages there are, or 0 when not known.
        /// </summary>
        public int Total => _total;

        /// <summary>
        /// Tells how far the operation has come.
        /// </summary>
        /// <param name="done">How many are done.</param>
        /// <param name="total">How many there are.</param>
        public void Report(int done, int total)
        {
            _done = done;
            _total = total;
            _owner.OnChanged();
        }

        /// <inheritdoc />
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _ended, 1) == 0)
            {
                _owner.End(this);
            }
        }
    }
}
