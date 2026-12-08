#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace GodotLaws.Editor;

public sealed record CliRunResult(string StandardOutput, string StandardError, int ExitCode);

public sealed class CliRunner
{
    private readonly object _gate = new();
    private Process? _process;
    private volatile bool _stopRequested;

    public async Task<CliRunResult> RunAsync(string executable, IReadOnlyList<string> arguments,
        string workingDirectory, CancellationToken cancellationToken = default)
    {
        var start = new ProcessStartInfo(executable)
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        start.Environment["GODOT_LAWS_EDITOR_CANCEL_STDIN"] = "1";
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = new Process { StartInfo = start };
        lock (_gate)
        {
            if (_process is not null) throw new InvalidOperationException("A CLI run is already active.");
            cancellationToken.ThrowIfCancellationRequested();
            _process = process;
            _stopRequested = false;
            try { process.Start(); }
            catch
            {
                _process = null;
                throw;
            }
        }
        using var registration = cancellationToken.Register(Stop);
        try
        {
            var stdout = ReadBoundedAsync(process.StandardOutput, 4 * 1024 * 1024, process);
            var stderr = ReadBoundedAsync(process.StandardError, 256 * 1024, process);
            var exited = process.WaitForExitAsync();
            await Task.WhenAll(stdout, stderr, exited);
            var result = new CliRunResult(stdout.Result, stderr.Result, process.ExitCode);
            if (_stopRequested || cancellationToken.IsCancellationRequested)
                throw new OperationCanceledException(cancellationToken);
            return result;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            KillTree(process);
            try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(2)); }
            catch (TimeoutException) { }
            throw;
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_process, process))
                {
                    _process = null;
                    _stopRequested = false;
                }
            }
        }
    }

    public void Stop()
    {
        lock (_gate)
        {
            if (_process is null || _stopRequested) return;
            _stopRequested = true;
            var process = _process;
            try
            {
                process.StandardInput.WriteLine("cancel");
                process.StandardInput.Flush();
            }
            catch (IOException) { }
            catch (InvalidOperationException) { }
            _ = KillAfterGraceAsync(process);
        }
    }

    private static async Task KillAfterGraceAsync(Process process)
    {
        await Task.Delay(TimeSpan.FromMilliseconds(500));
        KillTree(process);
    }

    private static void KillTree(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) { }
    }

    private static async Task<string> ReadBoundedAsync(StreamReader reader, int maxCharacters, Process process)
    {
        var buffer = new char[8192];
        var text = new StringBuilder();
        int count;
        while ((count = await reader.ReadAsync(buffer)) != 0)
        {
            if (text.Length > maxCharacters - count)
            {
                KillTree(process);
                throw new InvalidDataException("CLI output exceeded the editor display limit.");
            }
            text.Append(buffer, 0, count);
        }
        return text.ToString();
    }
}
