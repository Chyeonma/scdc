import { test, expect } from '@playwright/test';
import { account, fixtureToken, password, sessionKey, sql } from './identity/fixtures.js';
const changed = 'ChangedIdentity!2026';

async function verified(request) {
  const actor = await account(request), token = await fixtureToken(actor);
  expect((await request.post('/api/v1/auth/verify-email', { data: { token } })).status()).toBe(204);
  return actor;
}
async function resetToken(request, actor) {
  const response = await request.post('/api/v1/auth/forgot-password', { data: { email: actor.email } });
  expect(response.status()).toBe(202);
  expect((await response.json()).developmentResetToken).toBeFalsy();
  return fixtureToken(actor, 2);
}
async function login(request, actor, value = password) {
  const response = await request.post('/api/v1/auth/login', { data: { login: actor.email, password: value } });
  expect(response.status()).toBe(200);
  return response.json();
}
async function open(page, token) {
  await page.goto('/auth/reset#token=' + token);
  await expect(page).toHaveURL(/\/auth\/reset$/);
  await expect(page.getByRole('heading', { name: 'Đặt lại mật khẩu' })).toBeVisible();
}
async function fill(page, value = changed, confirmation = value) {
  await page.locator('input[name="newPassword"]').fill(value);
  await page.locator('input[name="confirmPassword"]').fill(confirmation);
}
async function submit(page) {
  const response = page.waitForResponse(r => r.url().endsWith('/api/v1/auth/reset-password'));
  await page.getByRole('button', { name: 'Đặt lại mật khẩu', exact: true }).click();
  return response;
}
async function store(page, session) {
  await page.goto('/');
  await page.evaluate(({ key, value }) => localStorage.setItem(key, JSON.stringify(value)), { key: sessionKey, value: session });
}

for (const isVerified of [false, true]) {
  test(`reset uses the real API and keeps verification state (${isVerified ? 'verified' : 'pending'} account)`, async ({ page, request }) => {
    const actor = await account(request), verification = await fixtureToken(actor);
    if (isVerified) expect((await request.post('/api/v1/auth/verify-email', { data: { token: verification } })).status()).toBe(204);
    const previous = isVerified ? await login(request, actor) : null;
    const token = await resetToken(request, actor);
    if (previous) await store(page, previous);
    let calls = 0;
    page.on('request', r => { if (r.url().endsWith('/auth/reset-password')) calls++; });
    await open(page, token);
    expect(calls).toBe(0);
    expect(await page.evaluate(() => JSON.stringify([localStorage, sessionStorage]))).not.toContain(token);
    await fill(page);
    expect((await submit(page)).status()).toBe(204);
    await expect(page.getByRole('status')).toContainText('Mật khẩu đã được đặt lại');
    expect(calls).toBe(1);
    expect(await page.evaluate(key => localStorage.getItem(key), sessionKey)).toBeNull();
    expect((await request.post('/api/v1/auth/reset-password', { data: { token, newPassword: changed } })).status()).toBe(400);
    expect((await request.post('/api/v1/auth/login', { data: { login: actor.email, password } })).status()).toBe(401);
    if (previous) {
      expect((await request.get('/api/v1/users/me', { headers: { Authorization: `Bearer ${previous.accessToken}` } })).status()).toBe(401);
      expect((await request.post('/api/v1/auth/refresh', { data: { refreshToken: previous.refreshToken } })).status()).toBe(401);
    } else {
      expect((await request.post('/api/v1/auth/login', { data: { login: actor.email, password: changed } })).status()).toBe(403);
      expect((await request.post('/api/v1/auth/verify-email', { data: { token: verification } })).status()).toBe(204);
    }
    expect((await login(request, actor, changed)).user.emailVerified).toBe(true);
  });
}

test('password validation errors preserve the live token for a corrected submission', async ({ page, request }) => {
  const actor = await account(request), token = await resetToken(request, actor);
  await open(page, token);
  await fill(page, 'abcdefgh');
  expect((await submit(page)).status()).toBe(400);
  await expect(page.locator('input[name="newPassword"]')).toHaveAttribute('aria-invalid', 'true');
  await fill(page);
  expect((await submit(page)).status()).toBe(204);
});

