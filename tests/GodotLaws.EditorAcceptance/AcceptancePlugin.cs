#if TOOLS
using Godot;
using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;

// Test-only editor plugin. Copied into an initialized temporary project by the acceptance script.
[Tool]
public partial class AcceptancePlugin : EditorPlugin
{
    private bool _started;
    public override void _Process(double delta)
    {
        if (_started) return;
        _started = true;
        _ = Exercise();
    }

    private Node? Dock => EditorInterface.Singleton.GetBaseControl().FindChild("GodotLawsDock", true, false);
    private T Control<T>(string name) where T : Node => (T)(Dock?.FindChild(name, true, false)
        ?? throw new InvalidOperationException("Missing dock control: " + name));
    private string Status => Control<Label>("Status").Text;
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
    private async Task Until(Func<bool> predicate, string description, int seconds = 40)
    {
        var watch = Stopwatch.StartNew();
        while (!predicate())
        {
            if (watch.Elapsed.TotalSeconds > seconds) throw new TimeoutException(description);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }
    }
    private async Task Run(string expected)
    {
        Control<Button>("Run").EmitSignal(BaseButton.SignalName.Pressed);
        await Until(() => !Control<Button>("Run").Disabled, "Run did not finish");
        var prefix = expected == "error" ? "Error:" : expected == "pass" ? "Suite: Passed" : "Suite: Failed";
        Check(Status.StartsWith(prefix, StringComparison.OrdinalIgnoreCase), "Unexpected status: " + Status);
    }

