import { test, expect } from '@playwright/test';
import { randomUUID } from 'node:crypto';

const password = 'AdmissionAcceptance123!';
const headers = actor => ({ Authorization: `Bearer ${actor.session.accessToken}` });
async function account(request) {
  const username = `wa${randomUUID().replaceAll('-', '').slice(0, 17)}`;
  const registration = await request.post('/api/v1/auth/register', { data: { username, displayName: username, email: `${username}@example.test`, password } });
  expect(registration.status()).toBe(201);
  const registered = await registration.json();
  expect((await request.post('/api/v1/auth/verify-email', { data: { token: registered.developmentVerificationToken } })).status()).toBe(204);
  const login = await request.post('/api/v1/auth/login', { data: { login: username, password } });
  expect(login.status()).toBe(200);
  return { username, session: await login.json() };
}
async function signIn(page, actor, path = '/') {
  await page.goto(path);
  await page.locator('input[name="login"]').fill(actor.username);
  await page.locator('input[name="password"]').fill(password);
  await page.locator('.auth-form').getByRole('button', { name: 'Đăng nhập', exact: true }).click();
}
async function server(request, actor, visibility = 'public') {
  const response = await request.post('/api/v1/servers', { headers: headers(actor), data: { clientOperationId: randomUUID(), name: `Admission ${randomUUID().slice(0, 8)}`, visibility } });
  expect(response.status()).toBe(201); return response.json();
}
async function settings(page, actor, room) {
  await signIn(page, actor);
  await page.goto(`/#community/${room.id}/settings`);
  await expect(page.getByRole('heading', { name: 'Thiết lập và tiếp nhận thành viên', exact: true })).toBeVisible();
  await expect(page.getByRole('button', { name: 'Lưu thông tin', exact: true })).toBeEnabled();
}

test('owner edits metadata and join mode; sender cancels and resubmits; reviewer approves through UI', async ({ page, request }) => {
  const owner = await account(request), sender = await account(request), room = await server(request, owner);
  await settings(page, owner, room);
  await page.getByLabel('Tên cộng đồng', { exact: true }).fill('Cộng đồng xét duyệt 😀');
  await page.getByLabel('Mô tả', { exact: true }).fill('Nội dung đã cập nhật');
  await page.getByRole('button', { name: 'Lưu thông tin', exact: true }).click();
  await expect(page.getByRole('heading', { name: 'Cộng đồng xét duyệt 😀', exact: true })).toBeVisible();
  await page.getByLabel('Chế độ tham gia', { exact: true }).selectOption('approval');
  await page.getByRole('button', { name: 'Lưu cách tham gia', exact: true }).click();
  await expect(page.getByRole('button', { name: 'Lưu cách tham gia', exact: true })).toBeEnabled();
  const context = await page.context().browser().newContext(); const member = await context.newPage();
  try {
    await signIn(member, sender); await member.goto(`/#community/${room.id}`);
    await member.getByRole('button', { name: 'Gửi yêu cầu tham gia', exact: true }).click();
    await expect(member.getByText('Đang chờ', { exact: true })).toBeVisible();
    await expect(member.getByRole('button', { name: 'Xem phòng cộng đồng' })).toHaveCount(0);
    await member.getByRole('button', { name: 'Hủy yêu cầu tham gia' }).click();
    await expect(member.getByText('Đã hủy', { exact: true })).toBeVisible();
    await member.getByRole('button', { name: 'Gửi yêu cầu tham gia', exact: true }).click();
    await expect(member.getByText('Đang chờ', { exact: true })).toBeVisible();
    await page.getByRole('button', { name: 'Tải lại yêu cầu tham gia', exact: true }).click();
    await page.getByRole('button', { name: 'Duyệt', exact: true }).click();
    await member.getByRole('button', { name: 'Tải lại chi tiết', exact: true }).click();
    await expect(member.getByText('Bạn là thành viên.', { exact: true })).toBeVisible();
  } finally { await context.close(); }
});

test('private switch cancels pending and sender sees reason without private metadata', async ({ page, request }) => {
  const owner = await account(request), sender = await account(request), room = await server(request, owner);
  const changed = await request.patch(`/api/v1/servers/${room.id}/join-mode`, { headers: { ...headers(owner), 'X-SCDC-Membership-Id': room.myMembership.membershipId }, data: { expectedVersion: room.version, joinMode: 'approval' } });
  expect(changed.status()).toBe(200);
  expect((await request.post(`/api/v1/servers/${room.id}/join`, { headers: headers(sender) })).status()).toBe(202);
  await settings(page, owner, room);
  page.on('dialog', dialog => dialog.accept());
  await page.getByLabel('Phạm vi hiển thị').selectOption('private');
  await page.getByRole('button', { name: 'Lưu thông tin', exact: true }).click();
  await expect(page.getByRole('button', { name: 'Lưu thông tin', exact: true })).toBeEnabled();
  const context = await page.context().browser().newContext(); const member = await context.newPage();
  try {
    await signIn(member, sender); await member.goto(`/#community/${room.id}`);
    await expect(member.getByText('Cộng đồng đã chuyển sang riêng tư.', { exact: true })).toBeVisible();
    await expect(member.getByRole('heading', { name: room.name })).toHaveCount(0);
    await expect(member.getByRole('button', { name: 'Gửi yêu cầu tham gia' })).toHaveCount(0);
  } finally { await context.close(); }
});

