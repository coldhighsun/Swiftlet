using Swiftlet.Application.Ai;
using Swiftlet.Desktop.Localization;

namespace Swiftlet.Desktop.Formatting;

/// <summary>
/// The text shown for a failed AI request.
/// </summary>
public static class AiFailureText
{
    /// <summary>
    /// Describes why a request failed.
    /// </summary>
    /// <param name="localizer">The localizer.</param>
    /// <param name="failure">The failure.</param>
    /// <returns>The text.</returns>
    public static string Describe(ILocalizer localizer, AiFailure failure)
    {
        ArgumentNullException.ThrowIfNull(localizer);
        return failure switch
        {
            AiFailure.Unauthorized => localizer["Ai_ErrorUnauthorized"],
            AiFailure.NotFound => localizer["Ai_ErrorNotFound"],
            AiFailure.RateLimited => localizer["Ai_ErrorRateLimited"],
            AiFailure.Rejected => localizer["Ai_ErrorRejected"],
            AiFailure.Unavailable => localizer["Ai_ErrorUnavailable"],
            AiFailure.Network => localizer["Ai_ErrorNetwork"],
            AiFailure.Timeout => localizer["Ai_ErrorTimeout"],
            AiFailure.NotConfigured => localizer["Ai_ErrorNotConfigured"],
            AiFailure.TooLong => localizer["Ai_ErrorTooLong"],
            _ => localizer["Ai_ErrorUnknown"],
        };
    }

    /// <summary>
    /// Describes a failed request, followed by the reason the service gave when there is one.
    /// </summary>
    /// <param name="localizer">The localizer.</param>
    /// <param name="exception">The failure.</param>
    /// <returns>The text.</returns>
    public static string Describe(ILocalizer localizer, AiException exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return Describe(localizer, exception.Failure, exception.StatusCode, exception.Detail);
    }

    /// <summary>
    /// Describes why a request failed, followed by the reason the service gave when there is one.
    /// </summary>
    /// <param name="localizer">The localizer.</param>
    /// <param name="failure">The failure.</param>
    /// <param name="statusCode">The HTTP status code, if a response arrived.</param>
    /// <param name="detail">The reason the service gave, if any.</param>
    /// <returns>The text.</returns>
    public static string Describe(ILocalizer localizer, AiFailure failure, int? statusCode, string? detail)
    {
        var text = Describe(localizer, failure);
        return statusCode is { } status && detail is not null
            ? $"{text}\n{localizer.Format("Ai_ErrorDetail", status, detail)}"
            : text;
    }
}
