#!/usr/bin/env python3
"""Prepare local Media database and LiveKit Cloud secrets without printing credentials."""
import argparse
import os
from pathlib import Path
import secrets
import subprocess
from urllib.parse import urlsplit


def read_cloud(path):
    values = {}
    for line in path.read_text().splitlines():
        if not line.strip() or line.lstrip().startswith('#'):
            continue
        key, separator, value = line.partition('=')
        if not separator or key.strip() in values:
            raise ValueError('Cloud configuration has a malformed or duplicate variable')
        values[key.strip()] = value.strip().strip('\"\'')
    url = urlsplit(values.get('LIVEKIT_URL', ''))
    if (url.scheme != 'wss' or not (url.hostname or '').endswith('.livekit.cloud')
            or url.username or url.password or url.port not in (None, 443)
            or url.path not in ('', '/') or url.query or url.fragment):
        raise ValueError('Set LIVEKIT_URL to the wss:// project endpoint from LiveKit Cloud')
    if not values.get('LIVEKIT_API_KEY') or len(values.get('LIVEKIT_API_SECRET', '')) < 32:
        raise ValueError('Set the project LIVEKIT_API_KEY and LIVEKIT_API_SECRET in the ignored Cloud env file')
    return values


def initialize(directory, env_file):
    values = read_cloud(env_file)
    if directory.is_symlink():
        raise ValueError('Media secret directory must not be a symlink')
    directory.mkdir(parents=True, exist_ok=True, mode=0o700)
    directory.chmod(0o700)
    for name in ('media_database_password', 'media_database_admin_password'):
        target = directory / name
        if target.is_symlink():
            raise ValueError('Media secret files must not be symlinks')
        if not target.exists():
            descriptor = os.open(target, os.O_WRONLY | os.O_CREAT | os.O_EXCL, 0o444)
            with os.fdopen(descriptor, 'w', encoding="utf-8", newline="\n") as output:
                output.write(secrets.token_hex(32))
        if len(target.read_text().strip()) < 32:
            raise ValueError('Existing Media database credential is invalid; restore it instead of rotating it')
        target.chmod(0o444)
    for name, value in (('livekit_url', values['LIVEKIT_URL']), ('livekit_api_key', values['LIVEKIT_API_KEY']), ('livekit_api_secret', values['LIVEKIT_API_SECRET'])):
        target = directory / name
        if target.is_symlink():
            raise ValueError('Media secret files must not be symlinks')
        if target.exists() and target.read_text() == value:
            continue
        temporary = directory / (name + '.new-' + secrets.token_hex(6))
        descriptor = os.open(temporary, os.O_WRONLY | os.O_CREAT | os.O_EXCL, 0o444)
        with os.fdopen(descriptor, 'w', encoding="utf-8", newline="\n") as output:
            output.write(value)
        os.replace(temporary, target)


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('directory', type=Path)
    parser.add_argument('--env-file', type=Path, default=Path('.env.livekit-cloud'))
    parser.add_argument('--label-for-containers', action='store_true')
    args = parser.parse_args()
    try:
        initialize(args.directory, args.env_file)
        if args.label_for_containers and Path('/sys/fs/selinux/enforce').exists():
            subprocess.run(['chcon', '-t', 'container_file_t', *map(str, args.directory.iterdir())], check=True)
    except (OSError, ValueError):
        raise SystemExit('Media setup failed. Check the ignored Cloud configuration, credential files and their permissions; no credentials were printed.')
    print('Media Cloud secrets ready; database credentials preserved.')
