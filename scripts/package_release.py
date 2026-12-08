#!/usr/bin/env python3
"""Build a portable framework-dependent release with an explicit payload allowlist."""
import hashlib
from pathlib import Path
import re
import shutil
import subprocess
import tempfile
import zipfile

ROOT = Path(__file__).resolve().parents[1]

def main():
    version = (ROOT / 'VERSION').read_text().strip()
    if not re.fullmatch(r'\d+\.\d+\.\d+(?:-[a-zA-Z0-9.-]+)?', version):
        raise ValueError('Invalid VERSION')
    props = (ROOT / 'Directory.Build.props').read_text()
    protocol = (ROOT / 'src/GodotLaws.Core/WorkerProtocol.cs').read_text()
    assert f'<Version>{version}</Version>' in props, 'Assembly version disagrees with VERSION'
    assert f'ToolVersion = "{version}"' in protocol, 'Report version disagrees with VERSION'
    assert f'version="{version}"' in (ROOT / 'addons/godot_laws/plugin.cfg').read_text(), 'Addon version disagrees with VERSION'
    out = ROOT / 'dist'
    out.mkdir(exist_ok=True)
    archive = out / f'godot-laws-{version}.zip'
    with tempfile.TemporaryDirectory(prefix='godot-laws-package-') as tmp:
        staging = Path(tmp) / 'payload'
        published = Path(tmp) / 'published'
        staging.mkdir()
        # Build a fresh source copy so incremental outputs cannot retain PDB paths
        # or metadata from a previous developer build.
        source = Path(tmp) / 'source'
        source.mkdir()
        ignore = shutil.ignore_patterns('bin', 'obj', '__pycache__', '.godot', '.git')
        for directory in ('src', 'addons', 'samples/Combat'):
            shutil.copytree(ROOT / directory, source / directory, ignore=ignore)
        for name in ('Directory.Build.props', 'global.json'):
            shutil.copy2(ROOT / name, source / name)
        subprocess.run(['dotnet', 'publish', str(source / 'src/GodotLaws.Cli'), '-c', 'Release',
                        '-p:UseAppHost=false', '-p:DebugType=None', '-p:DebugSymbols=false',
                        '-p:ContinuousIntegrationBuild=true', f'-p:PathMap={source}=/_/godot-laws', '-o', str(published)], check=True, cwd=source)
        for name in ['GodotLaws.Cli.dll', 'GodotLaws.Core.dll', 'GodotLaws.Cli.deps.json', 'GodotLaws.Cli.runtimeconfig.json']:
            shutil.copy2(published / name, staging / name)
        shutil.copytree(published / 'Templates', staging / 'Templates')
        for name in ['README.md', 'LICENSE', 'VERSION', 'RELEASE-NOTES.md']:
            shutil.copy2(ROOT / name, staging / name)
        # Source-only documentation links remain available from the public repository.
        readme = staging / 'README.md'
        text = readme.read_text()
        text = re.sub(r'\]\((?!https?://)([^)#]+)(#[^)]*)?\)',
                      lambda m: '](' + ('docs/how-to.md' if m[1] == 'docs/how-to.md' else
                      'skills/godot-laws/SKILL.md' if m[1] == 'skills/godot-laws/SKILL.md' else
                      'LICENSE' if m[1] == 'LICENSE' else
                      f'https://github.com/meowkey-dev/godot-laws/blob/v{version}/{m[1]}') + (m[2] or '') + ')', text)
        readme.write_text(text)
        (staging / 'docs').mkdir()
        shutil.copy2(ROOT / 'docs/how-to.md', staging / 'docs/how-to.md')
        shutil.copytree(ROOT / 'skills', staging / 'skills')
        (staging / 'scripts').mkdir()
        shutil.copy2(ROOT / 'scripts/release_smoke.py', staging / 'scripts/release_smoke.py')
        with zipfile.ZipFile(archive, 'w', zipfile.ZIP_DEFLATED) as output:
            for path in sorted(staging.rglob('*')):
                if path.is_file():
                    info = zipfile.ZipInfo(path.relative_to(staging).as_posix(), (2026, 1, 1, 0, 0, 0))
                    info.compress_type = zipfile.ZIP_DEFLATED
                    info.external_attr = 0o100644 << 16
                    output.writestr(info, path.read_bytes())
    digest = hashlib.sha256(archive.read_bytes()).hexdigest()
    (out / 'SHA256SUMS').write_text(f'{digest}  {archive.name}\n')
    print(archive)

if __name__ == '__main__':
    main()
