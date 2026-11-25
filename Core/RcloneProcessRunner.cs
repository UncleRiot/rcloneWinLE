using System.Diagnostics;
using System.Text;

namespace RcloneWinLE.Core;

public sealed record CommandResult(int ExitCode, string Output, string Error);

public interface IRcloneRunner
{
    Task<CommandResult> RunAsync(string executable, IReadOnlyList<string> arguments,
        IReadOnlyDictionary<string, string>? environment = null, string? standardInput = null,
        TimeSpan? timeout = null, CancellationToken cancellationToken = default);
}

public sealed class RcloneProcessRunner(Func<IReadOnlyDictionary<string, string>>? defaultEnvironment = null) : IRcloneRunner
{
    public async Task<CommandResult> RunAsync(string executable, IReadOnlyList<string> arguments,
        IReadOnlyDictionary<string, string>? environment = null, string? standardInput = null,
        TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        if (!Path.IsPathFullyQualified(executable) || !File.Exists(executable))
            throw new FileNotFoundException(L.Text("NoValidRcloneEngineSelected"), executable);
        using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout ?? TimeSpan.FromSeconds(60));
        ProcessStartInfo start = new(executable)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false)
        };
        foreach (string arg in arguments) start.ArgumentList.Add(arg);
        // SSOT-CHILD-ENVIRONMENT: inherited rclone flags may enable RC or replace credentials/config.
        foreach (string key in start.Environment.Keys.Where(x => x.StartsWith("RCLONE_", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        start.Environment["RCLONE_ASK_PASSWORD"] = "false";
        if (defaultEnvironment is not null)
            foreach (var item in defaultEnvironment()) start.Environment[item.Key] = item.Value;
        if (environment is not null)
            foreach (var item in environment) start.Environment[item.Key] = item.Value;
        using Process process = new() { StartInfo = start };
        if (!process.Start()) throw new IOException(L.Text("RcloneCouldNotBeStarted"));
        Task<string> output = process.StandardOutput.ReadToEndAsync(deadline.Token);
        Task<string> error = process.StandardError.ReadToEndAsync(deadline.Token);
        try
        {
            if (standardInput is not null) await process.StandardInput.WriteAsync(standardInput.AsMemory(), deadline.Token).ConfigureAwait(false);
            process.StandardInput.Close();
            await process.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
            return new CommandResult(process.ExitCode, await output.ConfigureAwait(false), await error.ConfigureAwait(false));
        }
        catch (OperationCanceledException)
        {
            // This runner is for bounded configuration/read/update commands, never active mount processes.
            await CleanupAsync().ConfigureAwait(false);
            if (cancellationToken.IsCancellationRequested) throw;
            throw new TimeoutException(L.Text("TheRcloneCallTimedOut"));
        }
        catch
        {
            // A broken stdin pipe or failed reader must not leave a configuration child running.
            await CleanupAsync().ConfigureAwait(false);
            throw;
        }

        async Task CleanupAsync()
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) when (process.HasExited) { /* Exit raced the kill request. */ }
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            try { await Task.WhenAll(output, error).ConfigureAwait(false); }
            catch (OperationCanceledException) { /* Observe both canceled readers; the original error is preserved. */ }
            catch (IOException) { /* Closing a killed child's pipes may fail while unwinding. */ }
        }
    }
}
