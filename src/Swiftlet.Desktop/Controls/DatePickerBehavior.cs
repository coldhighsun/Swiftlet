using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;

namespace Swiftlet.Desktop.Controls;

/// <summary>
/// Lets a date picker whose text cannot be typed into open its calendar on a click in the text field, like a drop-down
/// list.
/// </summary>
public static class DatePickerBehavior
{
    /// <summary>
    /// Identifies the attached property <c>OpenOnTap</c>.
    /// </summary>
    public static readonly AttachedProperty<bool> OpenOnTapProperty =
        AvaloniaProperty.RegisterAttached<CalendarDatePicker, bool>("OpenOnTap", typeof(DatePickerBehavior));

    static DatePickerBehavior()
    {
        OpenOnTapProperty.Changed.AddClassHandler<CalendarDatePicker, bool>((picker, e) =>
        {
            picker.RemoveHandler(InputElement.TappedEvent, OnTapped);
            if (e.NewValue.Value)
            {
                // The text box may handle the tap for itself, which must not keep the calendar closed.
                picker.AddHandler(InputElement.TappedEvent, OnTapped, handledEventsToo: true);
            }
        });
    }

    /// <summary>
    /// Gets whether a tap on the text of a date picker opens its calendar.
    /// </summary>
    /// <param name="picker">The date picker.</param>
    /// <returns><see langword="true"/> if it does.</returns>
    public static bool GetOpenOnTap(CalendarDatePicker picker)
    {
        ArgumentNullException.ThrowIfNull(picker);
        return picker.GetValue(OpenOnTapProperty);
    }

    /// <summary>
    /// Sets whether a tap on the text of a date picker opens its calendar.
    /// </summary>
    /// <param name="picker">The date picker.</param>
    /// <param name="value">Whether it does.</param>
    public static void SetOpenOnTap(CalendarDatePicker picker, bool value)
    {
        ArgumentNullException.ThrowIfNull(picker);
        picker.SetValue(OpenOnTapProperty, value);
    }

    /// <summary>
    /// Opens the calendar after a tap on the text field; the calendar button opens it by itself.
    /// </summary>
    /// <param name="sender">The date picker.</param>
    /// <param name="e">The event data.</param>
    private static void OnTapped(object? sender, TappedEventArgs e)
    {
        if (sender is CalendarDatePicker picker
            && (e.Source as Visual)?.FindAncestorOfType<TextBox>(includeSelf: true) is not null)
        {
            picker.IsDropDownOpen = true;
        }
    }
}
