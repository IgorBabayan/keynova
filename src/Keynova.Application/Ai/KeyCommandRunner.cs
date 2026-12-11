using System.ComponentModel;
using System.Diagnostics;

namespace Keynova.Application.Ai;

/// <summary>
/// Runs the user's key command directly (never through a shell), without a window, and stops it — with anything it
/// started — when it takes too long or the request is cancelled. Output is capped so a runaway program can't fill memory.
/// </summary>
public sealed class KeyCommandRunner : IKeyCommandRunner
{
    public const int MaxOutputChars = 64 * 1024;

    public async Task<CommandOutput> RunAsync(CommandLine command, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo(command.Program)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
            StandardErrorEncoding = System.Text.Encoding.UTF8,
        };
        foreach (var argument in command.Arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        Process process;
        try
        {
            process = Process.Start(startInfo) ?? throw new InvalidOperationException($"{command.Program} didn't start.");
        }
        catch (Win32Exception ex)
        {
            throw new InvalidOperationException($"{command.Program} couldn't be started: {ex.Message}", ex);
        }

        using (process)
        {
            // Nothing is typed into it: a program waiting for input ends instead of hanging until the timeout.
            process.StandardInput.Close();
            var output = ReadCappedAsync(process.StandardOutput);
            var error = ReadCappedAsync(process.StandardError);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(timeout);
            try
            {
                await process.WaitForExitAsync(limit.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (InvalidOperationException)
                {
                    // It ended on its own just now.
                }

                cancellationToken.ThrowIfCancellationRequested();
                throw new TimeoutException($"{Path.GetFileName(command.Program)} didn't finish within {timeout.TotalSeconds:0} seconds.");
            }

            return new CommandOutput(process.ExitCode, await output.ConfigureAwait(false), await error.ConfigureAwait(false));
        }
    }

    private static async Task<string> ReadCappedAsync(StreamReader reader)
    {
        var buffer = new char[4096];
        var text = new System.Text.StringBuilder();
        int read;
        while ((read = await reader.ReadAsync(buffer).ConfigureAwait(false)) > 0)
        {
            if (text.Length < MaxOutputChars)
            {
                text.Append(buffer, 0, Math.Min(read, MaxOutputChars - text.Length));
            }
        }

        return text.ToString();
    }
}
