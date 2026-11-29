import { test, expect } from '@playwright/test';
import { verifiedAccount, sessionFor, headers, signIn, sessionKey, sql } from './identity/fixtures.js';
const nextPassword = 'SecurityChanged!2026';
const sessionId = auth => JSON.parse(Buffer.from(auth.accessToken.split('.')[1], 'base64url')).sid;

async function setup(page, request) {
  const actor = await verifiedAccount(request);
  await signIn(page, actor);
  const own = await page.evaluate(key => JSON.parse(localStorage.getItem(key)), sessionKey);
  const other = await sessionFor(request, actor);
  await page.getByRole('button', { name: 'Cài đặt tài khoản', exact: true }).click();
  return { actor, own, other, dialog: page.getByRole('dialog', { name: 'Cài đặt tài khoản' }) };
}
async function sessions(page) {
  await page.getByRole('button', { name: /Phiên đăng nhập/ }).click();
  await expect(page.locator('.session-card')).toHaveCount(2);
}
const card = (page, auth) => page.locator(`[data-session-id="${sessionId(auth)}"]`);
async function fillPassword(page, current, next) {
  await page.getByRole('button', { name: /Bảo mật & Mật khẩu/ }).click();
  await page.locator('input[name="currentPassword"]').fill(current);
  await page.locator('input[name="newPassword"]').fill(next);
  await page.locator('input[name="confirmPassword"]').fill(next);
}
async function postPassword(page) {
  const response = page.waitForResponse(r => r.url().endsWith('/api/v1/auth/change-password'));
  await page.getByRole('button', { name: 'Cập nhật mật khẩu', exact: true }).click();
  return response;
}
async function status(request, auth) { return (await request.get('/api/v1/users/me', { headers: headers(auth) })).status(); }

test('changing password signs out the client and shared tabs and revokes old server credentials', async ({ page, request }) => {
  const { actor, own, other } = await setup(page, request);
  const shared = await page.context().newPage(); await shared.goto('/');
  await expect(shared.getByRole('button', { name: 'Cài đặt tài khoản', exact: true })).toBeVisible();
  await fillPassword(page, actor.password, nextPassword);
  expect((await postPassword(page)).status()).toBe(204);
  await expect(page.locator('input[name="login"]')).toBeVisible();
  await expect(shared.locator('input[name="login"]')).toBeVisible();
  await expect(page.getByRole('status')).toContainText('Mật khẩu đã được đổi');
  expect(await status(request, own)).toBe(401); expect(await status(request, other)).toBe(401);
  expect((await request.post('/api/v1/auth/refresh', { data: { refreshToken: own.refreshToken } })).status()).toBe(401);
  expect((await request.post('/api/v1/auth/login', { data: { login: actor.email, password: nextPassword } })).status()).toBe(200);
});

test('wrong current password and unchanged password preserve the client and server session', async ({ page, request }) => {
  const { actor, own } = await setup(page, request);
  await fillPassword(page, 'IncorrectIdentity!2026', nextPassword);
  expect((await postPassword(page)).status()).toBe(400);
  await expect(page.getByRole('dialog').getByRole('alert')).toBeVisible();
  await fillPassword(page, actor.password, actor.password);
  expect((await postPassword(page)).status()).toBe(400);
  expect(await status(request, own)).toBe(200);
  expect(await page.evaluate(key => JSON.parse(localStorage.getItem(key)).refreshToken, sessionKey)).toBe(own.refreshToken);
});

test('another session remains listed until confirmed and disappears after the real revocation', async ({ page, request }) => {
  const { own, other } = await setup(page, request); await sessions(page);
  let release, started;
  const held = new Promise(resolve => { release = resolve; }), waiting = new Promise(resolve => { started = resolve; });
  await page.route(`**/api/v1/auth/sessions/${sessionId(other)}`, async route => {
    const response = await route.fetch(); started(); await held; await route.fulfill({ response });
  });
  const response = page.waitForResponse(r => r.url().endsWith('/auth/sessions/' + sessionId(other)));
  await card(page, other).getByRole('button', { name: 'Thu hồi', exact: true }).click(); await waiting;
  try { await expect(card(page, other)).toBeVisible(); }
  finally { release(); }
  expect((await response).status()).toBe(204);
  await expect(card(page, other)).toHaveCount(0);
  expect(await status(request, other)).toBe(401); expect(await status(request, own)).toBe(200);
});

