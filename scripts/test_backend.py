#!/usr/bin/env python3
"""Run every discovered backend test once, in a fresh process per owner, with coverage accounting."""
import argparse
from collections import Counter
import json
import os
import re
from pathlib import Path
import subprocess
import sys
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[1]
OWNERS = ('Identity', 'Community', 'Messaging')
PREFIX = 'SCDC.Api.Tests.'
XML = {'t': 'http://microsoft.com/schemas/VisualStudio/TeamTest/2010'}


def discover(output):
    marker = 'The following Tests are available:'
    if marker not in output:
        raise ValueError('Test discovery did not report a complete test list')
    names = []
    for line in output.split(marker, 1)[1].split('\n'):
        if line.startswith('    ' + PREFIX):
            if names: names[-1] = names[-1].rstrip('\r\n')
            names.append(line[4:])
        elif names:
            # Theory arguments can contain literal newlines; retain them in the display name.
            names[-1] += '\n' + line
        elif line.strip():
            raise ValueError('Unexpected discovery output; inspect discovery.log before running filtered tests')
    # The console terminates the final item with a newline.
    if names:
        names[-1] = names[-1].rstrip('\r\n')
    if not names:
        raise ValueError('No backend tests were discovered')
    return names


def group_for(name):
    return next((owner.lower() for owner in OWNERS if name.startswith(PREFIX + owner + '.')), 'shared')


def groups(names):
    result = {}
    for owner in OWNERS:
        name = owner.lower()
        result[name] = ('FullyQualifiedName~' + PREFIX + owner + '.', [n for n in names if group_for(n) == name])
    result['shared'] = ('&'.join('FullyQualifiedName!~' + PREFIX + owner + '.' for owner in OWNERS),
                        [n for n in names if group_for(n) == 'shared'])
    return result


def normalized_name(name):
    # TRX can escape non-BMP Unicode as UTF-16 pairs while discovery prints the scalar.
    name = re.sub(r"\\u(d[89ab][0-9a-f]{2})\\u(d[cdef][0-9a-f]{2})",
                  lambda m: chr(0x10000 + ((int(m[1], 16) - 0xd800) << 10) + int(m[2], 16) - 0xdc00),
                  name, flags=re.IGNORECASE)
    return name.replace('\r\n', '\n').replace('\r', '\n')


def verify(trx, expected):
    report = ET.parse(trx)
    summary = report.find('.//t:ResultSummary', XML)
    counters = report.find('.//t:Counters', XML)
    if summary is None or counters is None or summary.get('outcome') not in ('Completed', 'Passed'):
        raise ValueError('Test run was not completed')
    values = {key: int(value) for key, value in counters.attrib.items()}
    for key in ('total', 'executed', 'passed'):
        if values.get(key) != len(expected):
            raise ValueError(f'{key} does not match the discovered test count')
    for key, value in values.items():
        if key not in ('total', 'executed', 'passed', 'completed') and value:
            raise ValueError('Failed, skipped, aborted or incomplete tests are not accepted: ' + key)
    actual = [item.get('testName') for item in report.findall('.//t:UnitTestResult', XML)]
    if Counter(map(normalized_name, actual)) != Counter(map(normalized_name, expected)):
        raise ValueError('Executed test names differ from discovery; no missing or duplicate tests are accepted')
    return dict(executed=len(actual), passed=values['passed'])


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--assembly', type=Path, default=ROOT / 'tests/SCDC.Api.Tests/bin/Release/net10.0/SCDC.Api.Tests.dll')
    parser.add_argument('--output', type=Path, default=ROOT / 'artifacts/ci/backend')
    args = parser.parse_args()
    output = args.output.resolve()
    output.mkdir(parents=True, exist_ok=True)
    (output / 'summary.json').unlink(missing_ok=True)
    env = dict(os.environ, DOTNET_CLI_UI_LANGUAGE='en')
    base = ['dotnet', 'vstest', str(args.assembly.resolve())]
    listing = subprocess.run(base + ['--ListTests'], cwd=ROOT, env=env, text=True, capture_output=True, timeout=90)
    (output / 'discovery.log').write_text(listing.stdout + listing.stderr)
    if listing.returncode:
        raise RuntimeError('Discovery failed; inspect discovery.log')
    names = discover(listing.stdout)
    summary = dict(discovered=len(names), executed=0, passed=0, groups={}, complete=False)
    try:
        for name, (selection, expected) in groups(names).items():
            if not expected:
                continue
            folder = output / name
            folder.mkdir(exist_ok=True)
            trx = folder / ('backend-' + name + '.trx')
            trx.unlink(missing_ok=True)
            print(f'Backend {name}: {len(expected)} discovered tests, new testhost', flush=True)
            # Sequence diagnostics identify the active test on a native crash; no automatic retries/dumps.
            command = base + ['--TestCaseFilter:' + selection, '--Blame',
                '--Diag:' + str(folder / 'vstest.log') + ';tracelevel=error',
                '--logger:trx;LogFileName=' + trx.name, '--ResultsDirectory:' + str(folder)]
            with (folder / 'console.log').open('w') as log:
                result = subprocess.run(command, cwd=ROOT, env=env, stdout=log, stderr=subprocess.STDOUT, timeout=900)
            if result.returncode:
                print((folder / 'console.log').read_text()[-12000:], flush=True)
                raise RuntimeError(f'Backend {name} failed/crashed (exit {result.returncode}); no retry performed')
            checked = verify(trx, expected)
            summary['groups'][name] = checked
            summary['executed'] += checked['executed']
            summary['passed'] += checked['passed']
        if summary['executed'] != len(names) or summary['passed'] != len(names):
            raise RuntimeError('Backend coverage does not match discovery')
        summary['complete'] = True
        print(f'Backend: {len(names)}/{len(names)} passed, no missing/duplicate/skipped tests.', flush=True)
    finally:
        (output / 'summary.json').write_text(json.dumps(summary, indent=2) + '\n')


if __name__ == '__main__':
    try:
        main()
    except (OSError, ValueError, RuntimeError, subprocess.TimeoutExpired) as error:
        print(str(error), file=sys.stderr)
        sys.exit(1)
