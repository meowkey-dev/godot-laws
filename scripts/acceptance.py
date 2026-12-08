#!/usr/bin/env python3
"""Portable CLI acceptance: mutate only a temporary combat implementation."""
import json
import pathlib
import shutil
import subprocess
import tempfile
import time
import xml.etree.ElementTree as ET

ROOT = pathlib.Path(__file__).resolve().parents[1]
CLI = ROOT / "src/GodotLaws.Cli/bin/Release/net8.0/GodotLaws.Cli.dll"


def main():
    subprocess.run(["dotnet", "build", str(ROOT / "GodotLaws.sln"), "-c", "Release", "--nologo"], check=True)
    with tempfile.TemporaryDirectory(prefix="godot-laws-acceptance-") as temporary:
        game = pathlib.Path(temporary) / "Combat"
        shutil.copytree(ROOT / "samples/Combat", game, ignore=shutil.ignore_patterns("bin", "obj", ".godot"))
        project = game / "Game.Laws/Game.Laws.csproj"
        tree = ET.parse(project)
        for reference in tree.findall(".//ProjectReference"):
            if "GodotLaws.Core" in reference.attrib["Include"]:
                reference.set("Include", str(ROOT / "src/GodotLaws.Core/GodotLaws.Core.csproj"))
        tree.write(project, encoding="unicode")
        reports = {}

        def verify(label, expected, *arguments):
            start = time.monotonic()
            process = subprocess.run(["dotnet", str(CLI), "verify", "--format", "json", *arguments],
                                     cwd=game, capture_output=True, text=True, timeout=150)
            try:
                report = json.loads(process.stdout)
            except ValueError:
                raise AssertionError(f"{label}: invalid JSON stdout: {process.stdout}\n{process.stderr}")
            assert process.returncode == expected, (label, process.returncode, report, process.stderr)
            reports[label] = report
            print(f"{label}: {report['outcome']}; {report['coverage']['checkedCases']} cases; {time.monotonic() - start:.2f}s", flush=True)
            return report

        fixed = verify("initial-full-suite", 0, "--require-full-suite")
        assert fixed["coverage"]["fullSuiteExhausted"] and fixed["coverage"]["checkedCases"] == 472
        source = game / "Game.Core/CombatRules.cs"
        corrected = source.read_text()
        guard = "CombatAction.PlayerAttack when state.PlayerHp > 0 && state.EnemyHp > 0"
        assert corrected.count(guard) == 1
        source.write_text(corrected.replace(guard, "CombatAction.PlayerAttack when state.EnemyHp > 0"))
        broken = verify("bug-full-suite", 1, "--require-full-suite")
        trace = next(law for law in broken["laws"] if law["declaredTraceDepth"] is not None)
        assert trace["outcome"] == "failed"
        assert trace["counterexample"]["address"]["actionIndices"] == [0, 1]
        assert len(trace["counterexample"]["actions"]) == 2
        token = trace["counterexample"]["stableCaseId"]
        assert fixed["coverageFingerprint"] == broken["coverageFingerprint"]
        verify("bug-replay", 1, "--case", token)
        source.write_text(corrected)
        replay = verify("fixed-replay", 0, "--case", token)
        assert replay["scope"]["kind"] == "case" and not replay["coverage"]["fullSuiteExhausted"]
        assert replay["coverage"]["checkedCases"] == 1
        assert replay["coverageFingerprint"] == broken["coverageFingerprint"]
        assert replay["gameDependencies"] != broken["gameDependencies"]
        verify("focused-ci-rejected", 2, "--case", token, "--require-full-suite")
        final = verify("fixed-full-suite", 0, "--require-full-suite")
        assert final["coverage"]["fullSuiteExhausted"] and final["coverage"]["checkedCases"] == 472
        laws = game / "Game.Laws/CombatLaws.cs"
        laws.write_text(laws.read_text() + "\n// Intentional protected-input change for stale-case acceptance.\n")
        stale = verify("stale-replay", 2, "--case", token)
        assert any(item["code"] == "StaleCase" for item in stale["diagnostics"])
        output = ROOT / "TestResults/acceptance"
        output.mkdir(parents=True, exist_ok=True)
        for label, report in reports.items():
            (output / f"{label}.json").write_text(json.dumps(report, indent=2))
        print(f"Acceptance reports: {output}")


if __name__ == "__main__":
    main()
