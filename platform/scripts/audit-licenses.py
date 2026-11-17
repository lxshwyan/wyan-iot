#!/usr/bin/env python3
"""Inventory installed workspace/NuGet licenses; fail on unreviewed metadata."""
import argparse
import hashlib
import io
import json
import os
from pathlib import Path
import re
import subprocess
import tarfile
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[2]
OUTPUT = ROOT / 'platform/licenses'
APPROVED = {'MIT', 'ISC', 'BSD-2-Clause', 'BSD-3-Clause', '0BSD', 'Apache-2.0',
            '(MIT OR Apache-2.0)', 'Unlicense', 'MPL-2.0', 'PostgreSQL',
            'LicenseRef-Microsoft-SNI'}


def digest(data):
    return hashlib.sha256(data).hexdigest()


def inputs():
    paths = [ROOT / 'platform/backend/Directory.Packages.props',
             ROOT / 'platform/backend/Directory.Build.props',
             ROOT / 'platform/frontend/pnpm-lock.yaml']
    paths += sorted((ROOT / 'platform/backend').glob('**/*.csproj'))
    paths += sorted((ROOT / 'platform/backend').glob('**/packages.lock.json'))
    paths += [ROOT / 'platform/frontend/package.json']
    paths += sorted((ROOT / 'platform/frontend/apps').glob('*/package.json'))
    paths += sorted((ROOT / 'platform/frontend/packages').glob('*/package.json'))
    paths += [OUTPUT / 'overrides.json']
    return [{'path': p.relative_to(ROOT).as_posix(), 'sha256': digest(p.read_bytes())} for p in sorted(set(paths))]


def cached(paths, cache, volume):
    if cache:
        return {name: (cache / name).read_bytes() for name in paths}
    # dotnet.sh uses this volume when the SDK is provided by Docker.
    subprocess.run(['docker', 'volume', 'inspect', volume], check=True, capture_output=True)
    result = subprocess.run(['docker', 'run', '-i', '--rm', '--network', 'none',
                             '-v', volume + ':/nuget:ro', 'mcr.microsoft.com/dotnet/sdk:10.0',
                             'tar', '-C', '/nuget', '-cf', '-', '--files-from', '-'],
                            input=('\n'.join(paths) + '\n').encode(), capture_output=True, check=True)
    with tarfile.open(fileobj=io.BytesIO(result.stdout)) as archive:
        return {name: archive.extractfile(name).read() for name in paths}


