import hashlib
import importlib.util
import os
from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import patch
import json
import zipfile

SPEC = importlib.util.spec_from_file_location("godot_smoke", Path(__file__).resolve().parents[1] / "godot_smoke.py")
smoke = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(smoke)


class SmokeTests(unittest.TestCase):
    def test_scene_requires_fresh_marker_clean_log_and_clean_exit(self):
        smoke.validate_scene(0, "GODOT_SMOKE_READY:unique:42\n", "unique")
        for code, output in [(0, ""), (0, "GODOT_SMOKE_READY:stale:42\n"),
                             (1, "GODOT_SMOKE_READY:unique:42\n"),
                             (0, "GODOT_SMOKE_READY:unique:42\nERROR: failed script\n")]:
            with self.subTest(code=code, output=output):
                with self.assertRaises(smoke.SmokeError):
                    smoke.validate_scene(code, output, "unique")

    def test_payload_audit_requires_nonempty_game_and_runtime(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            for relative in ["GodotSmoke.x86_64", "GodotSmoke.pck", "data_GodotSmoke_linuxbsd_x86_64/GodotSmoke.dll",
                             "data_GodotSmoke_linuxbsd_x86_64/Game.Core.dll", "data_GodotSmoke_linuxbsd_x86_64/GodotSmoke.runtimeconfig.json",
                             "data_GodotSmoke_linuxbsd_x86_64/GodotSmoke.deps.json", "data_GodotSmoke_linuxbsd_x86_64/System.Private.CoreLib.dll",
                             "data_GodotSmoke_linuxbsd_x86_64/libcoreclr.so", "data_GodotSmoke_linuxbsd_x86_64/libhostfxr.so",
                             "data_GodotSmoke_linuxbsd_x86_64/libhostpolicy.so", "data_GodotSmoke_linuxbsd_x86_64/GodotSharp.dll"]:
                path = root / relative
                path.parent.mkdir(parents=True, exist_ok=True)
                path.write_bytes(b"payload")
            binary = root / "GodotSmoke.x86_64"
            binary.write_bytes(b"\x7fELF\x02\x01" + bytes(12) + (62).to_bytes(2, "little"))
            binary.chmod(0o700)
            (root / "GodotSmoke.pck").write_bytes(b"GDPC" + bytes(16))
            (root / smoke.DATA / "GodotSmoke.runtimeconfig.json").write_text(json.dumps({"runtimeOptions": {"includedFrameworks": [{"name": "Microsoft.NETCore.App"}]}}))
            (root / smoke.DATA / "GodotSmoke.deps.json").write_text(json.dumps({"runtimeTarget": {"name": ".NETCoreApp,Version=v8.0/linux-x64"}}))
            self.assertTrue(smoke.audit_export(root))
            (root / "data_GodotSmoke_linuxbsd_x86_64/GodotSmoke.dll").write_bytes(b"")
            with self.assertRaises(smoke.SmokeError):
                smoke.audit_export(root)

    def test_empty_export_rejected(self):
        with tempfile.TemporaryDirectory() as temporary:
            with self.assertRaises(smoke.SmokeError):
                smoke.audit_export(Path(temporary))

    def test_missing_solution_fails_preflight(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            (root / "project.godot").write_text('[dotnet]\nproject/assembly_name="GodotSmoke"\n')
            (root / "GodotSmoke.csproj").write_text("<Project />")
            with self.assertRaises(smoke.SmokeError):
                smoke.preflight(root)
            (root / "GodotSmoke.sln").write_text("solution")
            smoke.preflight(root)

    def test_template_cache_must_match_manifest_and_archive_member(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            with zipfile.ZipFile(root / "templates.tpz", "w") as archive:
                archive.writestr("templates/linux_release.x86_64", b"official template fixture")
            digest = hashlib.sha512((root / "templates.tpz").read_bytes()).hexdigest()
            (root / "SHA512-SUMS.txt").write_text(digest + "  Godot_v4.6.3-stable_mono_export_templates.tpz\n")
            (root / "linux_release.x86_64").write_bytes(b"official template fixture")
            with patch.object(smoke, "ARCHIVE_SHA512", digest):
                self.assertEqual(root / "linux_release.x86_64", smoke.verify_template(root))
            (root / "linux_release.x86_64").write_bytes(b"different")
            with patch.object(smoke, "ARCHIVE_SHA512", digest), self.assertRaises(smoke.SmokeError):
                smoke.verify_template(root)

    def test_ansi_error_cannot_hide_behind_successful_scene_marker(self):
        with self.assertRaises(smoke.SmokeError):
            smoke.validate_scene(0, "GODOT_SMOKE_READY:fresh:42\n\x1b[31mERROR: script failed\x1b[0m\n", "fresh")

    @unittest.skipUnless(sys.platform == "linux", "Linux process-group recipe")
    def test_finished_parent_does_not_leave_ordinary_child_running(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            child_pid = root / "child.pid"
            program = "import subprocess,sys; p=subprocess.Popen([sys.executable,'-c','import time; time.sleep(30)']); open(sys.argv[1],'w').write(str(p.pid))"
            code, _ = smoke.run_command([sys.executable, "-c", program, str(child_pid)], root, root / "run.log", timeout=2)
            self.assertEqual(0, code)
            status = Path(f"/proc/{int(child_pid.read_text())}/stat")
            self.assertTrue(not status.exists() or ") Z " in status.read_text(), "child remains running")

    @unittest.skipUnless(sys.platform == "linux", "Linux process-group recipe")
    def test_timeout_cleans_up_child_process(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            child_pid = root / "child.pid"
            program = "import subprocess,sys,time; p=subprocess.Popen([sys.executable,'-c','import time; time.sleep(30)']); open(sys.argv[1],'w').write(str(p.pid)); time.sleep(30)"
            with self.assertRaises(smoke.SmokeError):
                smoke.run_command([sys.executable, "-c", program, str(child_pid)], root, root / "run.log", timeout=0.5)
            pid = int(child_pid.read_text())
            status = Path(f"/proc/{pid}/stat")
            self.assertTrue(not status.exists() or ") Z " in status.read_text(), "child remains running")


if __name__ == "__main__":
    unittest.main()
