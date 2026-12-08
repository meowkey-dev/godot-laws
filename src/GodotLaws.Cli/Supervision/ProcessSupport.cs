using System.Diagnostics;
using System.Text;
using GodotLaws.Core;

namespace GodotLaws.Cli.Supervision;

public sealed record ProcessCommand(string FileName, IReadOnlyList<string> Arguments, string? WorkingDirectory = null,
    IReadOnlyDictionary<string, string>? Environment = null);

/// <summary>A monotonic budget shared across build and worker phases.</summary>
public sealed class SupervisionBudget(TimeSpan duration, TimeSpan cleanupGracePeriod)
{
    private readonly TimeSpan _duration = duration > TimeSpan.Zero ? duration : throw new ArgumentOutOfRangeException(nameof(duration));
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    public TimeSpan Remaining => _duration - _clock.Elapsed > TimeSpan.Zero ? _duration - _clock.Elapsed : TimeSpan.Zero;
    public TimeSpan CleanupGracePeriod { get; } = cleanupGracePeriod > TimeSpan.Zero ? cleanupGracePeriod : throw new ArgumentOutOfRangeException(nameof(cleanupGracePeriod));
    public CancellationTokenSource Link(CancellationToken cancellationToken)
    {
        var source = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        source.CancelAfter(Remaining);
        return source;
    }
}

public sealed record BuildProcessResult(VerificationOutcome Outcome, int? ExitCode, bool ProcessExited,
    string StandardOutput, string StandardError, string? Reason);

public static class BuildSupervisor
{
    public static async Task<BuildProcessResult> RunAsync(ProcessCommand command, SupervisionBudget budget, CancellationToken cancellationToken = default)
    {
        using var deadline = budget.Link(cancellationToken);
        if (deadline.IsCancellationRequested)
            return new(VerificationOutcome.Incomplete, null, true, "", "", "Build deadline or cancellation before start.");
        try
        {
            using var process = ProcessSupport.Start(command);
            using var drainCancel = new CancellationTokenSource();
            var stdout = ProcessSupport.Drain(process.StandardOutput.BaseStream, drainCancel.Token);
            var stderr = ProcessSupport.Drain(process.StandardError.BaseStream, drainCancel.Token);
            var cleanupClock = new Stopwatch();
            VerificationOutcome outcome;
            string? reason = null;
            try
            {
                await process.WaitForExitAsync(deadline.Token);
                outcome = process.ExitCode == 0 ? VerificationOutcome.Passed : VerificationOutcome.Error;
                if (outcome == VerificationOutcome.Error) reason = $"Build exited with code {process.ExitCode}.";
            }
            catch (OperationCanceledException)
            {
                outcome = VerificationOutcome.Incomplete;
                reason = "Build deadline or cancellation.";
                cleanupClock.Start();
                if (!await ProcessSupport.Stop(process, TimeSpan.FromTicks(budget.CleanupGracePeriod.Ticks * 3 / 4)))
                { outcome = VerificationOutcome.Error; reason = "Build process did not exit within cleanup grace period."; }
            }
            var drainBudget = cleanupClock.IsRunning ? budget.CleanupGracePeriod - cleanupClock.Elapsed : budget.CleanupGracePeriod;
            if (drainBudget < TimeSpan.Zero) drainBudget = TimeSpan.Zero;
            var (outText, errText) = await ProcessSupport.EndDrains(stdout, stderr, drainCancel,
                process.StandardOutput.BaseStream, process.StandardError.BaseStream, drainBudget);
            return new(outcome, process.HasExited ? process.ExitCode : null, process.HasExited, outText, errText, reason);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new(VerificationOutcome.Error, null, true, "", "", ex.Message);
        }
    }
}

internal static class ProcessSupport
{
    internal const int MaxCapturedCharacters = 65_536;
    public static Process Start(ProcessCommand command, string? pipeName = null)
    {
        var info = new ProcessStartInfo(command.FileName)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        if (command.WorkingDirectory is not null) info.WorkingDirectory = command.WorkingDirectory;
        foreach (var arg in command.Arguments) info.ArgumentList.Add(arg);
        if (command.Environment is not null)
            foreach (var (key, value) in command.Environment) info.Environment[key] = value;
        if (pipeName is not null) info.Environment["GODOT_LAWS_PROTOCOL_PIPE"] = pipeName;
        return Process.Start(info) ?? throw new InvalidOperationException("Process did not start.");
    }

    public static async Task<string> Drain(Stream stream, CancellationToken token)
    {
        var decoder = Encoding.UTF8.GetDecoder();
        var bytes = new byte[4096];
        var chars = new char[4096];
        var output = new StringBuilder();
        try
        {
            while (true)
            {
                var read = await stream.ReadAsync(bytes, token);
                if (read == 0) break;
                decoder.Convert(bytes.AsSpan(0, read), chars, flush: false, out _, out var used, out _);
                if (output.Length < MaxCapturedCharacters)
                    output.Append(chars.AsSpan(0, Math.Min(used, MaxCapturedCharacters - output.Length)));
            }
        }
        catch (OperationCanceledException) { }
        catch (IOException) { }
        catch (ObjectDisposedException) { }
        return output.ToString();
    }

    public static async Task<(string Output, string Error)> EndDrains(Task<string> stdout, Task<string> stderr,
        CancellationTokenSource cancel, Stream outputStream, Stream errorStream, TimeSpan grace)
    {
        var both = Task.WhenAll(stdout, stderr);
        var reserve = TimeSpan.FromTicks(Math.Min(grace.Ticks / 4, TimeSpan.FromMilliseconds(250).Ticks));
        try { await both.WaitAsync(grace - reserve); }
        catch (TimeoutException)
        {
            cancel.Cancel();
            outputStream.Dispose();
            errorStream.Dispose();
            await both.WaitAsync(reserve);
        }
        return (await stdout, await stderr);
    }

    public static async Task<bool> Stop(Process process, TimeSpan grace)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { return false; }
        try { await process.WaitForExitAsync().WaitAsync(grace); }
        catch (TimeoutException) { return false; }
        return process.HasExited;
    }
}
