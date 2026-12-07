using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;

namespace Swiftlet.Application.Ai;

/// <summary>
/// A service ready to be asked.
/// </summary>
/// <param name="Profile">The saved service to ask.</param>
/// <param name="Endpoint">The address.</param>
public sealed record AiTarget(AiProfile Profile, Uri Endpoint);

/// <summary>
/// Sends one question to the AI service and streams the answer. Everything that leaves the computer for AI, apart from
/// the connection test, goes through here, and only to a <see cref="RequireTarget"/>.
/// </summary>
/// <param name="settings">The AI settings.</param>
/// <param name="clients">The client factory.</param>
/// <param name="keys">The API key store.</param>
public sealed class AiAnswers(IAiSettings settings, IAiClientFactory clients, AiKeyStore keys)
{
    /// <summary>
    /// The output limit for Claude, whose own default is far too small; its thinking counts too. Other services keep
    /// their own default, because many reject a limit above what the model supports.
    /// </summary>
    private const int ClaudeOutputTokens = 16_000;

    /// <summary>
    /// Gets the service a feature uses.
    /// </summary>
    /// <param name="feature">The feature asking.</param>
    /// <returns>The service.</returns>
    /// <exception cref="AiException">The feature has no service.</exception>
    public AiTarget RequireTarget(AiFeature feature)
    {
        return settings.Ai.ProfileFor(feature) is { } profile && AiEndpoint.TryParse(profile.Endpoint, out var endpoint)
            ? new AiTarget(profile, endpoint)
            : throw new AiException(AiFailure.NotConfigured);
    }

    /// <summary>
    /// Determines whether a feature still uses a service taken earlier with <see cref="RequireTarget"/>. Work that
    /// sends several requests asks before each of them, so that nothing goes to a service the user took away.
    /// </summary>
    /// <param name="feature">The feature asking.</param>
    /// <param name="target">The service taken earlier.</param>
    /// <returns><see langword="true"/> when the feature has the same service, unchanged.</returns>
    public bool IsStillTarget(AiFeature feature, AiTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        return settings.Ai.ProfileFor(feature) == target.Profile;
    }

    /// <summary>
    /// Gets a value indicating whether new mail is still to be classified automatically.
    /// </summary>
    public bool IsAutoClassifyActive => settings.Ai.IsAutoClassifyActive;

    /// <summary>
    /// Asks a question and streams the answer: its text without a leading reasoning block, then whether it was cut off.
    /// A refusal ends the answer with <see cref="AiOutputKind.Refused"/>.
    /// </summary>
    /// <param name="target">The service.</param>
    /// <param name="instructions">The instructions for the model.</param>
    /// <param name="content">The material the instructions are about.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The parts of the answer.</returns>
    public async IAsyncEnumerable<AiOutput> AskAsync(
        AiTarget target,
        string instructions,
        string content,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        var (profile, endpoint) = target;
        var apiKey = await keys.GetAsync(profile.Id, profile.Provider, endpoint, cancellationToken);
        using var client = clients.Create(new AiConnection(profile.Provider, endpoint, profile.Model.Trim(), apiKey));
        List<ChatMessage> prompt = [new(ChatRole.System, instructions), new(ChatRole.User, content)];
        var options = new ChatOptions
        {
            MaxOutputTokens = profile.Provider == AiProvider.Claude ? ClaudeOutputTokens : null,
        };

        var filter = new ThinkTagFilter();
        ChatFinishReason? finish = null;
        await foreach (var update in client.GetStreamingResponseAsync(prompt, options, cancellationToken))
        {
            finish = update.FinishReason ?? finish;
            var visible = filter.Push(update.Text);
            if (visible.Length > 0)
            {
                yield return new AiOutput(AiOutputKind.Text, visible);
            }
        }

        if (finish == ChatFinishReason.ContentFilter)
        {
            yield return new AiOutput(AiOutputKind.Refused);
            yield break;
        }

        var rest = filter.Flush();
        if (rest.Length > 0)
        {
            yield return new AiOutput(AiOutputKind.Text, rest);
        }

        if (finish == ChatFinishReason.Length)
        {
            yield return new AiOutput(AiOutputKind.OutputTruncated);
        }
    }
}
