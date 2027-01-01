import assert from 'node:assert/strict';
import { once } from 'node:events';
import { createServer } from 'node:http';
import test from 'node:test';
import WebSocket from 'ws';
import config, { gatewayProxy } from '../vite.config.js';
import { startProxy } from './gatewayProxy.js';

test('Vite uses a dedicated port and one gateway for all services', () => {
  assert.equal(config.server.port, 5173);
  assert.equal(config.server.strictPort, true);
  const target = 'http://127.0.0.1:3000';
  assert.deepEqual(gatewayProxy(), { '/api': target, '/hubs': { target, ws: true }, '/swagger': target });
});

test('Vite forwards refresh cookies, API paths and both Hub upgrades', { timeout: 15000 }, async t => {
  const gateway = createServer((request, response) => {
    if (request.url === '/api/v1/auth/login') {
      response.setHeader('Set-Cookie', 'session=test; HttpOnly; Path=/api/v1/auth; SameSite=Strict');
    }
    response.end(JSON.stringify({ url: request.url, cookie: request.headers.cookie,
      transport: request.headers['x-scdc-token-transport'] }));
  });
  const hubs = new WebSocket.Server({ server: gateway });
  hubs.on('connection', (socket, request) => socket.send(request.url));
  gateway.listen(0, '127.0.0.1');
  await once(gateway, 'listening');
  t.after(() => { hubs.close(); gateway.close(); });
  const proxy = await startProxy(`http://127.0.0.1:${gateway.address().port}`);
  t.after(() => proxy.close());
  const post = (path, headers) => fetch(new URL(path, proxy.url), { method: 'POST', headers });
  const login = await post('/api/v1/auth/login');
  const cookie = login.headers.get('set-cookie');
  assert.match(cookie, /HttpOnly/);
  await login.text();
  const refresh = await post('/api/v1/auth/refresh', { Cookie: cookie.split(';')[0], 'X-SCDC-Token-Transport': 'cookie' });
  assert.deepEqual(await refresh.json(), { url: '/api/v1/auth/refresh', cookie: 'session=test', transport: 'cookie' });
  for (const path of ['/api/v1/servers', '/api/v1/servers/a/channels/b/messages?limit=2', '/api/v1/media/state']) {
    const response = await fetch(new URL(path, proxy.url));
    assert.equal((await response.json()).url, path);
  }
  for (const path of ['/hubs/chat', '/hubs/media']) {
    const socket = new WebSocket(new URL(path, proxy.url.replace('http:', 'ws:')));
    try {
      const [message] = await once(socket, 'message');
      assert.equal(message.toString(), path);
    } finally { socket.close(); }
  }
});
