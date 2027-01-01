#!/usr/bin/env python3
"""Verify old HTTP cursors, send receipts and history after an isolated Messaging DB cutover."""
import argparse
from datetime import datetime, timezone
import json
import os
from pathlib import Path
import socket
import subprocess
import sys
import time
import urllib.error
import urllib.parse
import urllib.request
import uuid

ROOT = Path(__file__).resolve().parents[1]


def available_port():
    with socket.socket() as listener:
        listener.bind(('127.0.0.1', 0))
        return listener.getsockname()[1]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--engine', choices=('docker', 'podman'), default='docker')
    args = parser.parse_args()
    os.umask(0o077)
    project = 'scdc-messaging-cutover-' + datetime.now(timezone.utc).strftime('%Y%m%d%H%M%S') + '-' + str(os.getpid())
    artifact = ROOT / 'artifacts/messaging-cutover' / project
    artifact.mkdir(parents=True, mode=0o700)
    private = artifact / 'private'
    private.mkdir(mode=0o700)
    http_port, database_port = available_port(), available_port()
    env = dict(os.environ, GATEWAY_WEB_PORT=str(http_port), MESSAGING_TRANSFER_TEST_PORT=str(database_port),
               GATEWAY_IDENTITY_DEVELOPMENT_TOKENS='true',
               IDENTITY_DB_PASSWORD='scdc_identity_dev', COMMUNITY_DB_PASSWORD='scdc_community_dev',
               MESSAGING_DB_PASSWORD='scdc_messaging_dev')
    # Never borrow runtime credentials from the caller's actual environment.
    community_env = private / 'community.env'
    community_env.write_text('COMMUNITY_OPERATION_KEY=Z2F0ZXdheS10ZXN0LW9ubHkta2V5LWF0LWxlYXN0LTMyLWJ5dGVz\n')
    compose = [args.engine, 'compose', '-p', project, '-f', str(ROOT / 'tests/compose/compose.gateway-test.yaml')]
    before = compose + ['-f', str(ROOT / 'tests/compose/compose.messaging-source-test.yaml')]
    checks = {}
    passed = False

    def run(command, label, timeout=600):
        print(label, flush=True)
        done = subprocess.run(command, cwd=ROOT, env=env, text=True, capture_output=True, timeout=timeout)
        (private / (label + '.log')).write_text(done.stdout + done.stderr)
        if done.returncode:
            raise RuntimeError(label + ' failed; inspect private evidence')
        return done.stdout.strip()

    for script, directory, variable in [
        ('init_rpc_certificates.py', 'rpc', 'SCDC_RPC_SECRET_DIR'),
        ('init_identity_database_secrets.py', 'identity-database', 'SCDC_IDENTITY_DB_SECRET_DIR'),
        ('init_community_database_secrets.py', 'community-database', 'SCDC_COMMUNITY_DB_SECRET_DIR'),
        ('init_messaging_database_secrets.py', 'messaging-database', 'SCDC_MESSAGING_DB_SECRET_DIR'),
    ]:
        folder = private / directory
        command = [sys.executable, str(ROOT / 'scripts' / script), str(folder), '--label-for-containers']
        if script == 'init_rpc_certificates.py': command += ['--include-community']
        if script == 'init_community_database_secrets.py': command += ['--env-file', str(community_env)]
        run(command, 'initialize-' + directory)
        env[variable] = str(folder)

    origin = 'http://127.0.0.1:' + str(http_port)
    opener = urllib.request.build_opener(urllib.request.ProxyHandler({}))

    def api(method, path, body=None, auth=None, expected=200):
        request = urllib.request.Request(origin + '/api/v1' + path, method=method,
            data=json.dumps(body).encode() if body is not None else None,
            headers={'Content-Type': 'application/json'} | ({'Authorization': 'Bearer ' + auth['accessToken']} if auth else {}))
        try:
            with opener.open(request, timeout=10) as response:
                status, raw = response.status, response.read()
        except urllib.error.HTTPError as error:
            status, raw = error.code, error.read()
        if status != expected:
            (private / 'api-error.json').write_bytes(raw)
            raise RuntimeError(f'{method} {path.split("?")[0]} returned {status}, expected {expected}')
        return json.loads(raw) if raw else None

    def ready():
        deadline = time.monotonic() + 90
        while time.monotonic() < deadline:
            try:
                for path in ['/health', '/health/access', '/health/identity/access', '/health/community/access']:
                    api('GET', path)
                return
            except (OSError, RuntimeError):
                time.sleep(.5)
        raise RuntimeError('Test stack did not become ready')

    try:
        run(before + ['config', '--quiet'], 'source-config')
        run(before + ['build'], 'build')
        run(before + ['up', '-d', 'postgres'], 'source-postgres')
        run(before + ['run', '--rm', '--no-deps', '--entrypoint', '/bin/sh', 'chat-service', '-ec',
            'umask 077; head -c 32 /dev/urandom > /app/messaging-keys/dm-local-v1.key'], 'source-fingerprint-key')
        run(before + ['up', '-d'], 'source-start')
        ready()
        actors = []
        for suffix in ['a', 'b', 'c']:
            username = 'cutover_' + uuid.uuid4().hex[:12] + suffix
            password = 'Cutover!Test2026'
            created = api('POST', '/auth/register', dict(username=username, displayName=username,
                email=username + '@example.test', password=password), expected=201)
            api('POST', '/auth/verify-email', {'token': created['developmentVerificationToken']}, expected=204)
            actors.append(api('POST', '/auth/login', {'login': username, 'password': password}))
        a, b, c = actors
        conversations = [api('POST', '/direct-conversations', {'peerUserId': peer['user']['id']}, a) for peer in [b, c]]
        messages = '/direct-conversations/' + conversations[0]['id'] + '/messages'
        commands = [dict(clientMessageId=str(uuid.uuid4()), content='Before transfer ' + str(i)) for i in range(3)]
        saved = [api('POST', messages, command, a) for command in commands]
        history = api('GET', messages + '?limit=1', auth=a)
        inbox = api('GET', '/direct-conversations?limit=1', auth=a)
        assert history['nextCursor'] and inbox['nextCursor']
        group = api('POST', '/group-conversations', dict(id=str(uuid.uuid4()), name='Retained group', memberIds=[b['user']['id'], c['user']['id']]), a)
        group_path = '/group-conversations/' + group['id'] + '/messages'
        parent = api('POST', group_path, dict(clientMessageId=str(uuid.uuid4()), content='Group before transfer'), b)
        reply_command = dict(clientMessageId=str(uuid.uuid4()), content='Retained reply', replyToMessageId=parent['id'])
        reply = api('POST', group_path, reply_command, a)
        api('PUT', group_path + '/' + parent['id'] + '/like', auth=c)
        (private / 'continuity.json').write_text(json.dumps(dict(actors=actors, history=history, inbox=inbox, saved=saved)))
        # Stop and drain every writer before invoking the same guarded operator path.
        run(before + ['stop', 'web-client', 'identity-service', 'community-service', 'chat-service'], 'stop-writers')
        run(compose + ['run', '--rm', '--no-deps', 'messaging-database-init'], 'empty-target')
        source_container = run(compose + ['ps', '-q', 'postgres'], 'source-container')
        source_db = 'scdc_gateway_test'
        target_db = 'scdc_messaging_gateway_test'
        env['ConnectionStrings__TransferSource'] = f'Host=127.0.0.1;Port={database_port};Database={source_db};Username=scdc_gateway_test;Password=gateway-test-only;Pooling=false'
        env['ConnectionStrings__TransferTarget'] = f'Host=127.0.0.1;Port={database_port};Database={target_db};Username=scdc_gateway_test;Password=gateway-test-only;Pooling=false'
        run(['dotnet', str(ROOT / 'tools/SCDC.DbMigrator/bin/Release/net10.0/SCDC.DbMigrator.dll'), 'messaging-transfer',
            '--engine', args.engine, '--source-container', source_container, '--target-container', source_container,
            '--artifact-directory', str(private / 'transfer'), '--quiesced'], 'guarded-transfer')
        source_manifest = json.loads((private / 'transfer/source.json').read_text())
        assert source_manifest == json.loads((private / 'transfer/target.json').read_text())
        checks['complete_manifest_equal'] = True
        run(compose + ['up', '-d'], 'target-start')
        ready()
        old_page = api('GET', messages + '?limit=1&before=' + urllib.parse.quote(history['nextCursor']), auth=a)
        assert old_page['items'][0]['id'] == saved[1]['id']
        old_inbox = api('GET', '/direct-conversations?limit=1&cursor=' + urllib.parse.quote(inbox['nextCursor']), auth=a)
        assert old_inbox['items'] and old_inbox['items'][0]['id'] != inbox['items'][0]['id']
        for command, original in zip(commands, saved):
            replay = api('POST', messages, command, a)
            assert replay['id'] == original['id'] and replay['version'] == original['version'] and replay['sequence'] == original['sequence']
        replay = api('POST', group_path, reply_command, a)
        assert replay['id'] == reply['id'] and replay['reply']['id'] == parent['id']
        group_history = api('GET', group_path, auth=c)
        assert group_history['items'][0]['likes'] == dict(count=1, likedByMe=True)
        checks.update(old_history_cursor=True, old_inbox_cursor=True, old_jwt_session=True, retained_send_fingerprints=True,
                      group_reply_and_likes=True, unchanged_old_message_ids_versions_sequences=True)
        passed = True
        print('Messaging cutover: old cursors, sessions, fingerprints, DM and group history survived.', flush=True)
    finally:
        try:
            run(compose + ['logs', '--no-color', '--tail', '100'], 'container-logs', timeout=30)
        finally:
            run(compose + ['down', '-v', '--remove-orphans'], 'cleanup', timeout=90)
            (artifact / 'result.json').write_text(json.dumps(dict(passed=passed, checks=checks), indent=2) + '\n')
        print('Evidence:', artifact.relative_to(ROOT), flush=True)


if __name__ == '__main__':
    main()
