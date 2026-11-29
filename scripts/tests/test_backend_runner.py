import importlib.util
from pathlib import Path
import tempfile
import unittest

spec = importlib.util.spec_from_file_location('backend_runner', Path(__file__).resolve().parents[1] / 'test_backend.py')
runner = importlib.util.module_from_spec(spec)
spec.loader.exec_module(runner)


class BackendRunnerTests(unittest.TestCase):
    def test_discovery_requires_a_complete_nonempty_supported_list(self):
        name = 'SCDC.Api.Tests.Messaging.Example.Case'
        self.assertEqual(runner.discover('header\nThe following Tests are available:\n    ' + name + '\n'), [name])
        multiline = name + '(content: \"hello\nworld\")'
        self.assertEqual(runner.discover('The following Tests are available:\n    ' + multiline + '\n'), [multiline])
        for text in ('runner crashed', 'The following Tests are available:',
                     'The following Tests are available:\n    at SocketServer.Start()'):
            with self.subTest(text=text), self.assertRaises(ValueError): runner.discover(text)

    def test_owner_partition_is_disjoint_and_new_namespaces_fall_into_shared(self):
        names = ['SCDC.Api.Tests.' + owner + '.Example.Case' for owner in ('Identity', 'Community', 'Messaging', 'Infrastructure', 'Media')]
        planned = runner.groups(names)
        self.assertEqual(sorted(names), sorted(n for _, group in planned.values() for n in group))
        self.assertEqual(2, len(planned['shared'][1]))
        self.assertEqual(3, planned['shared'][0].count('FullyQualifiedName!~'))

    def test_trx_surrogate_pairs_and_console_unicode_identify_the_same_test(self):
        self.assertEqual(runner.normalized_name(r'name \ud801\udc00 \ud83d\udc69'), 'name 𐐀 👩')
        self.assertEqual(runner.normalized_name('name\r\nvalue'), 'name\nvalue')
        self.assertEqual(runner.normalized_name(r'invalid \ud800'), r'invalid \ud800')

    def report(self, expected, **changes):
        counters = dict(total='1', executed='1', passed='1', failed='0', notExecuted='0')
        counters.update(changes)
        attrs = ' '.join(f'{k}="{v}"' for k, v in counters.items())
        return f'<TestRun xmlns="{runner.XML["t"]}"><ResultSummary outcome="Completed"><Counters {attrs}/></ResultSummary><Results><UnitTestResult testName="{expected}"/></Results></TestRun>'

    def test_result_requires_the_exact_discovered_tests_and_no_skip_or_failure(self):
        name = 'SCDC.Api.Tests.Messaging.Example.Case'
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder) / 'result.trx'
            path.write_text(self.report(name))
            self.assertEqual({'executed': 1, 'passed': 1}, runner.verify(path, [name]))
            for change in ({'failed': '1'}, {'notExecuted': '1'}, {'passed': '0'}, {'executed': '0'}, {'total': '2'}):
                path.write_text(self.report(name, **change))
                with self.subTest(change=change), self.assertRaises(ValueError): runner.verify(path, [name])
            path.write_text(self.report(name))
            with self.assertRaises(ValueError): runner.verify(path, [name + 'Other'])
            with self.assertRaises(ValueError): runner.verify(path, [name, name])
            path.write_text(self.report(name).replace('outcome="Completed"', 'outcome="Aborted"'))
            with self.assertRaises(ValueError): runner.verify(path, [name])
