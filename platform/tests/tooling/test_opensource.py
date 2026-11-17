import importlib.util
import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch
import zipfile

SCRIPT = Path(__file__).resolve().parents[2] / 'scripts/opensource.py'
spec = importlib.util.spec_from_file_location('opensource', SCRIPT)
source = importlib.util.module_from_spec(spec)
spec.loader.exec_module(source)


class SourceBoundaryTests(unittest.TestCase):
    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory()
        self.addCleanup(self.temporary.cleanup)
        self.root = Path(self.temporary.name)

    def write(self, name, data='example'):
        path = self.root / name
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(data)
        return path

    def candidate(self):
        self.write('OPEN_SOURCE.md', '# Platform\n')
        for name in source.REQUIRED:
            self.write(name, '{}' if name.endswith('.json') else 'notice')
        self.write('platform/frontend/package.json', json.dumps({'version': '0.1.0'}))
        self.write('platform/scripts/check-docs.mjs', 'console.log("fixture links");')

    def test_export_excludes_history_private_state_and_other_product(self):
        self.candidate()
        for name in ['.git/config', '.local/iot/api.env', 'platform/frontend/node_modules/private.txt',
                     'platform/backend/obj/project.assets.json', 'platform/.planning/findings.md',
                     'deploy/private.txt', 'docs/deployment.md']:
            self.write(name)
        names = source.selected(self.root)
        self.assertIn('README.md', names)
        self.assertNotIn('OPEN_SOURCE.md', names)
        self.assertFalse(any('private' in name or name.endswith('project.assets.json') for name in names))

    def test_symlink_cannot_import_files_from_outside_product(self):
        self.write('private/real.txt')
        directory = self.root / 'platform/stolen'
        directory.parent.mkdir(exist_ok=True)
        directory.symlink_to(self.root / 'private', target_is_directory=True)
        with self.assertRaisesRegex(ValueError, 'Symlink'):
            source.selected(self.root)

    def test_private_files_and_credential_urls_are_rejected_without_values(self):
        self.write('platform/deploy/env.identity', 'SAMPLE=sample')
        self.write('platform/private.key', 'synthetic')
        self.write('platform/config.txt', 'https://' + 'example:synthetic@host.invalid')
        findings = source.issues(source.selected(self.root))
        self.assertEqual({row[2] for row in findings},
                         {'private-environment-file', 'private-or-generated-file', 'credential-url'})
        self.assertNotIn('synthetic', str(findings))

    def test_export_is_deterministic_and_never_overwrites(self):
        self.candidate()
        first, second = self.root / 'one.zip', self.root / 'two.zip'
        with patch.object(source, 'scan'):
            source.export(self.root, first)
            source.export(self.root, second)
            self.assertEqual(first.read_bytes(), second.read_bytes())
            with self.assertRaisesRegex(ValueError, 'already exists'):
                source.export(self.root, first)
        with zipfile.ZipFile(first) as archive:
            manifest = json.loads(archive.read('wyan-iot-0.1.0/SOURCE_MANIFEST.json'))
            self.assertIn('README.md', [row['path'] for row in manifest['files']])

    def test_scanner_failure_cannot_produce_an_archive(self):
        self.candidate()
        output = self.root / 'blocked.zip'
        with patch.object(source, 'scan', side_effect=ValueError('scan failed')):
            with self.assertRaisesRegex(ValueError, 'scan failed'):
                source.export(self.root, output)
        self.assertFalse(output.exists())


if __name__ == '__main__':
    unittest.main()