test('the current session has an explicit revoke action and does not revoke another device', async ({ page, request }) => {
  const { own, other } = await setup(page, request); await sessions(page);
  await card(page, own).getByRole('button', { name: 'Đăng xuất phiên này', exact: true }).click();
  await expect(page.locator('input[name="login"]')).toBeVisible();
  expect(await status(request, own)).toBe(401); expect(await status(request, other)).toBe(200);
});

test('an accepted revocation retains the row and resolves by GET status without another mutation', async ({ page, request }) => {
  const { actor, other } = await setup(page, request); await sessions(page);
  let deletes = 0;
  await page.route(`**/api/v1/auth/sessions/${sessionId(other)}`, async route => {
    deletes++; expect((await route.fetch()).status()).toBe(204);
    const operationId = await sql(`SELECT operation_id FROM identity.access_changes WHERE user_id='${actor.id}' ORDER BY created_at DESC LIMIT 1;`);
    await route.fulfill({ status: 202, json: { operationId, phase: 'fencing' } });
  });
  await card(page, other).getByRole('button', { name: 'Thu hồi', exact: true }).click();
  await expect(page.getByText('Yêu cầu đang được xử lý. Chưa xác nhận hoàn tất.')).toBeVisible();
  await expect(card(page, other)).toBeVisible();
  await page.getByRole('button', { name: /Hồ sơ của tôi/ }).click();
  await page.getByRole('button', { name: /Phiên đăng nhập/ }).click();
  await expect(page.getByRole('button', { name: 'Đăng xuất tất cả thiết bị' })).toBeDisabled();
  await page.getByRole('button', { name: 'Kiểm tra kết quả' }).click();
  await expect(page.getByRole('button', { name: 'Kiểm tra kết quả' })).toHaveCount(0);
  await expect(card(page, other)).toHaveCount(0); expect(deletes).toBe(1);
});

test('unknown revocation result does not remove the row, clear the session or automatically resend', async ({ page, request }) => {
  const { own, other } = await setup(page, request); await sessions(page);
  let calls = 0;
  await page.route(`**/api/v1/auth/sessions/${sessionId(other)}`, route => { calls++; return route.fulfill({ status: 503, json: { errorCode: 'ACCESS_CHECK_UNAVAILABLE' } }); });
  await card(page, other).getByRole('button', { name: 'Thu hồi', exact: true }).click();
  await expect(page.getByText(/Chưa xác định được kết quả yêu cầu/)).toBeVisible();
  await expect(card(page, other)).toBeVisible();
  await page.getByRole('button', { name: 'Kiểm tra kết quả' }).click();
  await expect(page.getByRole('dialog').getByRole('alert')).toContainText('Chưa xác nhận phiên');
  expect(calls).toBe(1); expect(await status(request, own)).toBe(200); expect(await status(request, other)).toBe(200);
  expect(await page.evaluate(key => JSON.parse(localStorage.getItem(key)).refreshToken, sessionKey)).toBe(own.refreshToken);
});

test('logout all ends existing sessions and clears shared tabs', async ({ page, request }) => {
  const { own, other } = await setup(page, request); await sessions(page);
  const shared = await page.context().newPage(); await shared.goto('/');
  page.once('dialog', dialog => dialog.accept());
  await page.getByRole('button', { name: 'Đăng xuất tất cả thiết bị' }).click();
  await expect(page.locator('input[name="login"]')).toBeVisible(); await expect(shared.locator('input[name="login"]')).toBeVisible();
  expect(await status(request, own)).toBe(401); expect(await status(request, other)).toBe(401);
});

