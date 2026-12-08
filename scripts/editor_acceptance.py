#!/usr/bin/env python3
"""Initialize and exercise the actual Godot dock in a fresh local project."""
import argparse
import json
import os
import pathlib
import shutil
import signal
import subprocess
import tempfile

ROOT = pathlib.Path(__file__).resolve().parents[1]


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--godot", default="godot-mono")
    parser.add_argument("--graphical", action="store_true")
    parser.add_argument("--rendering-method")
    parser.add_argument("--rendering-driver")
    args = parser.parse_args()
    subprocess.run(["dotnet", "build", str(ROOT / "src/GodotLaws.Cli"), "-c", "Release"], check=True)
    cli = ROOT / "src/GodotLaws.Cli/bin/Release/net8.0/GodotLaws.Cli.dll"
    with tempfile.TemporaryDirectory(prefix="godot-laws-editor-") as temporary:
        game = pathlib.Path(temporary)
        (game / "project.godot").write_text('''config_version=5
[application]
config/name="Godot Laws Acceptance"
config/features=PackedStringArray("4.6", "C#", "GL Compatibility")
[dotnet]
project/assembly_name="Acceptance"
[rendering]
renderer/rendering_method="gl_compatibility"
''')
        (game / "Acceptance.csproj").write_text('''<Project Sdk="Godot.NET.Sdk/4.6.3">
  <PropertyGroup><TargetFramework>net8.0</TargetFramework><EnableDynamicLoading>true</EnableDynamicLoading><Nullable>enable</Nullable><ImplicitUsings>enable</ImplicitUsings></PropertyGroup>
</Project>
''')
        subprocess.run(["dotnet", str(cli), "init", "--project-dir", str(game)], check=True)
        # Exercise idempotency before adding acceptance-only files.
        subprocess.run(["dotnet", str(cli), "init", "--project-dir", str(game)], check=True)
        tool = game / ".godot-laws/tool/GodotLaws.Cli.dll"
        result = subprocess.run(["dotnet", str(tool), "verify", "--require-full-suite", "--format", "json"],
                                cwd=game, capture_output=True, text=True, timeout=150)
        assert result.returncode == 0, result.stdout + result.stderr
        report = json.loads(result.stdout)
        assert report["coverage"]["fullSuiteExhausted"] and report["coverage"]["checkedCases"] == 472
        source = game / "Game.Core/CombatRules.cs"
        corrected = source.read_text()
        guard = "CombatAction.PlayerAttack when state.PlayerHp > 0 && state.EnemyHp > 0"
        assert corrected.count(guard) == 1
        source.write_text(corrected.replace(guard, "CombatAction.PlayerAttack when state.EnemyHp > 0"))
        def verify(expected, *arguments):
            run = subprocess.run(["dotnet", str(tool), "verify", "--format", "json", *arguments],
                                 cwd=game, capture_output=True, text=True, timeout=150)
            assert run.returncode == expected, run.stdout + run.stderr
            return json.loads(run.stdout)
        broken = verify(1, "--require-full-suite")
        trace = next(law for law in broken["laws"] if law["declaredTraceDepth"] is not None)
        case = trace["counterexample"]["stableCaseId"]
        source.write_text(corrected)
        replay = verify(0, "--case", case)
        assert replay["coverageFingerprint"] == broken["coverageFingerprint"] == report["coverageFingerprint"]
        assert replay["scope"]["kind"] == "case" and not replay["coverage"]["fullSuiteExhausted"]
        fixed = verify(0, "--require-full-suite")
        assert fixed["coverage"]["fullSuiteExhausted"] and fixed["coverage"]["checkedCases"] == 472
        artifacts = ROOT / "TestResults/acceptance"
        artifacts.mkdir(parents=True, exist_ok=True)
        for name, value in (("generated-bug", broken), ("generated-replay", replay), ("generated-fixed", fixed)):
            (artifacts / (name + ".json")).write_text(json.dumps(value, indent=2))
        harness = game / "addons/acceptance"
        harness.mkdir(parents=True)
        shutil.copy(ROOT / "tests/GodotLaws.EditorAcceptance/AcceptancePlugin.cs", harness)
        (harness / "plugin.cfg").write_text('[plugin]\nname="Acceptance"\ndescription="Test only"\nauthor="Godot Laws"\nversion="1"\nscript="AcceptancePlugin.cs"\n')
        project = game / "project.godot"
        # Initialization leaves plugin activation explicit; acceptance enables both after compilation.
        text = project.read_text()
        assert "[editor_plugins]" not in text, "Adjust harness to preserve initializer plugin settings"
        project.write_text(text + '\n[editor_plugins]\nenabled=PackedStringArray("res://addons/godot_laws/plugin.cfg", "res://addons/acceptance/plugin.cfg")\n')
        subprocess.run(["dotnet", "build", str(game / "Acceptance.csproj"), "-c", "ExportRelease"], check=True)
        subprocess.run(["dotnet", "build", str(game / "Acceptance.csproj")], check=True)
        command = [args.godot, "--editor", "--path", str(game)]
        for option in ("rendering_method", "rendering_driver"):
            if getattr(args, option):
                command.extend(["--" + option.replace("_", "-"), getattr(args, option)])
        command.extend(["--audio-driver", "Dummy"])
        if not args.graphical:
            command.append("--headless")
        environment = os.environ.copy()
        environment["DOTNET_HOST_PATH"] = shutil.which("dotnet") or "dotnet"
        output = ROOT / "TestResults/acceptance"
        output.mkdir(parents=True, exist_ok=True)
        environment["GODOT_LAWS_ACCEPTANCE_SCREENSHOT"] = str(output / "editor-counterexample.png")
        def run_editor(log_name, marker):
            process = subprocess.Popen(command, stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True,
                                       env=environment, start_new_session=os.name == "posix")
            try:
                stdout, stderr = process.communicate(timeout=180)
            except subprocess.TimeoutExpired:
                if os.name == "posix":
                    os.killpg(process.pid, signal.SIGKILL)
                else:
                    process.kill()
                stdout, stderr = process.communicate()
                (output / log_name).write_text(stdout + stderr)
                raise
            log = stdout + stderr
            (output / log_name).write_text(log)
            print(log)
            assert process.returncode == 0 and marker in log
        run_editor("editor.log", "GODOT_LAWS_EDITOR_ACCEPTANCE_PASSED")
        run_editor("editor-reload.log", "GODOT_LAWS_EDITOR_RELOAD_PASSED")
        print("Fresh project initialization, CLI gate, and Godot dock acceptance passed.")


if __name__ == "__main__":
    main()
