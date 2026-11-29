import importlib.util
from pathlib import Path
import tempfile
import unittest

spec = importlib.util.spec_from_file_location('messaging_secrets', Path(__file__).resolve().parents[1] / 'init_messaging_database_secrets.py')
secrets = importlib.util.module_from_spec(spec)
spec.loader.exec_module(secrets)


class MessagingDatabaseSecretsTests(unittest.TestCase):
    def test_reinitialization_preserves_the_runtime_credential(self):
        with tempfile.TemporaryDirectory() as parent:
            path = Path(parent) / 'secrets'
            secrets.initialize(path)
            password = path / 'messaging_database_password'
            before = password.read_bytes()
            self.assertGreaterEqual(len(before.strip()), 32)
            secrets.initialize(path)
            self.assertEqual(before, password.read_bytes())
            self.assertEqual(path.stat().st_mode & 0o777, 0o700)

    def test_invalid_existing_file_and_symlink_are_rejected_without_rotation(self):
        with tempfile.TemporaryDirectory() as parent:
            path = Path(parent) / 'secrets'
            path.mkdir()
            password = path / 'messaging_database_password'
            password.write_text('keep-existing')
            with self.assertRaises(ValueError): secrets.initialize(path)
            self.assertEqual(password.read_text(), 'keep-existing')
            linked = Path(parent) / 'linked'
            linked.symlink_to(path, target_is_directory=True)
            with self.assertRaisesRegex(ValueError, 'symlink'): secrets.initialize(linked)
