using GodotLaws.Cli;
using GodotLaws.Cli.Worker;

if (args is ["--worker"]) return await WorkerHost.RunAsync();
using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, eventArgs) => { eventArgs.Cancel = true; cancellation.Cancel(); };
Task? editorCancelListener = null;
if (Environment.GetEnvironmentVariable("GODOT_LAWS_EDITOR_CANCEL_STDIN") == "1")
{
    editorCancelListener = Task.Run(async () =>
    {
        try
        {
            if (await Console.In.ReadLineAsync(cancellation.Token) == "cancel") cancellation.Cancel();
        }
        catch (OperationCanceledException) { }
    });
}
var exitCode = await CliApplication.RunAsync(args, Console.Out, Console.Error, cancellation.Token);
cancellation.Cancel();
if (editorCancelListener is not null)
{
    try { await editorCancelListener.WaitAsync(TimeSpan.FromMilliseconds(500)); }
    catch (TimeoutException) { }
}
return exitCode;