test('lost create response retries original operation; copy and revoke use real server state', async ({ page, request }) => {
  const owner = await account(request), room = await server(request, owner);
  await settings(page, owner, room);
  let first = true; const operations = [];
  await page.route(`**/api/v1/servers/${room.id}/invites`, async route => {
    if (route.request().method() !== 'POST') return route.continue();
    operations.push(route.request().postDataJSON());
    const response = await route.fetch();
    if (first) { first = false; expect(response.status()).toBe(201); return route.abort('failed'); }
    return route.fulfill({ response });
  });
  await page.getByRole('button', { name: 'Tạo link mời', exact: true }).click();
  await expect(page.getByRole('button', { name: 'Thử lại yêu cầu tạo link', exact: true })).toBeEnabled();
  await page.reload();
  await page.getByRole('button', { name: 'Thử lại yêu cầu tạo link', exact: true }).click();
  const link = page.getByLabel('Đường dẫn mời', { exact: true }); await expect(link).toHaveValue(/\/invite#token=/);
  expect(operations).toHaveLength(2); expect(operations[1]).toEqual(operations[0]);
  const value = await link.inputValue(), token = new URL(value).hash.slice(7);
  const storage = await page.evaluate(() => JSON.stringify({ ...localStorage, ...sessionStorage }));
  expect(storage).not.toContain(token);
  const listed = await request.get(`/api/v1/servers/${room.id}/invites`, { headers: headers(owner) });
  expect((await listed.json()).items).toHaveLength(1);
  await page.getByRole('button', { name: 'Sao chép link', exact: true }).click();
  await expect(link).toHaveValue(value);
  page.on('dialog', dialog => dialog.accept()); await page.getByRole('button', { name: 'Thu hồi link', exact: true }).click();
  await expect(page.getByText(/Đã thu hồi · Đã dùng/)).toBeVisible();
  expect((await request.post('/api/v1/invites/preview', { headers: headers(owner), data: { token } })).status()).toBe(400);
});

test('private direct invitation searches a real recipient and recipient accepts from inbox', async ({ page, request }) => {
  const owner = await account(request), recipient = await account(request), room = await server(request, owner, 'private');
  await settings(page, owner, room);
  await page.getByLabel('Tìm tài khoản', { exact: true }).fill(recipient.username);
  await page.getByRole('button', { name: 'Tìm người nhận', exact: true }).click();
  await page.getByRole('button', { name: `${recipient.username} (@${recipient.username})`, exact: true }).click();
  await page.getByRole('button', { name: 'Gửi lời mời đích danh', exact: true }).click();
  await expect(page.locator('.admission-row').getByText('Đang chờ', { exact: true })).toBeVisible();
  const context = await page.context().browser().newContext(); const member = await context.newPage();
  try {
    await signIn(member, recipient); await member.getByRole('button', { name: 'Hộp lời mời', exact: true }).click();
    await expect(member.getByRole('heading', { name: room.name })).toBeVisible();
    await member.getByRole('button', { name: 'Nhận lời mời', exact: true }).click();
    const rooms = member.getByRole('heading', { name: 'Phòng cộng đồng', exact: true });
    await expect(rooms).toBeVisible();
    await member.reload();
    await expect(rooms).toBeVisible();
    await expect(member.getByRole('heading', { name: room.name, exact: true })).toBeVisible();
    const membership = await request.get(`/api/v1/servers/${room.id}/membership/me`, { headers: headers(recipient) });
    expect(membership.status()).toBe(200);
    expect((await membership.json()).membershipId).toBeTruthy();
  } finally { await context.close(); }
});

test('mobile invitation erases token before login and reconciles a lost final-use join without replay', async ({ page, request }) => {
  const owner = await account(request), recipient = await account(request), room = await server(request, owner, 'private');
  const response = await request.post(`/api/v1/servers/${room.id}/invites`, { headers: { ...headers(owner), 'X-SCDC-Membership-Id': room.myMembership.membershipId }, data: { clientOperationId: randomUUID(), maxUses: 1 } });
  expect(response.status()).toBe(201); const issued = await response.json();
  await page.setViewportSize({ width: 390, height: 844 });
  await signIn(page, recipient, issued.inviteUrl);
  expect(page.url()).toMatch(/\/invite$/);
  await expect(page.getByRole('heading', { name: room.name })).toBeVisible();
  expect((await request.get(`/api/v1/servers/${room.id}/membership/me`, { headers: headers(recipient) })).status()).toBe(404);
  let posts = 0;
  await page.route('**/api/v1/invites/join', async route => {
    posts++; const result = await route.fetch(); expect(result.status()).toBe(200); await route.abort('failed');
  });
  await page.getByRole('button', { name: 'Đồng ý tham gia', exact: true }).click();
  await expect(page.getByText(/Chưa xác nhận được kết quả/)).toBeVisible();
  await page.getByRole('button', { name: 'Kiểm tra kết quả lời mời', exact: true }).click();
  await expect(page.getByText('Bạn đang là thành viên.', { exact: true })).toBeVisible();
  expect(posts).toBe(1);
  const token = new URL(issued.inviteUrl).hash.slice(7);
  expect(await page.evaluate(() => JSON.stringify({ ...localStorage, ...sessionStorage }))).not.toContain(token);
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(390);
  await page.screenshot({ path: '../../artifacts/community-w09-w10/invitation-mobile.png', fullPage: true });
  await page.getByRole('button', { name: 'Mở cộng đồng', exact: true }).click();
  await expect(page.getByText('Bạn là thành viên.', { exact: true })).toBeVisible();
});
