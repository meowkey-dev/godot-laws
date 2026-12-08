#!/usr/bin/env python3
"""Exercise an extracted release without references to the source checkout."""
import argparse
import hashlib
import json
from pathlib import Path
import subprocess
import tempfile

HEALTH = '''namespace Tutorial;
public static class Health
{
    public static int Damage(int hp, int damage) => hp - Math.Min(hp, damage);
}
'''
LAW = '''using GodotLaws.Core;
using Tutorial;
public static class HealthLaws
{
    [Law("damage removes HP and stops at zero")]
    public static bool DamageMatchesRule([IntRange(0, 5)] int hp, [IntRange(0, 5)] int damage)
        => Health.Damage(hp, damage) == Math.Max(0, hp - damage);
}
'''

def run(argv, cwd, expected=0, report=False):
    result = subprocess.run([str(x) for x in argv], cwd=cwd, capture_output=True,
                            text=True, timeout=180)
    if result.returncode != expected:
        raise AssertionError(f"{argv}: expected {expected}, got {result.returncode}\n{result.stdout}\n{result.stderr}")
    return json.loads(result.stdout) if report else result.stdout


def make_game(path):
    path.mkdir()
    (path / 'project.godot').write_text('config_version=5\n[application]\nconfig/name="ReleaseSmoke"\n[dotnet]\nproject/assembly_name="ReleaseSmoke"\n')
    (path / 'ReleaseSmoke.csproj').write_text('''<Project Sdk="Godot.NET.Sdk/4.6.3">
<PropertyGroup><TargetFramework>net8.0</TargetFramework><EnableDynamicLoading>true</EnableDynamicLoading><Nullable>enable</Nullable><ImplicitUsings>enable</ImplicitUsings></PropertyGroup>
</Project>''')


def fingerprint(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--tool', type=Path, required=True)
    args = parser.parse_args()
    cli = args.tool.resolve() / 'GodotLaws.Cli.dll'
    if not cli.is_file():
        parser.error('Tool directory must contain GodotLaws.Cli.dll')
    with tempfile.TemporaryDirectory(prefix='godot-laws-release-') as tmp:
        root = Path(tmp)
        game = root / 'neutral'
        make_game(game)
        run(['dotnet', cli, 'init', '--project-dir', game], root)
        installed = game / '.godot-laws/tool/GodotLaws.Cli.dll'
        def verify(expected=0, *extra):
            return run(['dotnet', installed, 'verify', '--format', 'json', *extra], game, expected, True)
        empty = verify(2, '--require-full-suite')
        assert any(d['code'] == 'EmptySuite' for d in empty['diagnostics']), empty
        print('neutral: EmptySuite rejected', flush=True)
        source = game / 'Game.Core/Health.cs'
        source.write_text(HEALTH)
        (game / 'Game.Laws/HealthLaws.cs').write_text(LAW)
        run(['dotnet', 'build', 'ReleaseSmoke.csproj', '-c', 'Debug', '--nologo'], game)
        inspection = run(['dotnet', installed, 'inspect', '--format', 'json'], game, report=True)
        assert inspection['status'] == 'ready' and inspection['lawsExecuted'] is False
        good = verify(0, '--require-full-suite')
        assert good['coverage']['fullSuiteExhausted'] and good['coverage']['checkedCases'] == 36
        source.write_text(HEALTH.replace('hp - Math.Min(hp, damage)', 'hp + damage'))
        bad = verify(1, '--require-full-suite')
        token = bad['laws'][0]['counterexample']['stableCaseId']
        assert bad['coverageFingerprint'] == good['coverageFingerprint']
        verify(1, '--case', token)
        source.write_text(HEALTH)
        repaired = verify(0, '--case', token)
        assert repaired['scope']['kind'] == 'case' and repaired['coverage']['checkedCases'] == 1
        assert not repaired['coverage']['fullSuiteExhausted']
        verify(2, '--case', token, '--require-full-suite')
        final = verify(0, '--require-full-suite')
        assert final['coverage']['fullSuiteExhausted'] and final['coverage']['checkedCases'] == 36
        print('tutorial: 36 cases, failing/repaired replay, focused gate rejection', flush=True)
        human = [game / p for p in ('ReleaseSmoke.csproj', 'AGENTS.md', 'GODOT_LAWS.md', 'godot-laws.json', 'Game.Core/Health.cs', 'Game.Laws/HealthLaws.cs')]
        before = {p: fingerprint(p) for p in human}
        (game / 'Game.Tests/Game.Tests.csproj').unlink()
        run(['dotnet', cli, 'update', '--project-dir', game], root)
        assert all(fingerprint(p) == digest for p, digest in before.items())
        assert not (game / 'Game.Tests/Game.Tests.csproj').exists()
        # Simulate a fresh game clone with its manifest but ignored tool binaries.
        import shutil
        shutil.rmtree(game / '.godot-laws/tool')
        run(['dotnet', cli, 'update', '--project-dir', game], root)
        restored = verify(0, '--require-full-suite')
        assert restored['coverage']['fullSuiteExhausted']
        managed = game / 'addons/godot_laws/plugin.cfg'
        managed.write_text(managed.read_text() + '\n; user modification\n')
        edited = managed.read_bytes()
        run(['dotnet', cli, 'update', '--project-dir', game], root, expected=2)
        assert managed.read_bytes() == edited
        assert all(fingerprint(p) == digest for p, digest in before.items())
        print('update: human files/deletion preserved, missing tool restored, conflict rejected', flush=True)
        combat = root / 'combat'
        make_game(combat)
        run(['dotnet', cli, 'init', '--project-dir', combat, '--template', 'combat'], root)
        demo = run(['dotnet', combat / '.godot-laws/tool/GodotLaws.Cli.dll', 'verify', '--require-full-suite', '--format', 'json'], combat, report=True)
        assert demo['coverage']['fullSuiteExhausted'] and demo['coverage']['checkedCases'] == 472
        print('combat: 472 cases; release smoke passed (headless only)', flush=True)

if __name__ == '__main__':
    main()
