#!/usr/bin/env python3
"""Exercise real LiveKit Cloud using the current four-service architecture and isolated databases."""
import argparse
import base64
from datetime import datetime, timezone
import importlib.util
import json
import os
from pathlib import Path
import secrets
import subprocess
import sys
import time
import urllib.error
import urllib.request

ROOT = Path(__file__).resolve().parents[1]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--engine', choices=['docker', 'podman'], default='docker')
    parser.add_argument('--port', type=int, default=15320)
    parser.add_argument('--cloud-env', type=Path, default=ROOT / '.env.livekit-cloud')
    parser.add_argument('--keep', action='store_true')
    parser.add_argument('--skip-build', action='store_true', help='Use previously built scdc-media-cloud-test-* images')
    parser.add_argument('--memory-databases', action='store_true', help='Use disposable tmpfs database storage on this isolated test stack; does not test disk durability')
    parser.add_argument('--control-only', action='store_true', help='Test ring/cancel/reject over real services without Cloud credentials; never verifies media transport')
    parser.add_argument('--grep', help='Select matching Media browser checks')
    args = parser.parse_args()
    if not 1024 <= args.port <= 65535: parser.error('port must be between 1024 and 65535')
    # Reject missing credentials before creating any containers or touching an existing stack.
    spec = importlib.util.spec_from_file_location('cloud_secrets', ROOT / 'scripts/init_media_cloud_secrets.py')
    cloud = importlib.util.module_from_spec(spec); spec.loader.exec_module(cloud)
    if not args.control_only:
        try: cloud.read_cloud(args.cloud_env)
        except (OSError, ValueError):
            parser.error('Fill the ignored .env.livekit-cloud with a real Cloud project endpoint, API key and secret first')
    project = 'scdc-media-cloud-' + datetime.now(timezone.utc).strftime('%Y%m%d%H%M%S') + f'-{os.getpid()}'
    artifact = ROOT / 'artifacts/media-cloud' / project
    private = artifact / 'private'; private.mkdir(parents=True, mode=0o700)
    if args.control_only:
        args.cloud_env = private / 'unconfigured-control-only.env'
        args.cloud_env.write_text('LIVEKIT_URL=wss://control-only.invalid.livekit.cloud\nLIVEKIT_API_KEY=control-only-unconfigured\nLIVEKIT_API_SECRET=' + secrets.token_hex(32) + '\n')
        args.cloud_env.chmod(0o600)
    runtime_env = private / 'runtime.env'
    runtime_env.write_text('COMMUNITY_OPERATION_KEY=' + base64.b64encode(secrets.token_bytes(32)).decode() + '\n')
    runtime_env.chmod(0o600)
    override = artifact / 'test.override.yaml'
    postgres_storage = '''    volumes:
      - type: tmpfs
        target: /var/lib/postgresql
        tmpfs:
          size: 536870912
''' if args.memory_databases else ''
    memory_services = f'''  media-postgres:
{postgres_storage}  auth-redis:
    volumes:
      - type: tmpfs
        target: /data
        tmpfs:
          size: 67108864
''' if args.memory_databases else ''
    override.write_text(f'''services:
  web-client:
    ports: !override ["127.0.0.1:{args.port}:80"]
  identity-service:
    ports: !reset []
    environment:
      Telemetry__Enabled: "false"
      Logging__LogLevel__Default: Warning
  community-service:
    ports: !reset []
    environment:
      Telemetry__Enabled: "false"
      Logging__LogLevel__Default: Warning
  chat-service:
    ports: !reset []
    environment:
      Telemetry__Enabled: "false"
      Logging__LogLevel__Default: Warning
  media-service:
    ports: !reset []
  postgres:
    ports: !reset []
{postgres_storage}  identity-postgres:
    ports: !reset []
{postgres_storage}{memory_services}  otel-collector:
    profiles: [manual-observability]
  openobserve:
    profiles: [manual-observability]
''')
    env = dict(os.environ, ENGINE=args.engine, COMPOSE=args.engine + ' compose', SCDC_MEDIA_CLOUD='1', SCDC_MODERATION='0', MEDIA_CLOUD='1',
               ENV_FILE=str(runtime_env), SCDC_ENV_FILE=str(runtime_env), SCDC_DEV='1',
               SCDC_LIVEKIT_ENV_FILE=str(args.cloud_env.resolve()), SCDC_IMAGE_PREFIX='scdc-media-cloud-test',
               SCDC_MEDIA_URL=f'http://127.0.0.1:{args.port}', SCDC_MEDIA_TEST_PROJECT=project,
               COMPOSE_PARALLEL_LIMIT='1', SCDC_STARTUP_TIMEOUT='240')
    for key, suffix in [('SCDC_RPC_SECRET_DIR', 'rpc'), ('SCDC_REDIS_SECRET_DIR', 'redis'),
                        ('SCDC_IDENTITY_DB_SECRET_DIR', 'identity'), ('SCDC_COMMUNITY_DB_SECRET_DIR', 'community'),
                        ('SCDC_MESSAGING_DB_SECRET_DIR', 'messaging'), ('SCDC_MEDIA_SECRET_DIR', 'media')]:
        env[key] = str(private / suffix)

    def run(command, label, timeout=1200):
        print(label, flush=True)
        with (artifact / (label.replace(' ', '-') + '.log')).open('w') as log:
            result = subprocess.run(command, cwd=ROOT, env=env, stdout=log, stderr=subprocess.STDOUT, timeout=timeout)
        if result.returncode:
            raise RuntimeError(f'{label} failed (exit {result.returncode}). See its local artifact log; credentials were not printed.')

    run(['make', 'init'], 'initialize isolated secrets')
    spec = importlib.util.spec_from_file_location('media_stack', ROOT / 'ops/compose.py')
    operations = importlib.util.module_from_spec(spec); spec.loader.exec_module(operations)
    stack = operations.Stack(['-p', project, '-f', str(override)], environment=env)
    passed = False
    try:
        stack.validate()
        if not args.skip_build:
            # Bound memory use on developer machines: build each host independently.
            for service in ('identity-service', 'community-service', 'chat-service', 'media-service', 'web-client'):
                run(stack.command + stack.overrides + ['build', service], 'build ' + service)
        stack.run('stop', *stack.writers)
        stack.start_infrastructure()
        stack.prepare()
        stack.gates()
        stack.tool('identity-email-migration')
        stack.tool('identity-account-migration')
        stack.preflight()
        stack.run('up', '-d', '--no-build', '--remove-orphans')
        opener = urllib.request.build_opener(urllib.request.ProxyHandler({}))
        paths = ('/api/v1/health/identity/access', '/api/v1/health/access', '/api/v1/health/community/access',
                 '/api/v1/media/health' if args.control_only else '/api/v1/media/health/ready')
        deadline = time.monotonic() + 150
        for path in paths:
            while True:
                try:
                    with opener.open(env['SCDC_MEDIA_URL'] + path, timeout=10) as response:
                        if response.status == 200: break
                except (OSError, urllib.error.URLError): pass
                if time.monotonic() >= deadline: raise RuntimeError('Runtime readiness timed out at ' + path)
                time.sleep(1)
        env['PLAYWRIGHT_JSON_OUTPUT_NAME'] = str(artifact / 'browser-results.json')
        command = ['npm', '--prefix', 'clients/WebClient', 'run', 'test:e2e', '--', 'media', '--reporter=list,json']
        if args.control_only:
            command += ['--grep', 'cancel, reject|ring times|main DM and group']
        elif args.grep: command += ['--grep', args.grep]
        run(command, 'control plane browser checks' if args.control_only else 'real Cloud browser checks')
        passed = True
    finally:
        try: run(stack.command + stack.overrides + ['logs', '--no-color', '--tail', '100'], 'container logs', timeout=60)
        finally:
            if not args.keep: stack.run('down', '--volumes', '--remove-orphans')
            (artifact / 'result.json').write_text(json.dumps({'passed': passed, 'project': project,
                'origin': env['SCDC_MEDIA_URL'], 'provider': 'livekit-cloud', 'kept': args.keep,
                'scope': 'control-only' if args.control_only else 'real-cloud', 'media_transport_verified': passed and not args.control_only,
                'database_storage': 'tmpfs' if args.memory_databases else 'disk',
                'base': subprocess.check_output(['git', 'rev-parse', 'HEAD'], cwd=ROOT, text=True).strip()}, indent=2) + '\n')
            print('Evidence:', artifact.relative_to(ROOT), flush=True)
    return 0


if __name__ == '__main__':
    try: raise SystemExit(main())
    except (RuntimeError, subprocess.CalledProcessError) as error: raise SystemExit(str(error))
