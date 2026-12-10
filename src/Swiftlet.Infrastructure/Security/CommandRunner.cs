using System.Diagnostics;
using System.Text;

namespace Swiftlet.Infrastructure.Security;

/// <summary>
/// The result of running an external command.
/// </summary>
/// <param name="ExitCode">The process exit code.</param>
/// <param name="StandardOutput">The text written to standard output.</param>
/// <param name="StandardError">The text written to standard error.</param>
internal sealed record CommandResult(int ExitCode, string StandardOutput, string StandardError);

/// <summary>
/// Runs external command-line tools, abstracted so the keychain stores can be tested without them.
/// </summary>
internal interface ICommandRunner
{
    /// <summary>
    /// Runs a command without a shell; arguments are passed verbatim.
    /// </summary>
    /// <param name="fileName">The executable name or path.</param>
    /// <param name="arguments">The arguments.</param>
    /// <param name="standardInput">Text written to the command's standard input, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The command result.</returns>
    /// <exception cref="System.ComponentModel.Win32Exception">The executable could not be started.</exception>
    Task<CommandResult> RunAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        string? standardInput,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Runs commands as child processes.
/// </summary>
/// <param name="timeout">How long a command may run, or <see langword="null"/> for <see cref="DefaultTimeout"/>.</param>
internal sealed class ProcessCommandRunner(TimeSpan? timeout = null) : ICommandRunner
{
    /// <summary>
    /// How long a command may run unless another limit is given. A locked keyring can wait for the user to unlock it, so
    /// the limit is generous, but it keeps a command that never answers from holding up the start of the application for good.
    /// </summary>
    internal static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(2);

    /// <summary>
    /// How long a command may run.
    /// </summary>
    private readonly TimeSpan _timeout = timeout ?? DefaultTimeout;

    /// <inheritdoc />
    public async Task<CommandResult> RunAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        string? standardInput,
        CancellationToken cancellationToken = default)
    {
        var startInfo = new ProcessStartInfo(fileName)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException($"Could not start {fileName}.");
        using var expiry = new CancellationTokenSource(_timeout);
        using var limited = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, expiry.Token);
        var token = limited.Token;
        var output = process.StandardOutput.ReadToEndAsync(token);
        var error = process.StandardError.ReadToEndAsync(token);
        try
        {
            if (standardInput is not null)
            {
                try
                {
                    await process.StandardInput.WriteAsync(standardInput.AsMemory(), token);
                }
                catch (IOException)
                {
                    // The command ended before reading its input; its exit code and output tell what happened.
                }
            }

            try
            {
                process.StandardInput.Close();
            }
            catch (IOException)
            {
                // Same: the pipe is already gone.
            }

            await process.WaitForExitAsync(token);
            return new CommandResult(process.ExitCode, await output, await error);
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException)
        {
            // Cancelled, timed out or broken: the child must not outlive the call, and the output readers are
            // observed so that none of them ends up as an unobserved failed task.
            Terminate(process);
            await ObserveAsync(output, error);
            if (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException($"{Path.GetFileName(fileName)} did not finish within {_timeout}.");
            }

            throw;
        }
    }

    /// <summary>
    /// Ends a process and its children, if it is still running.
    /// </summary>
    /// <param name="process">The process.</param>
    private static void Terminate(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
            // Already exited.
        }
    }

    /// <summary>
    /// Waits for output readers that were stopped, ignoring the failures a stop causes.
    /// </summary>
    /// <param name="readers">The reader tasks.</param>
    /// <returns>A task that completes when every reader has finished.</returns>
    private static async Task ObserveAsync(params Task[] readers)
    {
        foreach (var reader in readers)
        {
            try
            {
                await reader;
            }
            catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException)
            {
                // The reader was cancelled or its pipe closed with the process.
            }
        }
    }
}
