import { test, expect } from '@playwright/test';
import { account, fixtureToken, registration, password, sql, sessionKey } from './identity/fixtures.js';

async function openLink(page, token) {
  const response = await page.goto('/auth/verify' + (token === undefined ? '' : `#token=${token}`));
  expect((response || await page.request.get('/auth/verify')).headers()['referrer-policy']).toBe('no-referrer');
  await expect(page).toHaveURL(/\/auth\/verify$/);
}

async function confirm(page) {
  const response = page.waitForResponse(r => r.url().endsWith('/api/v1/auth/verify-email'));
  await page.getByRole('button', { name: 'Xác minh', exact: true }).click();
  return response;
}

test('registration waits for email; real verification API is called only after explicit confirmation', async ({ page }) => {
  const actor = registration();
  let verifyCalls = 0;
  page.on('request', r => { if (r.url().endsWith('/auth/verify-email')) verifyCalls++; });
  await page.goto('/');
  await page.getByRole('button', { name: 'Đăng ký', exact: true }).click();
  for (const name of ['username', 'displayName', 'email', 'password']) await page.locator(`input[name="${name}"]`).fill(actor[name]);
  const registered = page.waitForResponse(r => r.url().endsWith('/api/v1/auth/register'));
  await page.getByRole('button', { name: 'Tạo tài khoản', exact: true }).click();
  const data = await (await registered).json();
  expect(data.developmentVerificationToken).toBeFalsy();
  actor.id = data.userId;
  await expect(page.getByRole('heading', { name: 'Kiểm tra email xác minh' })).toBeVisible();
  await expect(page.getByRole('button', { name: /Gửi lại sau/ })).toBeDisabled();
  expect(verifyCalls).toBe(0);
  const token = await fixtureToken(actor);
  await openLink(page, token);
  await expect(page.getByRole('button', { name: 'Xác minh', exact: true })).toBeVisible();
  expect(verifyCalls).toBe(0);
  expect(await page.evaluate(() => JSON.stringify([localStorage, sessionStorage]))).not.toContain(token);
  expect(await sql(`SELECT count(*) FROM identity.auth_sessions WHERE user_id='${actor.id}';`)).toBe('0');
  expect((await confirm(page)).status()).toBe(204);
  await expect(page.getByRole('status')).toContainText('Email đã được xác minh');
  expect(verifyCalls).toBe(1);
  expect(await page.evaluate(key => localStorage.getItem(key), sessionKey)).toBeNull();
  await page.locator('input[name="login"]').fill(actor.email);
  await page.locator('input[name="password"]').fill(password);
  const signedIn = page.waitForResponse(r => r.url().endsWith('/api/v1/auth/login'));
  await page.locator('.auth-form').getByRole('button', { name: 'Đăng nhập', exact: true }).click();
  expect((await signedIn).status()).toBe(200);
});

test('missing and malformed links never send a verification request', async ({ page }) => {
  let calls = 0;
  page.on('request', r => { if (r.url().endsWith('/auth/verify-email')) calls++; });
  for (const token of [undefined, 'short', 'x'.repeat(65) + '&token=duplicate']) {
    await openLink(page, token);
    await expect(page.getByRole('alert')).toContainText('Liên kết không còn sử dụng được');
    await expect(page.getByRole('button', { name: 'Xác minh', exact: true })).toHaveCount(0);
  }
  expect(calls).toBe(0);
});

for (const reason of ['expired', 'used', 'replaced']) {
  test(`${reason} links have the same invalid state and allow requesting a new link`, async ({ page, request }) => {
    const actor = await account(request), token = await fixtureToken(actor);
    if (reason === 'expired') await sql(`UPDATE identity.account_tokens SET created_at=now()-interval '31 minutes', expires_at=now()-interval '1 second' WHERE user_id='${actor.id}';`);
    if (reason === 'used') expect((await request.post('/api/v1/auth/verify-email', { data: { token } })).status()).toBe(204);
    if (reason === 'replaced') await fixtureToken(actor);
    await openLink(page, token);
    expect((await confirm(page)).status()).toBe(400);
    await expect(page.getByRole('alert')).toContainText('Liên kết không còn sử dụng được');
    await page.getByRole('button', { name: 'Yêu cầu lại email xác minh' }).click();
    await expect(page.getByRole('heading', { name: 'Kiểm tra email xác minh' })).toBeVisible();
  });
}