    private async Task Exercise()
    {
        string? corrected = null;
        var source = ProjectSettings.GlobalizePath("res://Game.Core/CombatRules.cs");
        try
        {
            await Until(() => Dock is not null, "Dock missing");
            await Until(() => Control<Button>("Run").IsVisibleInTree() && Control<Button>("Run").Size.Y > 0,
                "Dock exists but its controls are not visible", 8);
            var reloadMarker = ProjectSettings.GlobalizePath("res://acceptance-reload-ready");
            if (File.Exists(reloadMarker))
            {
                Check(EditorInterface.Singleton.GetBaseControl().FindChildren("GodotLawsDock", "", true, false).Count == 1,
                    "Editor reload duplicated the dock");
                await Run("pass");
                GD.Print("GODOT_LAWS_EDITOR_RELOAD_PASSED");
                GetTree().Quit(0);
                return;
            }
            await Run("pass");
            Check(Control<ItemList>("Laws").ItemCount == 4, "Expected all four laws");
            var filter = Control<LineEdit>("Filter");
            filter.Text = "Death";
            filter.EmitSignal(LineEdit.SignalName.TextChanged, filter.Text);
            Check(Control<ItemList>("Laws").ItemCount == 1, "Law filter did not narrow the list");
            filter.Text = "";
            filter.EmitSignal(LineEdit.SignalName.TextChanged, filter.Text);
            corrected = File.ReadAllText(source);
            const string guard = "CombatAction.PlayerAttack when state.PlayerHp > 0 && state.EnemyHp > 0";
            Check(corrected.Contains(guard), "Controlled bug guard missing");
            File.WriteAllText(source, corrected.Replace(guard, "CombatAction.PlayerAttack when state.EnemyHp > 0"));
            await Run("fail");
            var list = Control<ItemList>("Laws");
            var traceIndex = -1;
            for (var index = 0; index < list.ItemCount; index++)
                if (list.GetItemText(index).Contains("Death", StringComparison.OrdinalIgnoreCase)) traceIndex = index;
            Check(traceIndex >= 0, "Trace law missing");
            list.Select(traceIndex);
            list.EmitSignal(ItemList.SignalName.ItemSelected, traceIndex);
            var details = Control<RichTextLabel>("Details").Text;
            Check(details.Contains("EnemyAttack") && details.Contains("PlayerAttack"), "Trace actions missing from details");
            Check(!Control<Button>("CopyReproduction").Disabled, "Failure has no reproduction command");
            Check(!Control<Button>("OpenSource").Disabled, "Failure has no source navigation");
            Control<Button>("CopyReproduction").EmitSignal(BaseButton.SignalName.Pressed);
            if (DisplayServer.GetName() != "headless")
            {
                Check(DisplayServer.ClipboardGet().Contains("--case"), "Clipboard reproduction missing");
                if (System.Environment.GetEnvironmentVariable("GODOT_LAWS_ACCEPTANCE_SCREENSHOT") is { } screenshot)
                {
                    await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                    await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                    GetTree().Root.GetTexture().GetImage().SavePng(screenshot);
                }
            }
            Control<Button>("OpenSource").EmitSignal(BaseButton.SignalName.Pressed);
            await Until(() => EditorInterface.Singleton.GetScriptEditor().GetCurrentScript()?.ResourcePath
                .EndsWith("CombatLaws.cs", StringComparison.Ordinal) == true, "Source navigation did not open law");
            File.WriteAllText(source, corrected);
            await Run("pass");

            var marker = ProjectSettings.GlobalizePath("res://worker.pid");
            var hung = corrected.Replace("Math.Max(0, hp - Math.Max(0, damage))", "Hang()");
            hung = hung.Replace("public const int MaxHp = 3;", "public const int MaxHp = 3;\n" +
                "private static int Hang() { System.IO.File.WriteAllText(" +
                System.Text.Json.JsonSerializer.Serialize(marker) +
                ", System.Environment.ProcessId.ToString()); System.Threading.Thread.Sleep(-1); return 0; }");
            File.WriteAllText(source, hung);
            if (File.Exists(marker)) File.Delete(marker);
            Control<Button>("Run").EmitSignal(BaseButton.SignalName.Pressed);
            await Until(() => File.Exists(marker), "Hung law did not start");
            var pid = int.Parse(File.ReadAllText(marker));
            Control<Button>("Cancel").EmitSignal(BaseButton.SignalName.Pressed);
            await Until(() => !Control<Button>("Run").Disabled, "Cancel did not finish", 8);
            Check(!Status.Contains("pass", StringComparison.OrdinalIgnoreCase), "Cancel retained green");
            await Until(() => Exited(pid), "Cancel retained worker", 8);

            File.Delete(marker);
            Control<Button>("Run").EmitSignal(BaseButton.SignalName.Pressed);
            await Until(() => File.Exists(marker), "Second hung law did not start");
            pid = int.Parse(File.ReadAllText(marker));
            EditorInterface.Singleton.SetPluginEnabled("godot_laws", false);
            await Until(() => Dock is null && Exited(pid), "Disable retained dock or worker", 8);
            File.WriteAllText(source, corrected);
            EditorInterface.Singleton.SetPluginEnabled("godot_laws", true);
            await Until(() => Dock is not null, "Re-enable failed");
            await Run("pass");
            var cli = ProjectSettings.GlobalizePath("res://.godot-laws/tool/GodotLaws.Cli.dll");
            File.Move(cli, cli + ".acceptance-backup");
            try { await Run("error"); }
            finally { File.Move(cli + ".acceptance-backup", cli); }
            if (!OperatingSystem.IsWindows())
            {
                var fake = ProjectSettings.GlobalizePath("res://fake-cli.sh");
                var originalHost = System.Environment.GetEnvironmentVariable("DOTNET_HOST_PATH");
                try
                {
                    await Run("pass");
                    File.WriteAllText(fake, "#!/bin/sh\nprintf '%s' 'not-json'\n");
                    File.SetUnixFileMode(fake, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                    System.Environment.SetEnvironmentVariable("DOTNET_HOST_PATH", fake);
                    await Run("error");
                    Check(Control<ItemList>("Laws").ItemCount == 0, "Malformed report retained old laws");
                    File.WriteAllText(fake, "#!/bin/sh\nexit 0\n");
                    await Run("error");
                    File.WriteAllText(fake, "#!/bin/sh\nexit 2\n");
                    await Run("error");
                }
                finally { System.Environment.SetEnvironmentVariable("DOTNET_HOST_PATH", originalHost); }
            }
            for (var frame = 0; frame < 30; frame++)
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            File.WriteAllText(reloadMarker, "Restart the editor to check addon loading from saved project settings.");
            GD.Print("GODOT_LAWS_EDITOR_ACCEPTANCE_PASSED");
            GetTree().Quit(0);
        }
        catch (Exception exception)
        {
            GD.PrintErr("GODOT_LAWS_EDITOR_ACCEPTANCE_FAILED: " + exception);
            GetTree().Quit(1);
        }
        finally
        {
            if (corrected is not null && File.ReadAllText(source) != corrected) File.WriteAllText(source, corrected);
        }
    }

    private static bool Exited(int pid)
    {
        try { using var process = Process.GetProcessById(pid); return process.HasExited; }
        catch (ArgumentException) { return true; }
    }
}
#endif