test('confirmation mismatch does not submit or consume the token', async ({ page, request }) => {
  const token = await resetToken(request, await account(request));
  let calls = 0;
  page.on('request', r => { if (r.url().endsWith('/auth/reset-password')) calls++; });
  await open(page, token); await fill(page, changed, 'DifferentIdentity!2026');
  await page.getByRole('button', { name: 'Đặt lại mật khẩu', exact: true }).click();
  await expect(page.getByRole('alert')).toContainText('không khớp'); expect(calls).toBe(0);
  await fill(page); expect((await submit(page)).status()).toBe(204);
});

for (const reason of ['wrong-purpose', 'expired', 'used', 'replaced']) {
  test(`reset rejects ${reason} links with the common recovery path`, async ({ page, request }) => {
    const actor = await account(request);
    const token = reason === 'wrong-purpose' ? await fixtureToken(actor) : await resetToken(request, actor);
    if (reason === 'expired') await sql(`UPDATE identity.account_tokens SET created_at=now()-interval '31 minutes', expires_at=now()-interval '1 second' WHERE user_id='${actor.id}' AND purpose=2;`);
    if (reason === 'used') expect((await request.post('/api/v1/auth/reset-password', { data: { token, newPassword: changed } })).status()).toBe(204);
    if (reason === 'replaced') await fixtureToken(actor, 2);
    await open(page, token); await fill(page);
    expect((await submit(page)).status()).toBe(400);
    await expect(page.getByRole('alert')).toContainText('Liên kết không còn sử dụng được');
    await page.getByRole('button', { name: 'Yêu cầu liên kết đặt lại mới' }).click();
    await expect(page.getByRole('heading', { name: 'Khôi phục mật khẩu' })).toBeVisible();
    if (reason === 'wrong-purpose') expect((await request.post('/api/v1/auth/verify-email', { data: { token } })).status()).toBe(204);
  });
}

for (const status of [202, 503]) {
  test(`reset ${status} is not reported as completed, clears no session and is never automatically retried`, async ({ page, request }) => {
    const actor = await verified(request), session = await login(request, actor), token = await resetToken(request, actor);
    await store(page, session);
    let calls = 0;
    await page.route('**/api/v1/auth/reset-password', route => {
      calls++;
      return route.fulfill({ status, json: status === 202 ? { phase: 'fencing', operationId: 'synthetic-pending-operation' } : { errorCode: 'ACCESS_CHECK_UNAVAILABLE' } });
    });
    await open(page, token); await fill(page); await submit(page);
    await expect(page.getByText(status === 202 ? /Chưa xác nhận đặt lại/ : /Chưa xác định được kết quả đặt lại/)).toBeVisible();
    await expect(page.getByRole('button', { name: 'Đặt lại mật khẩu', exact: true })).toHaveCount(0);
    expect(await page.evaluate(key => JSON.parse(localStorage.getItem(key)).refreshToken, sessionKey)).toBe(session.refreshToken);
    expect(calls).toBe(1);
  });
}

test('reset to the current password still revokes the existing session and consumes the token', async ({ page, request }) => {
  const actor = await verified(request), previous = await login(request, actor), token = await resetToken(request, actor);
  await store(page, previous); await open(page, token); await fill(page, password);
  expect((await submit(page)).status()).toBe(204);
  expect((await request.post('/api/v1/auth/refresh', { data: { refreshToken: previous.refreshToken } })).status()).toBe(401);
  expect((await login(request, actor)).user.id).toBe(actor.id);
});

test('a delayed successful reset cannot erase a fresh login for the same account', async ({ page, request }) => {
  const actor = await verified(request), previous = await login(request, actor), token = await resetToken(request, actor);
  await store(page, previous);
  let release, started;
  const held = new Promise(resolve => { release = resolve; });
  const waiting = new Promise(resolve => { started = resolve; });
  await page.route('**/api/v1/auth/reset-password', async route => {
    const response = await route.fetch(); started(); await held; await route.fulfill({ response });
  });
  await open(page, token); await fill(page);
  await page.getByRole('button', { name: 'Đặt lại mật khẩu', exact: true }).click();
  await waiting;
  try {
    const fresh = await login(request, actor, changed);
    await page.evaluate(({ key, value }) => { localStorage.setItem(key, JSON.stringify(value)); window.dispatchEvent(new StorageEvent('storage', { key })); }, { key: sessionKey, value: fresh });
    release();
    await expect(page.getByRole('status')).toContainText('Mật khẩu đã được đặt lại');
    expect(await page.evaluate(key => JSON.parse(localStorage.getItem(key)).refreshToken, sessionKey)).toBe(fresh.refreshToken);
  } finally { release(); }
});