test('unverified login leads to verification or recovery; resending invalidates the old link and enforces a local cooldown', async ({ page, request }) => {
  const actor = await account(request), old = await fixtureToken(actor);
  await page.clock.install();
  await page.goto('/');
  await page.locator('input[name="login"]').fill(actor.email);
  await page.locator('input[name="password"]').fill(password);
  await page.locator('.auth-form').getByRole('button', { name: 'Đăng nhập', exact: true }).click();
  await expect(page.getByRole('heading', { name: 'Kiểm tra email xác minh' })).toBeVisible();
  await expect(page.locator('input[name="email"]')).toHaveValue(actor.email);
  await sql(`UPDATE identity.account_token_policies SET last_issued_at=now()-interval '61 seconds' WHERE user_id='${actor.id}';`);
  const sent = page.waitForResponse(r => r.url().endsWith('/api/v1/auth/resend-verification'));
  await page.getByRole('button', { name: 'Gửi lại email xác minh', exact: true }).click();
  expect((await sent).status()).toBe(202);
  await expect(page.getByRole('status')).toContainText('Nếu email đủ điều kiện');
  await expect(page.getByRole('button', { name: /Gửi lại sau/ })).toBeDisabled();
  expect((await request.post('/api/v1/auth/verify-email', { data: { token: old } })).status()).toBe(400);
  await page.clock.fastForward(61_000);
  await expect(page.getByRole('button', { name: 'Gửi lại email xác minh', exact: true })).toBeEnabled();
  await page.getByRole('button', { name: 'Khôi phục mật khẩu', exact: true }).click();
  await expect(page.getByRole('heading', { name: 'Khôi phục mật khẩu' })).toBeVisible();
});

test('unknown email receives the same accepted wording', async ({ page }) => {
  await openLink(page);
  await page.getByRole('button', { name: 'Yêu cầu lại email xác minh' }).click();
  await page.locator('input[name="email"]').fill(registration().email);
  await page.getByRole('button', { name: 'Gửi lại email xác minh', exact: true }).click();
  await expect(page.getByRole('status')).toContainText('Nếu email đủ điều kiện');
});

test('uncertain verification is not automatically repeated and retains a deliberate retry', async ({ page, request }) => {
  const actor = await account(request), token = await fixtureToken(actor);
  let calls = 0;
  await page.route('**/api/v1/auth/verify-email', route => { calls++; return route.abort('failed'); });
  await openLink(page, token);
  await page.getByRole('button', { name: 'Xác minh', exact: true }).click();
  await expect(page.getByRole('alert')).toContainText('Chưa xác định được kết quả');
  expect(calls).toBe(1);
  await page.unroute('**/api/v1/auth/verify-email');
  expect((await confirm(page)).status()).toBe(204);
});

test('a new link in the same tab replaces the prior flow and ignores its late completion', async ({ page, request }) => {
  const first = await account(request), second = await account(request);
  const token1 = await fixtureToken(first), token2 = await fixtureToken(second);
  let release;
  const held = new Promise(resolve => { release = resolve; });
  let started;
  const waiting = new Promise(resolve => { started = resolve; });
  await page.route('**/api/v1/auth/verify-email', async route => {
    if (route.request().postDataJSON().token !== token1) return route.continue();
    const response = await route.fetch();
    started(); await held;
    await route.fulfill({ response });
  });
  await openLink(page, token1);
  await page.getByRole('button', { name: 'Xác minh', exact: true }).click();
  await waiting;
  await openLink(page, token2);
  release();
  await expect(page.getByRole('heading', { name: 'Xác minh email' })).toBeVisible();
  await expect(page.getByRole('button', { name: 'Xác minh', exact: true })).toBeEnabled();
  expect((await confirm(page)).status()).toBe(204);
  await expect(page.getByRole('status')).toContainText('Email đã được xác minh');
});

test('verification and resend remain usable in a narrow viewport', async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 844 });
  await openLink(page);
  await page.getByRole('button', { name: 'Yêu cầu lại email xác minh' }).click();
  await expect(page.locator('input[name="email"]')).toBeInViewport();
  await expect(page.getByRole('button', { name: 'Gửi lại email xác minh', exact: true })).toBeInViewport();
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth)).toBeTruthy();
});

test('verification does not silently sign in the verified account when another account was already signed in', async ({ page, request }) => {
  const current = await account(request), target = await account(request);
  const token1 = await fixtureToken(current), token2 = await fixtureToken(target);
  expect((await request.post('/api/v1/auth/verify-email', { data: { token: token1 } })).status()).toBe(204);
  const session = await (await request.post('/api/v1/auth/login', { data: { login: current.email, password } })).json();
  await page.goto('/');
  await page.evaluate(({ key, session }) => localStorage.setItem(key, JSON.stringify(session)), { key: sessionKey, session });
  await openLink(page, token2);
  expect((await confirm(page)).status()).toBe(204);
  await expect(page.locator('input[name="login"]')).toBeVisible();
  await expect(page.getByRole('status')).toContainText('Email đã được xác minh');
  expect(await page.evaluate(key => JSON.parse(localStorage.getItem(key)).user.id, sessionKey)).toBe(current.id);
});
