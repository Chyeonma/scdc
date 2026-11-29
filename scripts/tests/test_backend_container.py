import importlib.util
from pathlib import Path
import tempfile
import unittest

spec = importlib.util.spec_from_file_location('backend_container', Path(__file__).resolve().parents[1] / 'test_backend_container.py')
runner = importlib.util.module_from_spec(spec)
spec.loader.exec_module(runner)


class BackendContainerTests(unittest.TestCase):
    def configuration(self, folder):
        env = {'ConnectionStrings__' + name: 'Host=127.0.0.1;Database=scdc_ci_test;Username=test;Password=private-value'
               for name in runner.DATABASES}
        env.update(Modules__Messaging__FingerprintKeyDirectory=str(folder),
                   Modules__Identity__UserSearch__CursorKeyRingPath=str(folder),
                   DOTNET_ROOT='/host-only-sdk', DOTNET_HOST_PATH='/host/dotnet',
                   GITHUB_TOKEN='not-forwarded', Authentication__Sessions__Endpoint='127.0.0.1:6379')
        return env

    def test_every_database_must_explicitly_be_a_test_database(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory); env = self.configuration(root)
            for name in runner.DATABASES:
                for value in ('', 'Host=localhost;Database=scdc_chat', 'Database=scdc_ci_test;Database=scdc_identity', 'Database=scdc_messaging'):
                    bad = dict(env, **{'ConnectionStrings__' + name: value})
                    with self.subTest(name=name, value=value), self.assertRaises(ValueError):
                        runner.command('docker', 'sdk', bad, root / 'results', root)

    def test_image_controls_runtime_and_secrets_stay_out_of_command_line(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory); env = self.configuration(root)
            command = runner.command('docker', 'sdk', env, root / 'results', root)
            text = ' '.join(command)
            self.assertNotIn('private-value', text)
            self.assertNotIn('DOTNET_ROOT', command)
            self.assertNotIn('DOTNET_HOST_PATH', command)
            self.assertNotIn('GITHUB_TOKEN', command)
            self.assertIn('ConnectionStrings__Messaging', command)
            self.assertIn('--memory=2g', command)
            self.assertEqual(['sdk', 'python3', 'scripts/test_backend.py', '--output', str(root / 'results')], command[-5:])

    def test_external_keys_keep_paths_and_output_cannot_escape_mount(self):
        with tempfile.TemporaryDirectory() as directory, tempfile.TemporaryDirectory() as key_directory:
            root = Path(directory); keys = Path(key_directory); env = self.configuration(keys)
            command = runner.command('podman', 'sdk', env, root / 'results', root)
            self.assertIn(f'{keys}:{keys}:rw', command)
            self.assertIn('label=disable', command)
            with self.assertRaises(ValueError): runner.command('docker', 'sdk', env, keys / 'results', root)
            env['Modules__Messaging__FingerprintKeyDirectory'] = str(keys / 'missing')
            with self.assertRaises(ValueError): runner.command('docker', 'sdk', env, root / 'results', root)
