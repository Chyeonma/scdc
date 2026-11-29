import { test, expect } from '@playwright/test';
import { randomUUID } from 'node:crypto';
import { verifiedAccount, signIn, fixtureToken } from './identity/fixtures.js';

test('registration normalizes padded input before limits, lowercases email and preserves password whitespace', async ({ page, request }) => {
  const username = 'Norm_' + randomUUID().replaceAll('-', '').slice(0,18), password = '  UntrimmedIdentity123  ';
  await page.goto('/'); await page.getByRole('button', { name: 'Đăng ký', exact: true }).click();
  await page.locator('input[name="username"]').fill('  '+username+'  ');
  await page.locator('input[name="displayName"]').fill('\u00a0'+'😀'.repeat(32)+'\u2003');
  await page.locator('input[name="email"]').fill(username+'@EXAMPLE.TEST');
  await page.locator('input[name="password"]').fill(password);
  const response = page.waitForResponse(r => r.url().endsWith('/api/v1/auth/register'));
  await page.getByRole('button', { name: 'Tạo tài khoản', exact: true }).click();
  const created = await response;
  expect(created.status()).toBe(201);
  expect(created.request().postDataJSON().username).toBe('  '+username+'  ');
  const actor = await created.json();
  expect(actor.username).toBe(username); expect(actor.email).toBe(username.toLowerCase()+'@example.test');
  const token = await fixtureToken({ id: actor.userId });
  expect((await request.post('/api/v1/auth/verify-email', { data: { token } })).status()).toBe(204);
  expect((await request.post('/api/v1/auth/login', { data: { login: ' '+username+' ', password: password.trim() } })).status()).toBe(401);
  const login = await request.post('/api/v1/auth/login', { data: { login: ' '+username+' ', password } });
  expect(login.status()).toBe(200); expect((await login.json()).user.displayName).toBe('😀'.repeat(32));
});

async function profile(page, request) {
  const actor = await verifiedAccount(request); await signIn(page, actor);
  await page.getByRole('button', { name: 'Cài đặt tài khoản', exact: true }).click();
  return page.getByRole('dialog');
}

test('profile accepts padded canonical limits without truncating the raw draft', async ({ page, request }) => {
  const dialog = await profile(page, request);
  await dialog.getByLabel('Tên hiển thị (Display Name)').fill('\u00a0'+'😀'.repeat(32)+'\u2003');
  await dialog.getByLabel('Giới thiệu bản thân (Bio)').fill(' '+ 'x'.repeat(500)+' ');
  await dialog.getByLabel('Ngôn ngữ (Locale)').fill(' '+ 'x'.repeat(16)+' ');
  await dialog.getByLabel('Múi giờ (Timezone)').fill(' '+ 'x'.repeat(64)+' ');
  const saved = page.waitForResponse(r => r.url().endsWith('/api/v1/users/me') && r.request().method() === 'PATCH');
  await dialog.getByRole('button', { name: 'Lưu thay đổi' }).click(); expect((await saved).status()).toBe(200);
  await expect(dialog.getByLabel('Tên hiển thị (Display Name)')).toHaveValue('😀'.repeat(32));
  await expect(dialog.getByLabel('Giới thiệu bản thân (Bio)')).toHaveValue('x'.repeat(500));
  await expect(dialog.getByLabel('Ngôn ngữ (Locale)')).toHaveValue('x'.repeat(16));
  await expect(dialog.getByLabel('Múi giờ (Timezone)')).toHaveValue('x'.repeat(64));
});

test('UTF16 overflow is rejected without clipping or losing the draft', async ({ page, request }) => {
  const dialog = await profile(page, request), raw = '😀'.repeat(33);
  await dialog.getByLabel('Tên hiển thị (Display Name)').fill(raw);
  const rejected = page.waitForResponse(r => r.url().endsWith('/api/v1/users/me') && r.request().method() === 'PATCH');
  await dialog.getByRole('button', { name: 'Lưu thay đổi' }).click(); expect((await rejected).status()).toBe(400);
  await expect(dialog.getByRole('alert')).toBeVisible();
  await expect(dialog.getByLabel('Tên hiển thị (Display Name)')).toHaveValue(raw);
});
