using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;

namespace Swiftlet.Desktop.Controls;

/// <summary>
/// Makes a control expand while the pointer rests on it (or the keyboard is inside it) and fold again shortly after
/// the pointer left. "Expanded" is the style class <see cref="ExpandedClass"/>, which the styles of the control use to
/// choose what is shown; the control itself never changes its content.
/// </summary>
public static class HoverExpand
{
    /// <summary>
    /// The style class the control carries while it is expanded.
    /// </summary>
    public const string ExpandedClass = "expanded";

    /// <summary>
    /// The default time between the pointer leaving and the control folding.
    /// </summary>
    public static readonly TimeSpan DefaultDelay = TimeSpan.FromMilliseconds(350);

    /// <summary>
    /// The time a touch contact keeps the control expanded after the finger lifted; there is no pointer to rest on it.
    /// </summary>
    private static readonly TimeSpan TouchDelay = TimeSpan.FromSeconds(3);

    /// <summary>
    /// Identifies the Delay attached property: setting it turns the behavior on for a control, and the value is the
    /// time the control waits after the pointer left before it folds.
    /// </summary>
    public static readonly AttachedProperty<TimeSpan?> DelayProperty =
        AvaloniaProperty.RegisterAttached<Control, TimeSpan?>("Delay", typeof(HoverExpand));

    /// <summary>
    /// Identifies the private attached property that keeps the running behavior of a control.
    /// </summary>
    private static readonly AttachedProperty<Session?> SessionProperty =
        AvaloniaProperty.RegisterAttached<Control, Session?>("Session", typeof(HoverExpand));

    /// <summary>
    /// Initializes static members of the <see cref="HoverExpand"/> class.
    /// </summary>
    static HoverExpand()
    {
        DelayProperty.Changed.AddClassHandler<Control>(OnDelayChanged);
    }

    /// <summary>
    /// Gets the time the control waits after the pointer left before it folds.
    /// </summary>
    /// <param name="control">The control.</param>
    /// <returns>The delay, or <see langword="null"/> when the behavior is off.</returns>
    public static TimeSpan? GetDelay(Control control)
    {
        return control.GetValue(DelayProperty);
    }

    /// <summary>
    /// Turns the behavior on for a control and sets the time it waits after the pointer left before it folds.
    /// </summary>
    /// <param name="control">The control.</param>
    /// <param name="value">The delay, or <see langword="null"/> to turn the behavior off.</param>
    public static void SetDelay(Control control, TimeSpan? value)
    {
        control.SetValue(DelayProperty, value);
    }

    /// <summary>
    /// Starts or stops the behavior when the delay of a control is set or cleared.
    /// </summary>
    /// <param name="control">The control.</param>
    /// <param name="e">The change.</param>
    private static void OnDelayChanged(Control control, AvaloniaPropertyChangedEventArgs e)
    {
        var session = control.GetValue(SessionProperty);
        if (e.NewValue is TimeSpan delay)
        {
            if (session is null)
            {
                control.SetValue(SessionProperty, new Session(control, delay));
            }
            else
            {
                session.Delay = delay;
            }
        }
        else
        {
            session?.Dispose();
            control.SetValue(SessionProperty, null);
        }
    }

    /// <summary>
    /// The state of the behavior of one control.
    /// </summary>
    private sealed class Session : IDisposable
    {
        /// <summary>
        /// The control that expands and folds.
        /// </summary>
        private readonly Control _target;

        /// <summary>
        /// The timer that folds the control once the pointer has been away long enough.
        /// </summary>
        private readonly DispatcherTimer _timer = new();

        /// <summary>
        /// The menus below the control that were hooked, so each one is hooked once.
        /// </summary>
        private readonly HashSet<FlyoutBase> _hooked = [];

        /// <summary>
        /// The menus below the control that are open now; the control stays expanded while there is one.
        /// </summary>
        private readonly HashSet<FlyoutBase> _open = [];

        /// <summary>
        /// Whether the focus came into the control by keyboard navigation and is still inside it.
        /// </summary>
        private bool _keyboardFocused;

        /// <summary>
        /// Initializes a new instance of the <see cref="Session"/> class and starts listening.
        /// </summary>
        /// <param name="target">The control.</param>
        /// <param name="delay">The time the control waits after the pointer left before it folds.</param>
        public Session(Control target, TimeSpan delay)
        {
            _target = target;
            Delay = delay;
            _timer.Tick += OnTick;
            _target.PointerEntered += OnPointerEntered;
            _target.PointerExited += OnPointerExited;
            _target.PointerPressed += OnPointerPressed;
            _target.GotFocus += OnGotFocus;
            _target.LostFocus += OnLostFocus;
            _target.DetachedFromVisualTree += OnDetached;
        }

