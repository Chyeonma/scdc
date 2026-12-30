import importlib.util
from pathlib import Path
import tempfile
import unittest

spec = importlib.util.spec_from_file_location('media_secrets', Path(__file__).resolve().parents[1] / 'init_media_cloud_secrets.py')
media = importlib.util.module_from_spec(spec)
spec.loader.exec_module(media)


class MediaCloudSecretsTests(unittest.TestCase):
    def test_credentials_are_files_and_rerun_preserves_database_passwords(self):
        with tempfile.TemporaryDirectory() as parent:
            root = Path(parent)
            env = root / 'cloud.env'
            env.write_text('LIVEKIT_URL=wss://test.livekit.cloud\nLIVEKIT_API_KEY=test-key\nLIVEKIT_API_SECRET=' + 'a' * 40 + '\n')
            directory = root / 'private'
            media.initialize(directory, env)
            original = {p.name: p.read_text() for p in directory.iterdir()}
            media.initialize(directory, env)
            self.assertEqual(original, {p.name: p.read_text() for p in directory.iterdir()})
            self.assertEqual(directory.stat().st_mode & 0o777, 0o700)
            for p in directory.iterdir(): self.assertEqual(p.stat().st_mode & 0o777, 0o444)
            env.write_text(env.read_text().replace('a' * 40, 'b' * 40))
            media.initialize(directory, env)
            self.assertEqual('b' * 40, (directory / 'livekit_api_secret').read_text())
            for name in ('media_database_password', 'media_database_admin_password'):
                self.assertEqual(original[name], (directory / name).read_text())

    def test_invalid_or_missing_cloud_configuration_does_not_create_database_credentials(self):
        with tempfile.TemporaryDirectory() as parent:
            root = Path(parent)
            env = root / 'cloud.env'
            directory = root / 'private'
            for url in ('ws://test.livekit.cloud', 'wss://test.livekit.cloud.evil.test', 'wss://test.livekit.cloud/rtc', 'wss://localhost'):
                env.write_text(f'LIVEKIT_URL={url}\nLIVEKIT_API_KEY=k\nLIVEKIT_API_SECRET=' + 'a' * 40)
                with self.assertRaises(ValueError): media.initialize(directory, env)
                self.assertFalse(directory.exists())

    def test_duplicate_variables_and_secret_symlinks_are_rejected(self):
        with tempfile.TemporaryDirectory() as parent:
            root = Path(parent)
            env = root / 'cloud.env'
            env.write_text('LIVEKIT_URL=wss://test.livekit.cloud\nLIVEKIT_URL=wss://other.livekit.cloud\n')
            with self.assertRaises(ValueError): media.read_cloud(env)
            env.write_text('LIVEKIT_URL=wss://test.livekit.cloud\nLIVEKIT_API_KEY=k\nLIVEKIT_API_SECRET=' + 'a' * 40)
            directory = root / 'private'; directory.mkdir()
            (directory / 'livekit_api_secret').symlink_to(env)
            with self.assertRaises(ValueError): media.initialize(directory, env)
            self.assertTrue(env.read_text().startswith('LIVEKIT_URL='))


if __name__ == '__main__': unittest.main()
