import { createHash, randomBytes, randomUUID } from 'node:crypto';
import { spawn } from 'node:child_process';
import { expect } from '@playwright/test';

export const password = 'IdentityBrowser!Test2026';
export const sessionKey = 'scdc.chat.session.v1';
const project = process.env.SCDC_GATEWAY_PROJECT;
const container = process.env.SCDC_IDENTITY_TEST_CONTAINER;
const engine = process.env.SCDC_GATEWAY_ENGINE;

// Test-only fixture injection. The live API has Development tokens disabled;
// SMTP is disabled and no mailbox is read. This does not claim email delivery.
export async function sql(query) {
  if (!/^scdc-gateway-[a-z0-9-]+$/.test(project || '') || !container?.startsWith(project)
      || !['docker', 'podman'].includes(engine) || process.env.GATEWAY_IDENTITY_DEVELOPMENT_TOKENS !== 'false') {
    throw new Error('Refusing Identity fixture access outside the isolated test stack.');
  }
  return new Promise((resolve, reject) => {
    const child = spawn(engine, ['exec', '-i', container, 'psql', '-XqAt', '-U', 'scdc_identity_admin',
      '-d', 'scdc_identity_gateway_test', '-v', 'ON_ERROR_STOP=1'], { stdio: ['pipe', 'pipe', 'pipe'] });
    let output = '';
    child.stdout.on('data', bytes => { output += bytes; });
    child.stderr.resume();
    child.on('error', () => reject(new Error('Identity fixture process failed.')));
    child.on('close', code => code === 0 ? resolve(output.trim()) : reject(new Error('Identity fixture SQL failed.')));
    child.stdin.end(query);
  });
}

export function registration() {
  const username = 'id_' + randomUUID().replaceAll('-', '').slice(0, 18);
  return { username, displayName: 'Người thử Identity', email: `${username}@example.test`, password };
}

export async function account(request) {
  const actor = registration();
  const response = await request.post('/api/v1/auth/register', { data: actor });
  expect(response.status()).toBe(201);
  const data = await response.json();
  expect(data.developmentVerificationToken).toBeFalsy();
  return { ...actor, id: data.userId };
}

export async function fixtureToken(actor, purpose = 1) {
  if (!/^[a-f0-9-]{36}$/i.test(actor.id)) throw new Error('Invalid fixture account ID.');
  if (![1, 2].includes(purpose)) throw new Error('Invalid fixture token purpose.');
  const raw = randomBytes(48).toString('base64url');
  const hash = createHash('sha256').update(raw).digest('hex');
  const count = await sql(`WITH changed AS (
    UPDATE identity.account_tokens SET token_hash='${hash}'
    WHERE id=(SELECT active_token_id FROM identity.account_token_policies
      WHERE user_id='${actor.id}' AND purpose=${purpose}) AND consumed_at IS NULL
    RETURNING id) SELECT count(*) FROM changed;`);
  expect(count).toBe('1');
  return raw;
}

export async function signIn(page, actor) {
  await page.goto('/');
  await page.locator('input[name="login"]').fill(actor.email);
  await page.locator('input[name="password"]').fill(actor.password);
  await page.locator('.auth-form').getByRole('button', { name: 'Đăng nhập', exact: true }).click();
  await expect(page.getByRole('button', { name: 'Cài đặt tài khoản', exact: true })).toBeVisible();
}

export async function verifiedAccount(request) {
  const actor = await account(request), token = await fixtureToken(actor);
  expect((await request.post('/api/v1/auth/verify-email', { data: { token } })).status()).toBe(204);
  return actor;
}

export async function sessionFor(request, actor) {
  const response = await request.post('/api/v1/auth/login', { data: { login: actor.email, password: actor.password } });
  expect(response.status()).toBe(200);
  return response.json();
}

export const headers = auth => ({ Authorization: `Bearer ${auth.accessToken}` });
