import base64
import importlib.util
from pathlib import Path
import tempfile
import unittest

spec = importlib.util.spec_from_file_location('community_secrets', Path(__file__).resolve().parents[1]/'init_community_database_secrets.py')
module = importlib.util.module_from_spec(spec)
spec.loader.exec_module(module)


class CommunitySecretTests(unittest.TestCase):
    def test_fresh_project_generates_one_key_outside_the_env_file(self):
        with tempfile.TemporaryDirectory() as root:
            directory = Path(root)/'keys'
            module.initialize(directory)
            before = {p.name: p.read_bytes() for p in directory.iterdir()}
            self.assertEqual(len(base64.b64decode(before['community_operation_key'].strip(), validate=True)), 32)
            module.initialize(directory)
            with self.assertRaisesRegex(ValueError, 'valid existing'):
                module.initialize(directory, '')
            self.assertEqual(before, {p.name: p.read_bytes() for p in directory.iterdir()})

    def test_adopts_existing_key_and_never_rotates_on_repeat(self):
        with tempfile.TemporaryDirectory() as root:
            directory = Path(root)/'keys'
            key = base64.b64encode(b'x'*32).decode()
            env = Path(root)/'legacy.env'
            env.write_text(f'COMMUNITY_OPERATION_KEY={key}\n')
            module.initialize(directory, module.legacy_operation_key(env))
            self.assertEqual((directory/'community_operation_key').read_text().strip(), key)
            before = {p.name: p.read_bytes() for p in directory.iterdir()}
            env.write_text(f'export COMMUNITY_OPERATION_KEY = "{key}" # retained\n', encoding='utf-8-sig')
            module.initialize(directory, module.legacy_operation_key(env))
            env.write_text('SCDC_SAMPLE=1\n')
            self.assertIsNone(module.legacy_operation_key(env))
            module.initialize(directory, module.legacy_operation_key(env))
            self.assertEqual(before, {p.name: p.read_bytes() for p in directory.iterdir()})
            with self.assertRaisesRegex(ValueError, 'differs'):
                module.initialize(directory, base64.b64encode(b'y'*32).decode())
            self.assertEqual(before, {p.name: p.read_bytes() for p in directory.iterdir()})

    def test_partial_and_symlink_sets_are_rejected(self):
        with tempfile.TemporaryDirectory() as root:
            directory = Path(root)/'keys'
            directory.mkdir()
            (directory/module.FILES[0]).write_text('preserve')
            key = base64.b64encode(b'x'*32).decode()
            with self.assertRaisesRegex(ValueError, 'Partial'):
                module.initialize(directory, key)
            (directory/module.FILES[0]).unlink()
            (directory/module.FILES[0]).symlink_to(Path(root)/'outside')
            with self.assertRaisesRegex(ValueError, 'symlink'):
                module.initialize(directory, key)