        /// <summary>
        /// Gets or sets the time the control waits after the pointer left before it folds.
        /// </summary>
        public TimeSpan Delay { get; set; }

        /// <summary>
        /// Stops listening and the timer.
        /// </summary>
        public void Dispose()
        {
            _timer.Stop();
            _timer.Tick -= OnTick;
            _target.PointerEntered -= OnPointerEntered;
            _target.PointerExited -= OnPointerExited;
            _target.PointerPressed -= OnPointerPressed;
            _target.GotFocus -= OnGotFocus;
            _target.LostFocus -= OnLostFocus;
            _target.DetachedFromVisualTree -= OnDetached;
        }

        /// <summary>
        /// Expands the control and cancels a pending fold.
        /// </summary>
        private void Expand()
        {
            _timer.Stop();
            HookMenus();
            _target.Classes.Set(ExpandedClass, true);

            // Buttons in templated content exist only once expanding has shown them, so their menus are looked for again.
            Dispatcher.UIThread.Post(HookMenus, DispatcherPriority.Background);
        }

        /// <summary>
        /// Folds the control after the delay, unless something keeps it open until then.
        /// </summary>
        /// <param name="delay">The time to wait.</param>
        private void ScheduleFold(TimeSpan delay)
        {
            _timer.Stop();
            _timer.Interval = delay;
            _timer.Start();
        }

        /// <summary>
        /// Looks for menus on the buttons below the control and follows when they open and close. A menu in a popup is
        /// outside the control, so the pointer leaves the control as soon as it moves onto the menu.
        /// </summary>
        private void HookMenus()
        {
            foreach (var button in _target.GetLogicalDescendants().OfType<Button>())
            {
                if (button.Flyout is { } flyout && _hooked.Add(flyout))
                {
                    flyout.Opened += (_, _) => _open.Add(flyout);
                    flyout.Closed += (_, _) =>
                    {
                        _open.Remove(flyout);
                        if (!_target.IsPointerOver)
                        {
                            ScheduleFold(Delay);
                        }
                    };
                }
            }
        }

        /// <summary>
        /// Folds the control when nothing keeps it open any more.
        /// </summary>
        /// <param name="sender">The timer.</param>
        /// <param name="e">The event arguments.</param>
        private void OnTick(object? sender, EventArgs e)
        {
            _timer.Stop();
            if (_target.IsPointerOver || _open.Count > 0 || (_keyboardFocused && _target.IsKeyboardFocusWithin))
            {
                return;
            }

            _target.Classes.Set(ExpandedClass, false);
        }

        /// <summary>
        /// Expands the control when the pointer arrives.
        /// </summary>
        /// <param name="sender">The control.</param>
        /// <param name="e">The event arguments.</param>
        private void OnPointerEntered(object? sender, PointerEventArgs e)
        {
            Expand();
        }

        /// <summary>
        /// Starts the fold when the pointer leaves.
        /// </summary>
        /// <param name="sender">The control.</param>
        /// <param name="e">The event arguments.</param>
        private void OnPointerExited(object? sender, PointerEventArgs e)
        {
            ScheduleFold(e.Pointer.Type == PointerType.Touch ? TouchDelay : Delay);
        }

        /// <summary>
        /// Expands the control on a press, because a touch screen has no pointer that rests on it first.
        /// </summary>
        /// <param name="sender">The control.</param>
        /// <param name="e">The event arguments.</param>
        private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
        {
            Expand();
        }

        /// <summary>
        /// Expands the control when the keyboard moves into it.
        /// </summary>
        /// <param name="sender">The control.</param>
        /// <param name="e">The event arguments.</param>
        private void OnGotFocus(object? sender, FocusChangedEventArgs e)
        {
            if (e.NavigationMethod is NavigationMethod.Tab or NavigationMethod.Directional)
            {
                _keyboardFocused = true;
                Expand();
            }
        }

        /// <summary>
        /// Starts the fold when the focus leaves the control.
        /// </summary>
        /// <param name="sender">The control.</param>
        /// <param name="e">The event arguments.</param>
        private void OnLostFocus(object? sender, RoutedEventArgs e)
        {
            if (!_target.IsKeyboardFocusWithin)
            {
                _keyboardFocused = false;
                ScheduleFold(Delay);
            }
        }

        /// <summary>
        /// Stops the timer when the control leaves the window, so it cannot fire for a control that is gone.
        /// </summary>
        /// <param name="sender">The control.</param>
        /// <param name="e">The event arguments.</param>
        private void OnDetached(object? sender, VisualTreeAttachmentEventArgs e)
        {
            _timer.Stop();
        }
    }
}
