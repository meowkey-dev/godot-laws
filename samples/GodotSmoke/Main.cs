using Godot;
using Smoke.Core;

public partial class Main : Node
{
    public override void _Ready()
    {
        string? token = System.Environment.GetEnvironmentVariable("GODOT_SMOKE_TOKEN");
        if (string.IsNullOrWhiteSpace(token) || Battery.Initial != 42)
        {
            GD.PushError("Smoke fixture requires fresh token and battery 42.");
            GetTree().Quit(1);
            return;
        }
        GD.Print($"GODOT_SMOKE_READY:{token}:{Battery.Initial}");
        GetTree().Quit();
    }
}
