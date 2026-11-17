#!/usr/bin/env python3
"""Audit/export the current IoT sources without Git history or local state."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import tempfile
import zipfile

ROOT = Path(__file__).resolve().parents[2]
TREES = ('platform', 'docs/adr')
FILES = ('OPEN_SOURCE.md', 'LICENSE', 'CONTRIBUTING.md', 'SECURITY.md',
         'NOTICE', 'THIRD_PARTY_NOTICES.md', '.gitignore')
SKIP = {'.git', '.local', '.planning', 'node_modules', 'dist', 'bin', 'obj',
        'artifacts', 'tmp', '__pycache__', '.vs', '.idea'}
REQUIRED = ('LICENSE', 'CONTRIBUTING.md', 'SECURITY.md', 'NOTICE',
            'THIRD_PARTY_NOTICES.md', 'platform/licenses/inventory.json')
PRIVATE_SUFFIXES = {'.pem', '.key', '.pfx', '.p12', '.db', '.sqlite', '.sqlite3',
                    '.dump', '.bak', '.log', '.tar', '.gz', '.zip', '.pyc'}
PATTERNS = {
    'private-key': re.compile(r'-----BEGIN (?:[A-Z0-9]+ )*PRIVATE KEY-----'),
    'credential-url': re.compile(r'(?i)\b(?:https?|postgres(?:ql)?|mqtts?)://[^\s/]+:[^\s/@]+@'),
    'owner-path': re.compile(r'/(?:Users|home)/[^/\s]+/'),
    'github-token': re.compile(r'\b(?:gh[pousr]_[A-Za-z0-9]{30,}|github_pat_[A-Za-z0-9_]{40,})\b'),
    'cloud-access-key': re.compile(r'\b(?:AKIA|ASIA)[A-Z0-9]{16}\b'),
}
SCANNER_IMAGE = 'ghcr.io/gitleaks/gitleaks:v8.30.1'


def selected(root):
    """Explicit product roots; never rely on a developer's gitignore."""
    result = {}
    for name in FILES:
        path = root / name
        if path.exists() or path.is_symlink():
            result['README.md' if name == 'OPEN_SOURCE.md' else name] = path
    # The exported tree has README.md instead of OPEN_SOURCE.md.
    if 'README.md' not in result and (root / 'README.md').is_file():
        result['README.md'] = root / 'README.md'
    for tree in TREES:
        directory = root / tree
        if directory.is_symlink():
            raise ValueError(f'Symlink product root: {tree}')
        for parent, directories, files in os.walk(directory, followlinks=False):
            directories[:] = sorted(d for d in directories if d not in SKIP)
            for directory_name in directories:
                p = Path(parent) / directory_name
                if p.is_symlink():
                    raise ValueError(f'Symlink directory: {p.relative_to(root)}')
            for file_name in sorted(files):
                path = Path(parent) / file_name
                result[path.relative_to(root).as_posix()] = path
    return dict(sorted(result.items()))


def issues(files):
    found = []
    for name, path in files.items():
        if path.is_symlink():
            found.append((name, 0, 'symlink'))
            continue
        if path.name.startswith('.env') and path.name != '.env.example' or path.name.startswith('env.') and not path.name.endswith('.example'):
            found.append((name, 0, 'private-environment-file'))
        if path.suffix.lower() in PRIVATE_SUFFIXES:
            found.append((name, 0, 'private-or-generated-file'))
        data = path.read_bytes()
        if b'\x00' in data:
            # Only ordinary raster media is expected to be binary source.
            if path.suffix.lower() not in {'.png', '.jpg', '.jpeg', '.webp', '.ico', '.woff', '.woff2'}:
                found.append((name, 0, 'unexpected-binary'))
            continue
        try:
            text = data.decode('utf-8')
        except UnicodeDecodeError:
            found.append((name, 0, 'unreadable-source'))
            continue
        for number, line in enumerate(text.splitlines(), 1):
            for kind, pattern in PATTERNS.items():
                checked = line
                # A single synthetic URL exercises rejection of credentials.
                # Do not exempt the test directory or other values on this line.
                if kind == 'credential-url' and name == 'platform/backend/tests/IoTPlatform.WebApi.Tests/PlaceSearchTests.cs':
                    checked = checked.replace('https://' + 'user:password@example.com/api/', 'https://example.com/api/')
                if pattern.search(checked):
                    found.append((name, number, kind))
    return found


def audit(root):
    files = selected(root)
    missing = [name for name in REQUIRED if name not in files]
    found = issues(files)
    for name in missing:
        print(f'MISSING {name}')
    for name, number, kind in found:
        # Report location/category only. Never print a matching value or line.
        print(f'FAIL {name}:{number} [{kind}]')
    if missing or found:
        raise ValueError(f'Source audit failed: {len(missing)} missing, {len(found)} findings')
    print(f'Source boundary audit passed: {len(files)} files; no history/state/dependencies bundled.')
    return files


