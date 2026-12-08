#!/usr/bin/env python3
"""Optional worked Linux/Godot 4.6.3 C# recipe, separate from law verification."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import signal
import subprocess
import sys
import tempfile
import time
import uuid
import zipfile

ROOT = Path(__file__).resolve().parents[1]
VERSION = "4.6.3"
ARCHIVE_NAME = "Godot_v4.6.3-stable_mono_export_templates.tpz"
# Official release SHA512-SUMS; deliberately pinned to this worked fixture version.
ARCHIVE_SHA512 = "6756c4c45cc711652fab0f5fbb75459f372f1f4b6cca6bb48e8953c25369418845c8cc39fcda0756effd69d0ecaf50e5653ebb9233b8e33f3bde5d8a81635168"
MAX_LOG_BYTES = 8 * 1024 * 1024
DATA = "data_GodotSmoke_linuxbsd_x86_64"
REQUIRED = ["GodotSmoke.x86_64", "GodotSmoke.pck"] + [f"{DATA}/{name}" for name in (
    "GodotSmoke.dll", "Game.Core.dll", "GodotSmoke.runtimeconfig.json", "GodotSmoke.deps.json",
    "GodotSharp.dll", "System.Private.CoreLib.dll", "libcoreclr.so", "libhostfxr.so", "libhostpolicy.so")]


class SmokeError(RuntimeError):
    pass


def clean_log(output):
    output = re.sub(r"\x1b\[[0-?]*[ -/]*[@-~]", "", output)
    return not re.search(r"(?im)(?:^|\s)(?:ERROR:|SCRIPT ERROR:|Unhandled exception|Build FAILED\.)", output)


def validate_scene(returncode, output, token):
    marker = f"GODOT_SMOKE_READY:{token}:42"
    if not token or returncode != 0 or output.splitlines().count(marker) != 1 or not clean_log(output):
        raise SmokeError("Scene acceptance requires one fresh _Ready marker, exit 0, and no logged errors.")


def audit_export(directory):
    directory = Path(directory)
    sizes = {}
    for relative in REQUIRED:
        path = directory / relative
        if path.is_symlink() or not path.is_file() or path.stat().st_size <= 0:
            raise SmokeError(f"Missing/empty/nonregular export payload: {relative}")
        sizes[relative] = path.stat().st_size
    executable = directory / "GodotSmoke.x86_64"
    with executable.open("rb") as stream:
        header = stream.read(20)
    if header[:6] != b"\x7fELF\x02\x01" or int.from_bytes(header[18:20], "little") != 62 or not os.access(executable, os.X_OK):
        raise SmokeError("Expected executable Linux x86_64 ELF template.")
    with (directory / "GodotSmoke.pck").open("rb") as stream:
        if stream.read(4) != b"GDPC":
            raise SmokeError("Expected separate Godot PCK resource pack.")
    runtime = json.loads((directory / DATA / "GodotSmoke.runtimeconfig.json").read_text())
    frameworks = runtime.get("runtimeOptions", {}).get("includedFrameworks", [])
    if not any(item.get("name") == "Microsoft.NETCore.App" for item in frameworks):
        raise SmokeError("Runtime configuration does not identify a self-contained .NET runtime.")
    dependencies = json.loads((directory / DATA / "GodotSmoke.deps.json").read_text())
    if not dependencies.get("runtimeTarget", {}).get("name", "").endswith("/linux-x64"):
        raise SmokeError("Dependency manifest is not for linux-x64.")
    return sizes


def preflight(project):
    project = Path(project)
    for name in ("project.godot", "GodotSmoke.csproj", "GodotSmoke.sln"):
        if not (project / name).is_file() or (project / name).stat().st_size == 0:
            raise SmokeError(f"Missing required root file: {name}")
    if 'project/assembly_name="GodotSmoke"' not in (project / "project.godot").read_text():
        raise SmokeError("Root project must explicitly select GodotSmoke assembly.")


def digest(stream, algorithm):
    return hashlib.file_digest(stream, algorithm).hexdigest()


def verify_template(cache):
    cache = Path(cache)
    matches = [line.split()[0] for line in (cache / "SHA512-SUMS.txt").read_text().splitlines()
               if len(line.split()) == 2 and line.split()[1].lstrip("*") == ARCHIVE_NAME]
    if matches != [ARCHIVE_SHA512]:
        raise SmokeError("Cached manifest does not match the pinned official template checksum.")
    with (cache / "templates.tpz").open("rb") as stream:
        if digest(stream, "sha512") != ARCHIVE_SHA512:
            raise SmokeError("Template archive checksum mismatch.")
    template = cache / "linux_release.x86_64"
    with zipfile.ZipFile(cache / "templates.tpz") as archive:
        with archive.open("templates/linux_release.x86_64") as member, template.open("rb") as stream:
            if digest(member, "sha256") != digest(stream, "sha256"):
                raise SmokeError("Cached Linux template differs from its verified archive member.")
    return template.resolve()


def run_command(arguments, cwd, log, timeout=120, environment=None):
    """One private process group per stage; no shells, piped-output deadlocks, or lingering children."""
    log = Path(log)
    started = time.monotonic()
    env = os.environ.copy()
    env.update({"MSBUILDDISABLENODEREUSE": "1", "DOTNET_CLI_TELEMETRY_OPTOUT": "1"})
    env.update(environment or {})
    with log.open("xb") as output:
        process = subprocess.Popen([str(arg) for arg in arguments], cwd=cwd, env=env,
                                   stdin=subprocess.DEVNULL, stdout=output, stderr=subprocess.STDOUT,
                                   start_new_session=True)
        try:
            while process.poll() is None:
                if time.monotonic() - started > timeout:
                    raise SmokeError(f"Command timed out after {timeout}s: {arguments[0]}")
                if log.stat().st_size > MAX_LOG_BYTES:
                    raise SmokeError("Command output exceeded the 8 MiB log budget.")
                time.sleep(0.03)
            code = process.returncode
        finally:
            # Also reap ordinary descendants when the command itself has already exited.
            try:
                os.killpg(process.pid, signal.SIGTERM)
                time.sleep(0.1)
                os.killpg(process.pid, signal.SIGKILL)
            except ProcessLookupError:
                pass
            process.wait(timeout=5)
    if log.stat().st_size > MAX_LOG_BYTES:
        raise SmokeError("Command output exceeded the 8 MiB log budget.")
    return code, log.read_text(errors="replace")


def require_success(result, stage):
    code, output = result
    if code != 0 or not clean_log(output):
        raise SmokeError(f"{stage} failed: exit {code} or logged error; inspect its retained log.")


def run_recipe(args):
    if sys.platform != "linux":
        raise SmokeError("This recipe accepts Linux only; it makes no Windows/macOS claims.")
    output = Path(args.output_dir).resolve()
    output.mkdir(parents=True, exist_ok=False)
    results = {"kind": "godotCSharpSmoke", "platform": "linux-x64", "verificationOutcome": "not applicable",
               "stages": {}, "status": "running"}
    summary = output / "summary.json"
    try:
        template = verify_template(args.template_cache)
        results["template"] = {"version": VERSION, "archiveSha512": ARCHIVE_SHA512, "path": str(template)}
        require_success(run_command([args.godot, "--version"], ROOT, output / "version.log", 15), "Godot version")
        version = (output / "version.log").read_text().strip()
        if not version.startswith(VERSION + ".") or ".mono" not in version:
            raise SmokeError("Expected Godot 4.6.3 .NET for this pinned template recipe.")
        results["godotVersion"] = version
        with tempfile.TemporaryDirectory(prefix="godot-csharp-smoke-", dir="/tmp") as temporary:
            project = Path(temporary) / "project"
            shutil.copytree(ROOT / "samples/GodotSmoke", project,
                            ignore=shutil.ignore_patterns("bin", "obj", ".godot", "*.sln"))
            private_environment = {"XDG_DATA_HOME": str(Path(temporary) / "data"),
                                   "XDG_CACHE_HOME": str(Path(temporary) / "cache"),
                                   "XDG_CONFIG_HOME": str(Path(temporary) / "config")}
            def stage(name, command, timeout=120, env=None):
                return run_command(command, project, output / (name + ".log"), timeout, private_environment | (env or {}))
            require_success(stage("solution-create", ["dotnet", "new", "sln", "--name", "GodotSmoke"]), "solution creation")
            require_success(stage("solution-add", ["dotnet", "sln", "GodotSmoke.sln", "add", "GodotSmoke.csproj", "Game.Core/Game.Core.csproj"]), "solution population")
            preflight(project)
            require_success(stage("core-good", ["dotnet", "test", "Game.Tests/Game.Tests.csproj", "-c", "Release", "--disable-build-servers"]), "Core tests")
            require_success(stage("debug-build", ["dotnet", "build", "GodotSmoke.csproj", "-c", "Debug", "--disable-build-servers"]), "Debug build with restore")
            token = uuid.uuid4().hex
            result = stage("scene-good", [args.godot, "--headless", "--path", str(project), "--quit-after", "120"], 30, {"GODOT_SMOKE_TOKEN": token})
            validate_scene(*result, token)
            results["stages"]["scene"] = {"accepted": True, "token": token, "exit": result[0]}
            setting = project / "project.godot"
            original = setting.read_text()
            setting.write_text(original.replace('project/assembly_name="GodotSmoke"\n', ""))
            require_success(stage("core-missing-assembly", ["dotnet", "test", "Game.Tests/Game.Tests.csproj", "-c", "Release", "--disable-build-servers"]), "unchanged Core tests")
            bad_token = uuid.uuid4().hex
            bad = stage("scene-missing-assembly", [args.godot, "--headless", "--path", str(project), "--quit-after", "120"], 30, {"GODOT_SMOKE_TOKEN": bad_token})
            try:
                validate_scene(*bad, bad_token)
            except SmokeError:
                results["stages"]["missingAssembly"] = {"rejected": True, "exit": bad[0], "markerPresent": f"GODOT_SMOKE_READY:{bad_token}:42" in bad[1], "loggedErrors": not clean_log(bad[1]), "unchangedCoreTests": "passed"}
            else:
                raise SmokeError("Missing-assembly negative unexpectedly passed scene acceptance.")
            setting.write_text(original)
            solution = project / "GodotSmoke.sln"
            solution.rename(project / "GodotSmoke.sln.saved")
            try:
                preflight(project)
            except SmokeError as error:
                results["stages"]["missingSolution"] = {"rejectedBeforeExport": True, "reason": str(error)}
            else:
                raise SmokeError("Missing solution was not rejected.")
            (project / "GodotSmoke.sln.saved").rename(solution)
            preflight(project)
            # Always restore for the requested configuration: do not reuse Debug assets with --no-restore.
            require_success(stage("exportrelease-build", ["dotnet", "build", "GodotSmoke.csproj", "-c", "ExportRelease", "--disable-build-servers"]), "ExportRelease build with restore")
            escaped_template = str(template).replace("\\", "\\\\").replace('"', '\\"')
            (project / "export_presets.cfg").write_text(f'''[preset.0]
name="Linux"
platform="Linux"
runnable=true
export_filter="all_resources"
include_filter=""
exclude_filter="Game.Core/*,Game.Tests/*"
export_path=""
script_export_mode=2
[preset.0.options]
custom_template/release="{escaped_template}"
binary_format/architecture="x86_64"
binary_format/embed_pck=false
dotnet/include_scripts_content=false
dotnet/include_debug_symbols=false
''')
            # Exercise the real exporter independently of preflight: exit zero alone can hide missing C# payload.
            solution.rename(project / "GodotSmoke.sln.saved")
            missing_solution_output = output / "missing-solution-export"
            missing_solution_output.mkdir()
            try:
                negative = stage("export-missing-solution", [args.godot, "--headless", "--path", str(project), "--export-release", "Linux", str(missing_solution_output / "GodotSmoke.x86_64")], 180)
                audit_error = None
                try:
                    audit_export(missing_solution_output)
                except (SmokeError, ValueError, OSError) as error:
                    audit_error = str(error)
                rejected = negative[0] != 0 or not clean_log(negative[1]) or audit_error is not None
                results["stages"]["missingSolution"].update({"exporterExit": negative[0], "loggedErrors": not clean_log(negative[1]), "auditError": audit_error, "realExportRejected": rejected})
                if not rejected:
                    raise SmokeError("Real export without a root solution unexpectedly passed every acceptance check.")
            finally:
                (project / "GodotSmoke.sln.saved").rename(solution)
            exported = output / "export"
            exported.mkdir()
            result = stage("export", [args.godot, "--headless", "--path", str(project), "--export-release", "Linux", str(exported / "GodotSmoke.x86_64")], 180)
            require_success(result, "Linux export")
            sizes = audit_export(exported)
            results["stages"]["export"] = {"accepted": True, "exit": result[0], "files": sizes, "configuration": "ExportRelease", "restore": "normal"}
            native_token = uuid.uuid4().hex
            native = run_command([exported / "GodotSmoke.x86_64", "--headless", "--quit-after", "120"], exported, output / "export-scene.log", 30, private_environment | {"GODOT_SMOKE_TOKEN": native_token})
            validate_scene(*native, native_token)
            results["stages"]["nativeExportScene"] = {"accepted": True, "exit": native[0], "token": native_token}
            # Remove game and runtime payload independently; restore exact files before the next check.
            results["stages"]["missingPayload"] = {}
            for name in ("GodotSmoke.dll", "libcoreclr.so"):
                payload = exported / DATA / name
                saved = exported / DATA / (name + ".audit-backup")
                with payload.open("rb") as stream:
                    original_hash = digest(stream, "sha256")
                payload.rename(saved)
                try:
                    try:
                        audit_export(exported)
                    except SmokeError as error:
                        results["stages"]["missingPayload"][name] = {"rejected": True, "reason": str(error)}
                    else:
                        raise SmokeError("Missing payload negative unexpectedly passed.")
                finally:
                    saved.rename(payload)
                with payload.open("rb") as stream:
                    if digest(stream, "sha256") != original_hash:
                        raise SmokeError("Payload restoration changed file bytes.")
            audit_export(exported)
            results["status"] = "accepted"
    except Exception as error:
        results["status"] = "failed"
        results["error"] = str(error)
        raise
    finally:
        summary.write_text(json.dumps(results, indent=2) + "\n")
    return results


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    sub = parser.add_subparsers(dest="command", required=True)
    run = sub.add_parser("run")
    run.add_argument("--template-cache", required=True)
    run.add_argument("--output-dir", required=True)
    run.add_argument("--godot", default="godot-mono")
    audit = sub.add_parser("audit")
    audit.add_argument("--directory", required=True)
    args = parser.parse_args()
    try:
        value = run_recipe(args) if args.command == "run" else audit_export(Path(args.directory))
        print(json.dumps(value, indent=2))
        return 0
    except (SmokeError, OSError, ValueError, zipfile.BadZipFile, KeyError) as error:
        print(f"Godot smoke failed: {error}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
