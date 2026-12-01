namespace Swiftlet.Application.Ai;

/// <summary>
/// A preset label that says what a message means for the user (not what it is about). A model chooses them by
/// <see cref="Key"/>; the application names them in the language of the interface, so the model cannot invent names
/// and a mail cannot talk it into others. They are ordinary flat labels, created the first time one is needed.
/// </summary>
/// <param name="Key">The key the model answers with.</param>
/// <param name="English">The name in English.</param>
/// <param name="SimplifiedChinese">The name in Simplified Chinese.</param>
/// <param name="TraditionalChinese">The name in Traditional Chinese.</param>
/// <param name="Color">The color of the label when it is created, as <c>#RRGGBB</c>.</param>
/// <param name="Meaning">When the model should choose it, written for the model.</param>
public sealed record StatusLabel(
    string Key,
    string English,
    string SimplifiedChinese,
    string TraditionalChinese,
    string Color,
    string Meaning)
{
    /// <summary>
    /// Gets the preset labels.
    /// </summary>
    public static IReadOnlyList<StatusLabel> All { get; } =
    [
        new(
            "important", "Important", "重要", "重要", "#E53935",
            "the recipient should look at it soon, for example a personal request, a payment due or something at stake"),
        new(
            "needsReply", "Needs Reply", "需要回复", "需要回覆", "#1E88E5",
            "someone asked the recipient a question or is waiting for an answer"),
        new(
            "needsAction", "Needs Action", "需要处理", "需要處理", "#FB8C00",
            "the recipient has to do something other than answering, for example pay, sign, submit or attend"),
        new(
            "deadline", "Has Deadline", "有截止日期", "有截止日期", "#8E24AA",
            "the email names a date or time by which something has to happen"),
    ];

    /// <summary>
    /// Finds a preset label by the key a model answered with.
    /// </summary>
    /// <param name="key">The key; case and surrounding blanks do not matter.</param>
    /// <returns>The label, or <see langword="null"/> for a key that is not a preset.</returns>
    public static StatusLabel? FromKey(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return All.FirstOrDefault(s => string.Equals(s.Key, key.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Finds the preset label that has a name in any language.
    /// </summary>
    /// <param name="name">The label name, with its levels normalized.</param>
    /// <returns>The preset label, or <see langword="null"/> when the name belongs to none.</returns>
    public static StatusLabel? FromName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return All.FirstOrDefault(s => s.HasName(name));
    }

    /// <summary>
    /// Gets the color a label of that name is created with.
    /// </summary>
    /// <param name="name">The label name.</param>
    /// <returns>The color of the preset label, or <see langword="null"/> when the name is not a preset one.</returns>
    public static string? ColorOf(string name)
    {
        return FromName(name)?.Color;
    }

    /// <summary>
    /// Gets the name in a language.
    /// </summary>
    /// <param name="language">The language of the interface.</param>
    /// <returns>The flat label name.</returns>
    public string NameIn(AiLanguage language)
    {
        return language switch
        {
            AiLanguage.SimplifiedChinese => SimplifiedChinese,
            AiLanguage.TraditionalChinese => TraditionalChinese,
            _ => English,
        };
    }

    /// <summary>
    /// Tells whether a name is this label's name in any language, ignoring case.
    /// </summary>
    /// <param name="name">The label name.</param>
    /// <returns><see langword="true"/> when it is.</returns>
    public bool HasName(string name)
    {
        var trimmed = name.Trim();
        return string.Equals(trimmed, English, StringComparison.OrdinalIgnoreCase)
            || string.Equals(trimmed, SimplifiedChinese, StringComparison.OrdinalIgnoreCase)
            || string.Equals(trimmed, TraditionalChinese, StringComparison.OrdinalIgnoreCase);
    }
}