def collect(cache, volume):
    overrides = json.loads((OUTPUT / 'overrides.json').read_text())
    rows = []
    text_files = {}
    raw = subprocess.run(['pnpm', '--dir', str(ROOT / 'platform/frontend'),
                          'licenses', 'list', '--json'], capture_output=True, text=True, check=True)
    npm = json.loads(raw.stdout)
    for license_name, packages in npm.items():
        if license_name not in APPROVED:
            raise ValueError('Unreviewed npm license: ' + license_name)
        for package in packages:
            for version in package['versions']:
                evidence = []
                for path in package['paths']:
                    directory = Path(path)
                    installed = json.loads((directory / 'package.json').read_text())
                    if installed['version'] != version:
                        continue
                    metadata = {key: installed[key] for key in ('name', 'version', 'license', 'author', 'copyright', 'repository', 'homepage') if key in installed}
                    metadata_key = 'npm-metadata/' + package['name'].replace('/', '__').replace('@', '') + '@' + version + '.json'
                    text_files[metadata_key] = (json.dumps(metadata, ensure_ascii=False, indent=2) + '\n').encode()
                    evidence.append(metadata_key)
                    for candidate in sorted(directory.iterdir()):
                        if candidate.is_file() and re.match(r'(?i)^(licen[cs]e|notice|copying|copyright)(?:[._-].*)?$', candidate.name):
                            content = candidate.read_bytes()
                            key = 'texts/' + digest(content) + '.txt'
                            text_files[key] = content
                            evidence.append(key)
                if not evidence:
                    raise ValueError(f'No bundled license/notice for npm {package["name"]}@{version}')
                rows.append({'ecosystem': 'npm', 'name': package['name'], 'version': version,
                             'license': license_name, 'evidence': sorted(set(evidence)),
                             'source': 'https://www.npmjs.com/package/' + package['name'] + '/v/' + version})
    packages = set()
    for path in (ROOT / 'platform/backend').glob('**/obj/project.assets.json'):
        assets = json.loads(path.read_text())
        for key, library in assets.get('libraries', {}).items():
            if library.get('type') == 'package':
                packages.add(library['path'])
    if not packages:
        raise ValueError('Run dotnet restore before inventorying NuGet dependencies.')
    if any(not re.fullmatch(r'[a-z0-9_.-]+/[a-z0-9.+-]+', path) for path in packages):
        raise ValueError('Unexpected NuGet cache path')
    specs = cached([p + '/' + p.split('/')[0] + '.nuspec' for p in sorted(packages)], cache, volume)
    license_paths = {}
    for package in sorted(packages):
        spec_path = package + '/' + package.split('/')[0] + '.nuspec'
        spec = ET.fromstring(specs[spec_path])
        metadata = next(x for x in spec if x.tag.split('}')[-1] == 'metadata')
        fields = {x.tag.split('}')[-1]: x for x in metadata}
        def value(name):
            element = fields.get(name)
            return element.text if element is not None else None
        license_element = fields.get('license')
        license_type = license_element.get('type') if license_element is not None else None
        declared = value('license')
        override = overrides.get(package)
        if license_type == 'expression':
            license_name = declared
        elif override:
            license_name = override['license']
        else:
            raise ValueError('NuGet license needs review: ' + package)
        if license_name not in APPROVED:
            raise ValueError('Unreviewed NuGet license: ' + package)
        name, version = package.split('/')
        spec_key = 'nuspecs/' + name + '@' + version + '.nuspec'
        text_files[spec_key] = specs[spec_path]
        evidence = [spec_key]
        if license_type == 'file':
            candidate = Path(declared)
            if candidate.is_absolute() or '..' in candidate.parts:
                raise ValueError('Invalid license path')
            license_paths[package + '/' + declared] = evidence
        if override and override.get('evidenceFile'):
            p = OUTPUT / override['evidenceFile']
            if not p.is_file():
                raise ValueError('Missing reviewed upstream license: ' + package)
            evidence.append(override['evidenceFile'])
            text_files[override['evidenceFile']] = p.read_bytes()
        row = {'ecosystem': 'nuget', 'name': value('id'), 'version': value('version'),
               'license': license_name, 'evidence': evidence,
               'source': 'https://www.nuget.org/packages/' + value('id') + '/' + value('version')}
        if value('copyright'):
            row['copyright'] = value('copyright')
        if override:
            row['review'] = override['reason']
            row['reviewSource'] = override['source']
        rows.append(row)
    if license_paths:
        for path, content in cached(list(license_paths), cache, volume).items():
            key = 'texts/' + digest(content) + '.txt'
            text_files[key] = content
            license_paths[path].append(key)
    return {'format': 'wyan-iot-licenses.v1', 'scope': 'installed frontend workspace and restored backend solution; includes build/test dependencies',
            'inputSha256': inputs(), 'packages': sorted(rows, key=lambda r: (r['ecosystem'], r['name'].lower(), r['version'])),
            'evidenceSha256': [{'path': key, 'sha256': digest(value)} for key, value in sorted(text_files.items())]}, text_files


def check():
    inventory = json.loads((OUTPUT / 'inventory.json').read_text())
    if inventory['inputSha256'] != inputs():
        raise ValueError('Dependency inputs changed; restore/install and regenerate inventory.')
    for evidence in inventory['evidenceSha256']:
        name, expected = evidence['path'], evidence['sha256']
        if digest((OUTPUT / name).read_bytes()) != expected:
            raise ValueError('License evidence changed: ' + name)
    for row in inventory['packages']:
        if row['license'] not in APPROVED or not all((OUTPUT / p).is_file() for p in row['evidence']):
            raise ValueError('Missing/unreviewed license evidence: ' + row['name'])
    print(f'License inventory current: {len(inventory["packages"])} resolved package versions.')


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--check', action='store_true')
    parser.add_argument('--nuget-cache', type=Path, default=Path(os.environ.get('NUGET_PACKAGES', str(Path.home() / '.nuget/packages'))))
    parser.add_argument('--nuget-volume', default='iot-platform-nuget')
    args = parser.parse_args()
    try:
        if args.check:
            check()
        else:
            cache = args.nuget_cache if (args.nuget_cache / 'npgsql').is_dir() else None
            inventory, files = collect(cache, args.nuget_volume)
            for name, data in files.items():
                target = OUTPUT / name
                target.parent.mkdir(parents=True, exist_ok=True)
                target.write_bytes(data)
            # Remove only obsolete generated evidence; preserve reviewed sources.
            for tree in ('texts', 'nuspecs', 'npm-metadata'):
                for path in (OUTPUT / tree).glob('*'):
                    if path.relative_to(OUTPUT).as_posix() not in files:
                        path.unlink()
            (OUTPUT / 'inventory.json').write_text(json.dumps(inventory, ensure_ascii=False, indent=2) + '\n')
            check()
    except (ValueError, OSError, subprocess.SubprocessError) as error:
        parser.exit(1, f'License audit failed ({type(error).__name__}): {error}\n')


if __name__ == '__main__':
    main()
