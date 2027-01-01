#!/usr/bin/env python3
"""Build an isolated gateway stack, run its browser checks, then remove test data."""

import argparse
from datetime import datetime, timezone
import json
import os
from pathlib import Path
import subprocess
import sys
import time
import uuid
import urllib.error
import urllib.request

ROOT = Path(__file__).resolve().parents[1]


def gateway_environment(project, artifact, engine, port, projects):
    env = os.environ.copy()
    # Docker Compose and the WebClient must not pick up the developer's project or .env.
    for name in ("COMPOSE_FILE", "COMPOSE_ENV_FILES", "COMPOSE_PROJECT_NAME", "COMPOSE_PROFILES",
                 "COMPOSE_ARGS", "SCDC_ENV_FILE", "SCDC_DEV_API_TARGET", "SCDC_DEV_TOKENS",
                 "SCDC_MODERATION", "SCDC_MEDIA_CLOUD", "SCDC_SAMPLE", "SCDC_WEB_ORIGIN", "SCDC_OBSERVE_ORIGIN",
                 "SCDC_LIVEKIT_ENV_FILE", "SCDC_EMAIL_SENDER", "COMMUNITY_OPERATION_KEY",
                 "IDENTITY_DB_PASSWORD", "COMMUNITY_DB_PASSWORD", "MESSAGING_DB_PASSWORD"):
        env.pop(name, None)
    env.update(COMPOSE_DISABLE_ENV_FILE="1", GATEWAY_WEB_PORT=str(port),
               SCDC_GATEWAY_URL=f"http://127.0.0.1:{port}", SCDC_GATEWAY_DATABASE="scdc_gateway_test",
               SCDC_GATEWAY_PROJECT=project, SCDC_GATEWAY_ENGINE=engine, SCDC_GATEWAY_ARTIFACTS=str(artifact),
               GATEWAY_IDENTITY_DEVELOPMENT_TOKENS="false" if projects == ["identity"] else "true")
    return env


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--engine', choices=['docker', 'podman'], default='docker')
    parser.add_argument('--port', type=int, default=15310)
    parser.add_argument('--keep', action='store_true', help='keep the dedicated test stack for inspection')
    parser.add_argument('--projects', nargs='+', choices=['gateway', 'community', 'dm-mvp', 'identity'], default=['gateway'])
    parser.add_argument('--gateway-grep', help='Run only matching gateway checks; other projects remain unchanged')
    args = parser.parse_args()
    if 'identity' in args.projects and len(args.projects) != 1:
        parser.error('Run identity separately: its API never exposes Development tokens.')
    if not 1024 <= args.port <= 65535:
        parser.error('--port must be between 1024 and 65535')
    project = 'scdc-gateway-' + datetime.now(timezone.utc).strftime('%Y%m%d%H%M%S') + f'-{os.getpid()}'
    artifact = ROOT / 'artifacts/gateway' / project
    artifact.mkdir(parents=True)
    env = gateway_environment(project, artifact, args.engine, args.port, args.projects)
    origin = env['SCDC_GATEWAY_URL']
    compose = [args.engine, 'compose', '-p', project, '-f', str(ROOT / 'tests/compose/compose.gateway-test.yaml')]

    def run(command, name, timeout=600, cwd=ROOT):
        print(name, flush=True)
        result = subprocess.run(command, cwd=cwd, env=env, text=True, capture_output=True, timeout=timeout)
        output = result.stdout + result.stderr
        (artifact / (name.replace(' ', '-') + '.log')).write_text(output)
        if result.returncode:
            raise RuntimeError(f'{name} failed (exit {result.returncode}):\n{output[-5000:]}')
        return result.stdout

    rpc_directory = artifact / 'private' / 'rpc'
    run([sys.executable, 'scripts/init_rpc_certificates.py', str(rpc_directory), '--include-community', '--label-for-containers'], 'initialize RPC identities')
    env['SCDC_RPC_SECRET_DIR'] = str(rpc_directory)
    database_secrets = artifact / 'private' / 'identity-database'
    run([sys.executable, 'scripts/init_identity_database_secrets.py', str(database_secrets), '--label-for-containers'], 'initialize Identity database secrets')
    env['SCDC_IDENTITY_DB_SECRET_DIR'] = str(database_secrets)
    community_secrets = artifact / 'private' / 'community-database'
    key_file = artifact / 'private' / 'community.env'
    key_file.write_text('COMMUNITY_OPERATION_KEY=Z2F0ZXdheS10ZXN0LW9ubHkta2V5LWF0LWxlYXN0LTMyLWJ5dGVz\n')
    key_file.chmod(0o600)
    run([sys.executable, 'scripts/init_community_database_secrets.py', str(community_secrets), '--env-file', str(key_file), '--label-for-containers'], 'initialize Community database secrets')
    env['SCDC_COMMUNITY_DB_SECRET_DIR'] = str(community_secrets)
    messaging_secrets = artifact / 'private' / 'messaging-database'
    run([sys.executable, 'scripts/init_messaging_database_secrets.py', str(messaging_secrets), '--label-for-containers'], 'initialize Messaging database secrets')
    env['SCDC_MESSAGING_DB_SECRET_DIR'] = str(messaging_secrets)
    passed = False
    try:
        run(compose + ['config', '--quiet'], 'compose config')
        run(compose + ['build'], 'build')
        run(compose + ['up', '-d', 'postgres'], 'start postgres')
        run(compose + ['run', '--rm', '--no-deps', '--entrypoint', '/bin/sh', 'chat-service', '-c',
            'umask 077; if [ ! -s /app/messaging-keys/dm-local-v1.key ]; then '
            'head -c 32 /dev/urandom > /app/messaging-keys/dm-local-v1.key; fi; '
            'test "$(wc -c < /app/messaging-keys/dm-local-v1.key)" -ge 32'], 'initialize DM key')
        run(compose + ['up', '-d'], 'start gateway stack')
        opener = urllib.request.build_opener(urllib.request.ProxyHandler({}))
        for attempt in range(120):
            try:
                with opener.open(origin + '/api/v1/health', timeout=2) as response:
                    api_ready = response.status == 200
                with opener.open(origin + '/api/v1/health/identity/access', timeout=2) as response:
                    api_ready = api_ready and response.status == 200
                with opener.open(origin + '/api/v1/health/access', timeout=2) as response:
                    api_ready = api_ready and response.status == 200
                with opener.open(origin + '/api/v1/health/community/access', timeout=2) as response:
                    api_ready = api_ready and response.status == 200
                with opener.open(origin + '/health', timeout=2) as response:
                    sample = json.load(response)
                    if api_ready and response.status == 200 and sample.get('service') == 'sample-service' and sample.get('status') == 'healthy':
                        break
            except (OSError, urllib.error.URLError):
                pass
            time.sleep(0.5)
        else:
            raise RuntimeError('API and sample service did not become reachable through the gateway')
        run(compose + ['exec', '-T', 'web-client', 'nginx', '-t'], 'nginx syntax')
        run(compose + ['exec', '-T', 'web-client', 'nginx', '-v'], 'nginx version')
        run(compose + ['ps', '--format', 'json'], 'containers')
        env.update(SCDC_E2E_URL=origin, SCDC_E2E_DATABASE='scdc_community_gateway_test', DM_WEB_URL=origin)
        for browser_project in args.projects:
            if browser_project == 'identity':
                container_id = run(compose + ['ps', '-q', 'identity-postgres'], 'locate identity test database').strip()
                env['SCDC_IDENTITY_TEST_CONTAINER'] = run(
                    [args.engine, 'inspect', container_id, '--format', '{{.Name}}'], 'name identity test database').strip().lstrip('/')
            if browser_project == 'dm-mvp':
                env.update(DM_MVP_RUN='cm'+uuid.uuid4().hex[:8], DM_MVP_ENGINE=args.engine,
                           PGHOST='127.0.0.1', PGDATABASE='scdc_gateway_test')
                for service, key in [('postgres', 'DM_MVP_PG_CONTAINER'), ('identity-postgres', 'DM_MVP_IDENTITY_PG_CONTAINER')]:
                    container_id = run(compose + ['ps', '-q', service], 'locate ' + service).strip()
                    # Inspect only a public container name, never its environment/secrets.
                    env[key] = run([args.engine, 'inspect', container_id, '--format', '{{.Name}}'], 'name ' + service).strip().lstrip('/')
                for action in ['Setup', 'Fixtures']:
                    run([sys.executable, 'scripts/dm-acceptance/mvp-local.py', '-Action', action, '-Run', env['DM_MVP_RUN']], 'DM MVP ' + action)
            # Invoke the locked Playwright CLI directly. Windows npm.cmd needs a shell.
            command = ['node', 'node_modules/@playwright/test/cli.js', 'test', '--project', browser_project]
            if browser_project == 'gateway' and args.gateway_grep:
                command += ['--grep', args.gateway_grep]
            run(command, 'browser ' + browser_project, timeout=1200, cwd=ROOT / 'clients/WebClient')
        passed = True
    finally:
        try:
            run(compose + ['logs', '--no-color', '--tail', '200'], 'container logs', timeout=30)
        finally:
            if not args.keep:
                run(compose + ['down', '--volumes', '--remove-orphans'], 'cleanup test stack', timeout=90)
            (artifact / 'result.json').write_text(json.dumps({
                'project': project, 'engine': args.engine, 'gateway': origin,
                'database': 'scdc_gateway_test', 'passed': passed, 'kept': args.keep,
                'sample_health': origin + '/health',
            }, indent=2) + '\n')
            print(f'Evidence: {artifact.relative_to(ROOT)}', flush=True)
    return 0


if __name__ == '__main__':
    raise SystemExit(main())