def scan(directory, scanner_image=SCANNER_IMAGE):
    executable = os.environ.get('GITLEAKS_BIN') or shutil.which('gitleaks')
    with tempfile.TemporaryDirectory(prefix='iot-secret-report-') as report_directory:
        # Keep publication scans independent of ambient config/ignore files.
        (Path(report_directory) / 'gitleaks.toml').write_text('[extend]\nuseDefault = true\n')
        (Path(report_directory) / 'empty.ignore').write_text('')
        if executable:
            command = [executable, 'dir', str(directory)]
            report = str(Path(report_directory) / 'report.json')
            configuration = str(Path(report_directory) / 'gitleaks.toml')
            ignored = str(Path(report_directory) / 'empty.ignore')
        elif shutil.which('docker'):
            command = ['docker', 'run', '--rm', '--network', 'none',
                       '-v', f'{directory}:/scan:ro', '-v', f'{report_directory}:/report',
                       scanner_image, 'dir', '/scan']
            report = '/report/report.json'
            configuration = '/report/gitleaks.toml'
            ignored = '/report/empty.ignore'
        else:
            raise ValueError('Export requires Gitleaks v8 on PATH (or GITLEAKS_BIN), or Docker.')
        command += ['--redact=100', '--exit-code=2', '--no-banner', '--no-color',
                    '--config=' + configuration, '--gitleaks-ignore-path=' + ignored,
                    '--ignore-gitleaks-allow', '--max-decode-depth=2',
                    '--report-format=json', '--report-path=' + report]
        result = subprocess.run(command, stdout=subprocess.PIPE, stderr=subprocess.PIPE)
        report_file = Path(report_directory) / 'report.json'
        if result.returncode == 2 and report_file.exists():
            findings = json.loads(report_file.read_text())
            for finding in findings:
                print(f'FAIL {finding["File"]}:{finding["StartLine"]} [{finding["RuleID"]}]')
            raise ValueError(f'Gitleaks found {len(findings)} candidate secrets; values withheld.')
        if result.returncode:
            raise ValueError('Gitleaks could not complete. Check scanner installation/image availability; no archive was written.')
        print('Gitleaks source scan passed (full redaction).')


def export(root, output, scanner_image=SCANNER_IMAGE):
    files = audit(root)
    if output.exists():
        raise ValueError('Output already exists; choose a new path.')
    version = json.loads((root / 'platform/frontend/package.json').read_text())['version']
    if not re.fullmatch(r'[0-9A-Za-z][0-9A-Za-z.+-]*', version):
        raise ValueError('Invalid source version')
    prefix = 'wyan-iot-' + version
    with tempfile.TemporaryDirectory(prefix='iot-public-source-') as temporary:
        staging = Path(temporary) / prefix
        staging.mkdir()
        manifest = []
        for name, path in files.items():
            target = staging / name
            target.parent.mkdir(parents=True, exist_ok=True)
            data = path.read_bytes()
            target.write_bytes(data)
            target.chmod(0o755 if path.stat().st_mode & 0o111 else 0o644)
            manifest.append({'path': name, 'sha256': hashlib.sha256(data).hexdigest()})
        (staging / 'SOURCE_MANIFEST.json').write_text(json.dumps({
            'format': 'wyan-iot-source.v1', 'version': version,
            'scope': 'platform source snapshot; no Git history or installed dependencies',
            'files': manifest}, ensure_ascii=False, sort_keys=True, indent=2) + '\n')
        scan(staging, scanner_image)
        result = subprocess.run(['node', str(staging / 'platform/scripts/check-docs.mjs')], capture_output=True)
        if result.returncode:
            raise ValueError('Candidate Markdown links failed; check links before exporting.')
        output.parent.mkdir(parents=True, exist_ok=True)
        # Fixed paths, ordering, timestamps, ownership and permissions.
        with zipfile.ZipFile(output, 'x', compression=zipfile.ZIP_DEFLATED) as archive:
            for path in sorted(p for p in staging.rglob('*') if p.is_file()):
                info = zipfile.ZipInfo(prefix + '/' + path.relative_to(staging).as_posix(), (1980, 1, 1, 0, 0, 0))
                info.create_system = 3
                info.external_attr = (0o100000 | (path.stat().st_mode & 0o777)) << 16
                archive.writestr(info, path.read_bytes(), compress_type=zipfile.ZIP_DEFLATED)
    digest = hashlib.sha256(output.read_bytes()).hexdigest()
    output.with_name(output.name + '.sha256').write_text(f'{digest}  {output.name}\n')
    print(f'Exported {len(files)} source files: {output}')
    print('SHA256 ' + digest)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('command', choices=['audit', 'export'])
    parser.add_argument('--output', type=Path)
    parser.add_argument('--scanner-image', default=SCANNER_IMAGE)
    args = parser.parse_args()
    try:
        if args.command == 'audit':
            audit(ROOT)
        else:
            if not args.output:
                parser.error('export requires --output <archive.zip>')
            export(ROOT, args.output.expanduser().resolve(), args.scanner_image)
    except (ValueError, OSError, subprocess.SubprocessError) as error:
        parser.exit(1, str(error) + '\n')


if __name__ == '__main__':
    main()
