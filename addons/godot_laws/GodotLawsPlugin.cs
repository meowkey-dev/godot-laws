#if TOOLS
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using GodotLaws.Core;

namespace GodotLaws.Editor;

[Tool]
public partial class GodotLawsPlugin : EditorPlugin
{
    private EditorDock? _dock;
    private Label? _status;
    private Button? _run;
    private Button? _cancel;
    private LineEdit? _filter;
    private ItemList? _laws;
    private RichTextLabel? _details;
    private Button? _openSource;
    private Button? _copyReproduction;
    private EditorReportState _state = new();
    private CliRunner? _runner;
    private CancellationTokenSource? _runCancellation;
    private readonly List<LawResult> _visible = [];
    private LawResult? _selected;
    private int _generation;
    private bool _disposed;

    public override void _EnterTree()
    {
        _disposed = false;
        _state = new EditorReportState();
        _dock = new EditorDock
        {
            Name = "GodotLawsDock",
            Title = "Godot Laws",
            LayoutKey = "GodotLawsDock",
            DefaultSlot = EditorDock.DockSlot.RightUl
        };
        var content = new VBoxContainer { Name = "GodotLawsContent" };
        _dock.AddChild(content);
        var controls = new HBoxContainer();
        content.AddChild(controls);
        _run = new Button { Name = "Run", Text = "Run Laws" };
        _run.Pressed += OnRun;
        controls.AddChild(_run);
        _cancel = new Button { Name = "Cancel", Text = "Cancel", Disabled = true };
        _cancel.Pressed += OnCancel;
        controls.AddChild(_cancel);
        var initialize = new Button { Name = "Initialize", Text = "Initialize" };
        initialize.Pressed += OnInitialize;
        controls.AddChild(initialize);
        _status = new Label { Name = "Status", Text = _state.Status, AutowrapMode = TextServer.AutowrapMode.WordSmart };
        content.AddChild(_status);
        _filter = new LineEdit { Name = "Filter", PlaceholderText = "Filter laws" };
        _filter.TextChanged += _ => RefreshLaws();
        content.AddChild(_filter);
        _laws = new ItemList { Name = "Laws", SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        _laws.ItemSelected += OnLawSelected;
        content.AddChild(_laws);
        _details = new RichTextLabel { Name = "Details", FitContent = false,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        content.AddChild(_details);
        var actions = new HBoxContainer();
        content.AddChild(actions);
        _openSource = new Button { Name = "OpenSource", Text = "Open Source", Disabled = true };
        _openSource.Pressed += OnOpenSource;
        actions.AddChild(_openSource);
        _copyReproduction = new Button { Name = "CopyReproduction", Text = "Copy Reproduction", Disabled = true };
        _copyReproduction.Pressed += OnCopyReproduction;
        actions.AddChild(_copyReproduction);
        AddDock(_dock);
        _dock.CallDeferred(EditorDock.MethodName.MakeVisible);
    }

    public override void _ExitTree()
    {
        _disposed = true;
        _generation++;
        _runCancellation?.Cancel();
        _runner?.Stop();
        _runner = null;
        _runCancellation?.Dispose();
        _runCancellation = null;
        if (_dock is not null)
        {
            RemoveDock(_dock);
            _dock.QueueFree();
            _dock = null;
        }
    }

    private async void OnRun() => await RunCommandAsync(false);
    private async void OnInitialize() => await RunCommandAsync(true);

    private async Task RunCommandAsync(bool initialize)
    {
        if (_disposed || _runner is not null) return;
        var generation = ++_generation;
        _runCancellation = new CancellationTokenSource();
        _runner = new CliRunner();
        _state.Begin();
        _status!.Text = initialize ? "Initializing…" : _state.Status;
        _run!.Disabled = true;
        _cancel!.Disabled = false;
        ClearResult();
        try
        {
            var projectRoot = ProjectSettings.GlobalizePath("res://");
            var cli = Path.Combine(projectRoot, ".godot-laws", "tool", "GodotLaws.Cli.dll");
            if (!File.Exists(cli)) throw new FileNotFoundException("Installed Godot Laws CLI was not found.", cli);
            var arguments = initialize
                ? new[] { cli, "init" }
                : new[] { cli, "verify", "--format", "json" };
            var dotnet = System.Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet";
            var result = await _runner.RunAsync(dotnet, arguments, projectRoot, _runCancellation.Token);
            if (_disposed || generation != _generation) return;
            if (initialize)
            {
                if (result.ExitCode != 0)
                    _state.InfrastructureError("Initialization failed: " + ShortMessage(result.StandardError));
                else
                    _state.Initialized();
            }
            else _state.Complete(result.StandardOutput, result.ExitCode);
        }
        catch (OperationCanceledException)
        {
            if (_disposed || generation != _generation) return;
            _state.Cancel();
        }
        catch (Exception ex)
        {
            if (_disposed || generation != _generation) return;
            _state.InfrastructureError(ShortMessage(ex.Message));
        }
        finally
        {
            if (!_disposed && generation == _generation)
            {
                _runner = null;
                _runCancellation?.Dispose();
                _runCancellation = null;
                _run!.Disabled = false;
                _cancel!.Disabled = true;
                _status!.Text = _state.Status;
                RefreshLaws();
            }
        }
    }

    private void OnCancel()
    {
        if (_runner is null) return;
        _runCancellation?.Cancel();
        _runner.Stop();
        _state.Cancel();
        _status!.Text = _state.Status;
        ClearResult();
    }

    private void RefreshLaws()
    {
        if (_laws is null) return;
        _visible.Clear();
        _laws.Clear();
        foreach (var law in _state.VisibleLaws(_filter?.Text ?? ""))
        {
            _visible.Add(law);
            _laws.AddItem($"{law.Outcome}: {law.DisplayName} ({law.Coverage.CheckedCases}/" +
                $"{law.Coverage.RequiredCases?.ToString() ?? "?"})");
        }
        _selected = null;
        UpdateDetails();
    }

    private void OnLawSelected(long index)
    {
        _selected = index >= 0 && index < _visible.Count ? _visible[(int)index] : null;
        UpdateDetails();
    }

    private void UpdateDetails()
    {
        if (_details is not null) _details.Text = _selected is null ? _state.SummaryDetails() : _state.Details(_selected);
        if (_openSource is not null) _openSource.Disabled = _selected?.Source is null;
        if (_copyReproduction is not null)
            _copyReproduction.Disabled = _selected?.Counterexample?.ReproductionCommand is null;
    }

    private void ClearResult()
    {
        _selected = null;
        _visible.Clear();
        _laws?.Clear();
        UpdateDetails();
    }

    private void OnOpenSource()
    {
        if (_selected?.Source is not { } location) return;
        var root = Path.GetFullPath(ProjectSettings.GlobalizePath("res://"));
        var path = Path.GetFullPath(Path.IsPathRooted(location.File)
            ? location.File : Path.Combine(root, location.File));
        if (!path.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar,
                StringComparison.Ordinal) || !File.Exists(path))
        {
            _status!.Text = "Source file is unavailable: " + location.File;
            return;
        }
        var resourcePath = "res://" + Path.GetRelativePath(root, path).Replace('\\', '/');
        var script = GD.Load<Script>(resourcePath);
        if (script is null) _status!.Text = "Source file is unavailable: " + location.File;
        else EditorInterface.Singleton.EditScript(script, Math.Max(0, location.Line - 1),
            Math.Max(0, (location.Column ?? 1) - 1));
    }

    private void OnCopyReproduction()
    {
        if (_selected?.Counterexample?.ReproductionCommand is { } command)
            DisplayServer.ClipboardSet(command);
    }

    private static string ShortMessage(string message) => message.Length <= 1024 ? message : message[..1024] + "…";
}
#endif
