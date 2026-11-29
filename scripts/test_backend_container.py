#!/usr/bin/env python3
"""Run the complete backend runner in the verified SDK image against dedicated test databases."""
import argparse
import os
from pathlib import Path
import re
import subprocess
import sys

ROOT = Path(__file__).resolve().parents[1]
DATABASES = ('TestDatabase', 'Identity', 'Community', 'Messaging')
FLAGS = ('DOTNET_CLI_TELEMETRY_OPTOUT', 'DOTNET_NOLOGO', 'DOTNET_USE_POLLING_FILE_WATCHER')


def command(engine, image, environment, output, root=ROOT):
    # Reject mixed configurations before a test process can connect to a development database.
    for name in DATABASES:
        value = environment.get('ConnectionStrings__' + name, '')
        databases = re.findall(r'(?:^|;)\s*Database\s*=\s*([^;]+)', value, re.IGNORECASE)
        if not databases or any(not db.strip().strip('"\'').endswith('_test') for db in databases):
            raise ValueError('ConnectionStrings__' + name + ' must explicitly select a database ending _test')
    root, output = root.resolve(), output.resolve()
    if not output.is_relative_to(root):
        raise ValueError('Results must be inside the mounted repository')
    result = [engine, 'run', '--rm', '--network', 'host', '--memory=2g']
    if engine == 'podman': result += ['--security-opt', 'label=disable']
    mounts = {root: 'rw'}
    for name, mode in [('Modules__Messaging__FingerprintKeyDirectory', 'ro'),
                       ('Modules__Identity__UserSearch__CursorKeyRingPath', 'rw')]:
        value = environment.get(name)
        if not value or not Path(value).is_dir():
            raise ValueError(name + ' must name an existing test key directory')
        path = Path(value).resolve()
        if not path.is_relative_to(root): mounts[path] = mode
    packages = Path(environment.get('NUGET_PACKAGES', str(Path.home() / '.nuget/packages'))).resolve()
    if packages.is_dir() and not packages.is_relative_to(root): mounts[packages] = 'ro'
    for path, mode in mounts.items(): result += ['--volume', f'{path}:{path}:{mode}']
    result += ['--workdir', str(root)]
    forwarded = sorted(name for name in environment if name.startswith(('ConnectionStrings__', 'Authentication__', 'Modules__'))
                       or name in FLAGS or name == 'NUGET_PACKAGES')
    for name in forwarded: result += ['--env', name]
    # Keep absolute paths/probing paths intact; never inherit the host's DOTNET_ROOT or host path.
    return result + [image, 'python3', 'scripts/test_backend.py', '--output', str(output)]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--engine', choices=('docker', 'podman'), default='docker')
    parser.add_argument('--image', default='scdc-backend-test:ci')
    parser.add_argument('--output', type=Path, default=ROOT / 'artifacts/ci/backend')
    args = parser.parse_args()
    env = dict(os.environ)
    invocation = command(args.engine, args.image, env, args.output)
    print('Backend tests: verified SDK container, 2 GiB limit, no automatic retries.', flush=True)
    return subprocess.run(invocation, cwd=ROOT, env=env).returncode


if __name__ == '__main__':
    try:
        sys.exit(main())
    except (OSError, ValueError) as error:
        print(str(error), file=sys.stderr)
        sys.exit(1)