test('logout-all 503 remains uncertain; an explicit local logout ends only this session', async ({ page, request }) => {
  const { own, other } = await setup(page, request); await sessions(page);
  let calls = 0;
  await page.route('**/api/v1/auth/logout-all', route => { calls++; return route.fulfill({ status: 503, json: {} }); });
  page.once('dialog', dialog => dialog.accept());
  await page.getByRole('button', { name: 'Đăng xuất tất cả thiết bị' }).click();
  await expect(page.getByText(/Chưa xác định được kết quả yêu cầu/)).toBeVisible();
  expect(await page.evaluate(key => JSON.parse(localStorage.getItem(key)).refreshToken, sessionKey)).toBe(own.refreshToken);
  expect(calls).toBe(1);
  await page.getByRole('button', { name: /🚪 Đăng xuất/ }).click();
  await expect(page.locator('input[name="login"]')).toBeVisible();
  expect(await status(request, own)).toBe(401); expect(await status(request, other)).toBe(200);
});

test('a session belonging to another user cannot be revoked', async ({ request }) => {
  const a = await sessionFor(request, await verifiedAccount(request)), b = await sessionFor(request, await verifiedAccount(request));
  expect((await request.delete('/api/v1/auth/sessions/' + sessionId(b), { headers: headers(a) })).status()).toBe(404);
  expect(await status(request, a)).toBe(200); expect(await status(request, b)).toBe(200);
});

test('session-list failure retains existing rows and allows a read retry', async ({ page, request }) => {
  const { own, other } = await setup(page, request); await sessions(page);
  await page.route('**/api/v1/auth/sessions', route => route.fulfill({ status: 503, json: {} }));
  await page.getByRole('button', { name: 'Tải lại phiên' }).click();
  await expect(page.getByRole('dialog').getByRole('alert')).toContainText('Không tải được');
  await expect(card(page, own)).toBeVisible(); await expect(card(page, other)).toBeVisible();
  await page.unroute('**/api/v1/auth/sessions');
  await page.getByRole('button', { name: 'Thử lại', exact: true }).click();
  await expect(page.getByRole('dialog').getByRole('alert')).toHaveCount(0);
});

test('a delayed old session list cannot restore a confirmed revoked row', async ({ page, request }) => {
  const { other } = await setup(page, request); await sessions(page);
  let release, started, reads = 0;
  const held = new Promise(resolve => { release = resolve; }), waiting = new Promise(resolve => { started = resolve; });
  await page.route('**/api/v1/auth/sessions', async route => {
    if (++reads > 1) return route.continue();
    const response = await route.fetch(); started(); await held; await route.fulfill({ response });
  });
  const old = page.waitForResponse(r => r.url().endsWith('/api/v1/auth/sessions'));
  await page.getByRole('button', { name: 'Tải lại phiên' }).click(); await waiting;
  try {
    await card(page, other).getByRole('button', { name: 'Thu hồi', exact: true }).click();
    await expect(card(page, other)).toHaveCount(0);
  } finally { release(); }
  await old; await expect(card(page, other)).toHaveCount(0);
});

test('a stale current-session badge cannot log out a newer login of the same account', async ({ page, request }) => {
  const { actor, own } = await setup(page, request); await sessions(page);
  const fresh = await sessionFor(request, actor);
  await page.evaluate(({ key, value }) => { localStorage.setItem(key, JSON.stringify(value)); window.dispatchEvent(new StorageEvent('storage', { key })); }, { key: sessionKey, value: fresh });
  await card(page, own).getByRole('button', { name: 'Đăng xuất phiên này', exact: true }).click();
  await expect(card(page, own)).toHaveCount(0);
  await expect(card(page, fresh)).toBeVisible();
  expect(await page.evaluate(key => JSON.parse(localStorage.getItem(key)).refreshToken, sessionKey)).toBe(fresh.refreshToken);
  expect(await status(request, own)).toBe(401); expect(await status(request, fresh)).toBe(200);
});
