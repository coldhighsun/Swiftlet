using System.ClientModel;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Anthropic.Exceptions;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Swiftlet.Application.Ai;

namespace Swiftlet.Infrastructure.Ai;

/// <summary>
/// Turns every failure of an SDK client into an <see cref="AiException"/>. SDK exceptions carry the service's answer,
/// which may echo mail content, so they must not travel further into code that logs them; only the reason in the answer
/// is kept, in <see cref="AiException.Detail"/>, which is never logged.
/// </summary>
/// <param name="inner">The SDK client.</param>
/// <param name="resource">What else has to be disposed with the client.</param>
/// <param name="apiKey">The key of the service, removed from the reason it gives; optional.</param>
/// <param name="logger">The logger; optional.</param>
internal sealed class TranslatingChatClient(IChatClient inner, IDisposable resource, string? apiKey, ILogger? logger)
    : DelegatingChatClient(inner)
{
    /// <summary>
    /// The most characters kept of the reason a service gave.
    /// </summary>
    private const int MaxDetailCharacters = 500;

    /// <summary>
    /// The fewest characters a key must have to be masked; shorter ones are placeholders of local services, and
    /// replacing them would garble the reason.
    /// </summary>
    private const int MinMaskedKeyCharacters = 8;

    /// <inheritdoc />
    public override async Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return await base.GetResponseAsync(messages, options, cancellationToken);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            // Everything is translated, unknown failures included: any of them could quote the request.
            throw Translate(ex);
        }
    }

    /// <inheritdoc />
    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        IAsyncEnumerator<ChatResponseUpdate> updates;
        try
        {
            updates = base.GetStreamingResponseAsync(messages, options, cancellationToken)
                .GetAsyncEnumerator(cancellationToken);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            // See GetResponseAsync.
            throw Translate(ex);
        }

        await using (updates)
        {
            while (true)
            {
                try
                {
                    if (!await updates.MoveNextAsync())
                    {
                        break;
                    }
                }
                catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
                {
                    // See GetResponseAsync.
                    throw Translate(ex);
                }

                yield return updates.Current;
            }
        }
    }

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            resource.Dispose();
        }
    }

    /// <summary>
    /// Builds the replacement of an SDK failure and records its type, which holds nothing of the request.
    /// </summary>
    /// <param name="exception">The failure.</param>
    /// <returns>The replacement.</returns>
    private AiException Translate(Exception exception)
    {
        var (failure, status) = exception switch
        {
            AnthropicApiException api => (FromStatus((int)api.StatusCode), (int?)api.StatusCode),
            ClientResultException { Status: > 0 } result => (FromStatus(result.Status), result.Status),
            ClientResultException or AnthropicIOException or HttpRequestException or IOException => (AiFailure.Network, null),
            AnthropicSseException => (AiFailure.Unavailable, null),

            // Not requested by the caller, so a time limit ran out.
            OperationCanceledException or TimeoutException => (AiFailure.Timeout, null),
            _ => (AiFailure.Unknown, null),
        };
        logger?.LogWarning(
            "The AI service request failed: {Failure}, status {Status}, {ExceptionType}",
            failure,
            status,
            exception.GetType().Name);
        return new AiException(failure, status) { Detail = DetailOf(exception) };
    }

    /// <summary>
    /// Reads the reason a service gave for refusing a request.
    /// </summary>
    /// <param name="exception">The failure.</param>
    /// <returns>The reason on one line, shortened and without the key; <see langword="null"/> if there is none.</returns>
    private string? DetailOf(Exception exception)
    {
        var body = exception switch
        {
            AnthropicApiException api => api.ResponseBody,
            ClientResultException result => ResponseBodyOf(result),
            _ => null,
        };
        if (string.IsNullOrWhiteSpace(body))
        {
            return null;
        }

        var text = ReasonIn(body);
        if (text is null)
        {
            return null;
        }

        // Masked before shortening, so the cut cannot leave a part of the key behind.
        if (apiKey is { Length: >= MinMaskedKeyCharacters })
        {
            text = text.Replace(apiKey, "***", StringComparison.Ordinal);
        }

        text = string.Join(
            ' ',
            new string([.. text.Select(c => char.IsControl(c) ? ' ' : c)])
                .Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (text.Length > MaxDetailCharacters)
        {
            var length = char.IsHighSurrogate(text[MaxDetailCharacters - 1]) ? MaxDetailCharacters - 1 : MaxDetailCharacters;
            text = string.Concat(text.AsSpan(0, length), "…");
        }

        return text.Length == 0 ? null : text;
    }

    /// <summary>
    /// Reads the answer of a failed request of the OpenAI client.
    /// </summary>
    /// <param name="exception">The failure.</param>
    /// <returns>The answer, if one was kept.</returns>
    private static string? ResponseBodyOf(ClientResultException exception)
    {
        try
        {
            return exception.GetRawResponse()?.Content.ToString();
        }
        catch (InvalidOperationException)
        {
            // The answer was not buffered; the failure is then reported without a reason.
            return null;
        }
    }

    /// <summary>
    /// Finds the reason in an answer: <c>error.message</c>, a text <c>error</c> or <c>message</c> of a JSON answer, or
    /// the answer itself when it is plain text. Of a JSON list, the first element is read.
    /// </summary>
    /// <param name="body">The answer.</param>
    /// <returns>The reason, or <see langword="null"/> for an answer without a readable one.</returns>
    private static string? ReasonIn(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Array && root.GetArrayLength() > 0)
            {
                root = root[0];
            }

            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            if (root.TryGetProperty("error", out var error))
            {
                if (error.ValueKind == JsonValueKind.String)
                {
                    return error.GetString();
                }

                if (error.ValueKind == JsonValueKind.Object
                    && error.TryGetProperty("message", out var nested)
                    && nested.ValueKind == JsonValueKind.String)
                {
                    return nested.GetString();
                }
            }

            return root.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.String
                ? message.GetString()
                : null;
        }
        catch (JsonException)
        {
            // Not JSON: plain text is the reason itself, a web page is not.
            return body.TrimStart().StartsWith('<') ? null : body;
        }
        catch (InvalidOperationException)
        {
            // A text with half a surrogate pair, such as a cut emoji, cannot be read; the failure is then reported
            // without a reason.
            return null;
        }
    }

    /// <summary>
    /// Maps an HTTP status code to a failure.
    /// </summary>
    /// <param name="status">The status code.</param>
    /// <returns>The failure.</returns>
    private static AiFailure FromStatus(int status)
    {
        return status switch
        {
            401 or 403 => AiFailure.Unauthorized,
            404 => AiFailure.NotFound,
            408 => AiFailure.Timeout,
            402 or 429 => AiFailure.RateLimited,
            >= 500 => AiFailure.Unavailable,
            >= 400 => AiFailure.Rejected,

            // Redirects are not followed.
            >= 300 => AiFailure.NotFound,
            _ => AiFailure.Unknown,
        };
    }
}
