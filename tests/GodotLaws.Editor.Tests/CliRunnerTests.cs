using GodotLaws.Editor;
using Xunit;

namespace GodotLaws.Editor.Tests;

public sealed class CliRunnerTests
{
    [Fact]
    public async Task CapturesCliOutputAndExitCode()
    {
        var runner = new CliRunner();
        var result = await runner.RunAsync("/bin/sh", ["-c", "printf report; printf warning >&2; exit 3"],
            Directory.GetCurrentDirectory());
        Assert.Equal(3, result.ExitCode);
        Assert.Equal("report", result.StandardOutput);
        Assert.Equal("warning", result.StandardError);
    }

    [Fact]
    public async Task StopTerminatesLongRunningCliWithinGrace()
    {
        var runner = new CliRunner();
        var run = runner.RunAsync("/bin/sh", ["-c", "sleep 60"], Directory.GetCurrentDirectory());
        await Task.Delay(100);
        runner.Stop();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task StopRequestsCooperativeCancellationBeforeKilling()
    {
        var marker = Path.Combine(Path.GetTempPath(), "godot-laws-editor-" + Guid.NewGuid().ToString("N"));
        try
        {
            var runner = new CliRunner();
            var run = runner.RunAsync("/bin/sh", ["-c", $"read line; printf '%s' \"$line\" > '{marker}'"],
                Directory.GetCurrentDirectory());
            await Task.Delay(100);
            runner.Stop();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.Equal("cancel", File.ReadAllText(marker));
        }
        finally { if (File.Exists(marker)) File.Delete(marker); }
    }
}
