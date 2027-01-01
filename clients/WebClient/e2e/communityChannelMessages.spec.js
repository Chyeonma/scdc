import { test, expect } from '@playwright/test';
import { randomUUID } from 'node:crypto';

const password = 'CommunityMessages!Test123';

async function registerAccount(request, displayName) {
  const username = `m${randomUUID().replaceAll('-', '').slice(0, 18)}`;
  const reg = await request.post('/api/v1/auth/register', {
    data: { username, displayName, email: `${username}@example.test`, password },
  });
  expect(reg.status()).toBe(201);
  const regBody = await reg.json();
  const verify = await request.post('/api/v1/auth/verify-email', {
    data: { token: regBody.developmentVerificationToken },
  });
  expect(verify.ok()).toBeTruthy();
  const login = await request.post('/api/v1/auth/login', {
    data: { login: username, password },
  });
  expect(login.ok()).toBeTruthy();
  return { username, session: await login.json() };
}

const authHeaders = (user, server = null) => ({
  Authorization: `Bearer ${user.session.accessToken}`,
  ...(server ? { 'X-SCDC-Membership-Id': server.myMembership.membershipId } : {}),
});

async function setupServerAndChannel(request, channelName = 'phong-thao-luan') {
  const owner = await registerAccount(request, 'Chủ phòng');
  const member = await registerAccount(request, 'Thành viên');
  const srvRes = await request.post('/api/v1/servers', {
    headers: authHeaders(owner),
    data: { clientOperationId: randomUUID(), name: 'Cộng đồng Tin Phòng', visibility: 'public' },
  });
  expect(srvRes.status()).toBe(201);
  const server = await srvRes.json();

  const chRes = await request.post(`/api/v1/servers/${server.id}/channels`, {
    headers: authHeaders(owner, server),
    data: { clientOperationId: randomUUID(), name: channelName, topic: 'Thảo luận chung' },
  });
  expect(chRes.status()).toBe(201);
  const channel = await chRes.json();

  const joinRes = await request.post(`/api/v1/servers/${server.id}/join`, {
    headers: authHeaders(member),
  });
  expect(joinRes.status()).toBe(200);
  return { owner, member, server, channel };
}

async function loginAndOpenChannel(page, user, serverId, channelName) {
  await page.goto('/');
  await page.locator('input[name="login"]').fill(user.username);
  await page.locator('input[name="password"]').fill(password);
  await page.locator('.auth-form').getByRole('button', { name: 'Đăng nhập', exact: true }).click();
  await expect(page.getByRole('heading', { name: 'Cộng đồng của tôi' })).toBeVisible();
  await page.goto(`/#community/${serverId}/channels`);
  await expect(page.getByRole('heading', { name: 'Phòng cộng đồng', exact: true })).toBeVisible();
  await page.getByRole('button', { name: `Mở phòng ${channelName}`, exact: true }).click();
  await expect(page.locator('.community-channel-chat')).toBeVisible();
}

test('mobile channel history pagination, send, multi-user reload catch-up, and reload persistence with RAM draft reset', async ({ page, request }) => {
  await page.setViewportSize({ width: 390, height: 844 });
  const { owner, member, server, channel } = await setupServerAndChannel(request, 'phong-chung');

  for (let i = 1; i <= 51; i++) {
    const res = await request.post(`/api/v1/servers/${server.id}/channels/${channel.id}/messages`, {
      headers: authHeaders(owner),
      data: { clientMessageId: randomUUID(), content: `Tin lịch sử #${i}` },
    });
    expect(res.status()).toBe(200);
  }

  await loginAndOpenChannel(page, member, server.id, channel.name);
  await page.getByRole('button', { name: 'Cài đặt trang', exact: true }).click();
  const memberSettings = page.getByRole('dialog', { name: 'Cài đặt trang cộng đồng', exact: true });
  await expect(memberSettings).toBeVisible();
  await expect(memberSettings.getByText('Quyền quản lý hiện tại')).toHaveCount(0);
  await memberSettings.getByRole('button', { name: 'Đóng', exact: true }).click();

  const chat = page.locator('.community-channel-chat');
  await expect(chat.locator('.channel-chat-message')).toHaveCount(50);
  await expect(chat.getByText('Tin lịch sử #51', { exact: true })).toBeVisible();
  await expect(chat.getByText('Tin lịch sử #1', { exact: true })).toHaveCount(0);

  await chat.getByRole('button', { name: 'Tải tin cũ hơn', exact: true }).click();
  await expect(chat.locator('.channel-chat-message')).toHaveCount(51);
  await expect(chat.getByText('Tin lịch sử #1', { exact: true })).toBeVisible();

  const composer = chat.getByLabel('Nội dung tin nhắn phòng', { exact: true });
  await composer.fill('Xin chào cả phòng\nDòng thứ hai');
  await chat.getByRole('button', { name: /Gửi/ }).click();
  const ownRow = chat.locator('.channel-chat-message.is-own');
  await expect(ownRow).toHaveAttribute('data-status', 'sent');
  await expect(ownRow.locator('.chat-send-state')).toHaveText('Đã gửi');
  await expect(composer).toHaveValue('');

  const ownerFollowup = await request.post(`/api/v1/servers/${server.id}/channels/${channel.id}/messages`, {
    headers: authHeaders(owner),
    data: { clientMessageId: randomUUID(), content: 'Tin mới từ chủ phòng sau khi mở' },
  });
  expect(ownerFollowup.status()).toBe(200);

  await chat.getByRole('button', { name: '↻ Tải lại tin nhắn', exact: true }).click();
  await expect(chat.getByText('Tin mới từ chủ phòng sau khi mở', { exact: true })).toBeVisible();
  await expect(chat.getByText('Tin lịch sử #1', { exact: true })).toBeVisible();

  await composer.fill('Bản nháp chỉ lưu RAM không tồn tại sau F5');
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(390);

  await page.reload();
  await page.getByRole('button', { name: `Mở phòng ${channel.name}`, exact: true }).click();
  await expect(chat.getByText('Xin chào cả phòng\nDòng thứ hai', { exact: true })).toBeVisible();
  await expect(chat.getByText('Tin mới từ chủ phòng sau khi mở', { exact: true })).toBeVisible();
  await expect(chat.getByLabel('Nội dung tin nhắn phòng', { exact: true })).toHaveValue('');
});

test('local COM-024 validation blocks empty, invisible and >2000 UTF-16 input without issuing POST', async ({ page, request }) => {
  const { member, server, channel } = await setupServerAndChannel(request, 'phong-kiem-tra');
  await loginAndOpenChannel(page, member, server.id, channel.name);
  await page.getByRole('button', { name: 'Cài đặt trang', exact: true }).click();
  const memberSettings = page.getByRole('dialog', { name: 'Cài đặt trang cộng đồng', exact: true });
  await expect(memberSettings).toBeVisible();
  await expect(memberSettings.getByText('Quyền quản lý hiện tại')).toHaveCount(0);
  await memberSettings.getByRole('button', { name: 'Đóng', exact: true }).click();

  const chat = page.locator('.community-channel-chat');
  await expect(chat.getByRole('heading', { name: `Chưa có tin nhắn trong #${channel.name}`, exact: true })).toBeVisible();

  let posts = 0;
  page.on('request', (req) => {
    if (req.method() === 'POST' && req.url().endsWith(`/channels/${channel.id}/messages`)) posts++;
  });

  const composer = chat.getByLabel('Nội dung tin nhắn phòng', { exact: true });
  for (const invalid of ['', '   \n\t  ', '\u200b\u034f']) {
    await composer.fill(invalid);
    await chat.getByRole('button', { name: /Gửi/ }).click();
    await expect(chat.getByRole('alert')).toContainText('ký tự hiển thị');
    expect(posts).toBe(0);
  }

  const tooLong = 'a'.repeat(2001);
  await composer.fill(tooLong);
  await chat.getByRole('button', { name: /Gửi/ }).click();
  await expect(chat.getByRole('alert')).toContainText('2.000');
  await expect(composer).toHaveValue(tooLong);
  expect(posts).toBe(0);
});

test('503/network failure never auto-replays POST; explicit Thử gửi lại reuses exact clientMessageId, and 409 OPERATION_CONFLICT allows Bỏ tin lỗi', async ({ page, request }) => {
  const { member, server, channel } = await setupServerAndChannel(request, 'phong-thu-lai');
  await loginAndOpenChannel(page, member, server.id, channel.name);
  await page.getByRole('button', { name: 'Cài đặt trang', exact: true }).click();
  const memberSettings = page.getByRole('dialog', { name: 'Cài đặt trang cộng đồng', exact: true });
  await expect(memberSettings).toBeVisible();
  await expect(memberSettings.getByText('Quyền quản lý hiện tại')).toHaveCount(0);
  await memberSettings.getByRole('button', { name: 'Đóng', exact: true }).click();

  const chat = page.locator('.community-channel-chat');
  await expect(chat.getByRole('heading', { name: `Chưa có tin nhắn trong #${channel.name}`, exact: true })).toBeVisible();

  const recordedBodies = [];
  let mode = 'fail-503';
  await page.route(`**/servers/${server.id}/channels/${channel.id}/messages`, async (route) => {
    if (route.request().method() !== 'POST') {
      await route.continue();
      return;
    }
    recordedBodies.push(route.request().postDataJSON());
    if (mode === 'fail-503') {
      await route.fulfill({
        status: 503,
        contentType: 'application/problem+json',
        body: JSON.stringify({ errorCode: 'AUTHORITY_UNAVAILABLE', detail: 'Temporary outage' }),
      });
      return;
    }
    if (mode === 'conflict-409') {
      await route.fulfill({
        status: 409,
        contentType: 'application/problem+json',
        body: JSON.stringify({ errorCode: 'OPERATION_CONFLICT', detail: 'Payload mismatch' }),
      });
      return;
    }
    await route.continue();
  });

  const composer = chat.getByLabel('Nội dung tin nhắn phòng', { exact: true });
  await composer.fill('Tin cần gửi lại an toàn');
  await chat.getByRole('button', { name: /Gửi/ }).click();

  const failedRow = chat.locator('.channel-chat-message[data-status="error"]');
  await expect(failedRow).toBeVisible();
  await expect(failedRow.locator('.chat-send-state')).toContainText('Gửi chưa xác nhận');
  expect(recordedBodies).toHaveLength(1);

  // Typing a new draft in the composer must not mutate the failed operation's saved content/UUID.
  await composer.fill('Bản nháp tin kế tiếp');
  mode = 'pass';
  await failedRow.getByRole('button', { name: 'Thử gửi lại', exact: true }).click();

  const sentRow = chat.locator('.channel-chat-message[data-status="sent"]');
  await expect(sentRow).toHaveCount(1);
  await expect(sentRow.locator('.dm-text-content')).toHaveText('Tin cần gửi lại an toàn');
  await expect(composer).toHaveValue('Bản nháp tin kế tiếp');
  expect(recordedBodies).toHaveLength(2);
  expect(recordedBodies[1]).toEqual(recordedBodies[0]);

  const historyRes = await request.get(`/api/v1/servers/${server.id}/channels/${channel.id}/messages`, {
    headers: authHeaders(member),
  });
  expect(historyRes.status()).toBe(200);
  expect((await historyRes.json()).items).toHaveLength(1);

  // Non-retryable 409 OPERATION_CONFLICT hides Thử gửi lại and lets user discard via Bỏ tin lỗi.
  mode = 'conflict-409';
  await chat.getByRole('button', { name: /Gửi/ }).click();
  const conflictRow = chat.locator('.channel-chat-message[data-status="error"]');
  await expect(conflictRow).toBeVisible();
  await expect(conflictRow.getByRole('button', { name: 'Thử gửi lại', exact: true })).toHaveCount(0);
  await conflictRow.getByRole('button', { name: 'Bỏ tin lỗi', exact: true }).click();
  await expect(chat.locator('.channel-chat-message[data-status="error"]')).toHaveCount(0);
});

test('real ACL revocation purges cached messages, clears draft and hides composer immediately (both live push and REST 404)', async ({ browser, page, request }) => {
  const { owner, member, server, channel } = await setupServerAndChannel(request, 'phong-mat-quyen');
  const seed = await request.post(`/api/v1/servers/${server.id}/channels/${channel.id}/messages`, {
    headers: authHeaders(owner),
    data: { clientMessageId: randomUUID(), content: 'Tin nội bộ trước khi khóa quyền' },
  });
  expect(seed.status()).toBe(200);

  await loginAndOpenChannel(page, member, server.id, channel.name);
  await page.getByRole('button', { name: 'Cài đặt trang', exact: true }).click();
  const memberSettings = page.getByRole('dialog', { name: 'Cài đặt trang cộng đồng', exact: true });
  await expect(memberSettings).toBeVisible();
  await expect(memberSettings.getByText('Quyền quản lý hiện tại')).toHaveCount(0);
  await memberSettings.getByRole('button', { name: 'Đóng', exact: true }).click();

  const chat = page.locator('.community-channel-chat');
  await expect(chat.getByText('Tin nội bộ trước khi khóa quyền', { exact: true })).toBeVisible();

  const composer = chat.getByLabel('Nội dung tin nhắn phòng', { exact: true });
  await composer.fill('Tin không được phép gửi sau khi mất quyền');

  const aclStart = Date.now();
  const aclRes = await request.put(`/api/v1/servers/${server.id}/channels/${channel.id}/access`, {
    headers: authHeaders(owner, server),
    data: { expectedAccessVersion: '1', defaultView: 'deny', roleOverrides: [], memberOverrides: [] },
  });
  expect(aclRes.status()).toBe(200);

  // Live ChannelAccessRevoked push automatically wipes cached rows & draft and hides composer within 5s (DEC-083)!
  await expect(chat.getByText('Tin nội bộ trước khi khóa quyền', { exact: true })).toHaveCount(0, { timeout: 5_000 });
  const aclCutoffMs = Date.now() - aclStart;
  console.log(`[COM-W05] E2E UC-COM-22 ACL deny live cutoff: ${aclCutoffMs} ms`);
  expect(aclCutoffMs).toBeLessThan(5_000);
  await expect(chat.getByLabel('Nội dung tin nhắn phòng', { exact: true })).toHaveCount(0);
  await expect(chat.getByText(/không còn khả dụng|bị thu hồi|không còn quyền xem/)).toBeVisible();

  await chat.getByRole('button', { name: 'Tải lại danh sách phòng', exact: true }).click();
  await expect(page.getByText('Chưa có phòng bạn được phép xem.', { exact: true })).toBeVisible();
});

test('two accounts receive live ChannelMessageChanged without reload, deduplicate own sends, and reconcile missed messages after WebSocket reconnect', async ({ browser, request }) => {
  const { owner, member, server, channel } = await setupServerAndChannel(request, 'phong-truc-tiep');

  const ownerCtx = await browser.newContext({ viewport: { width: 1280, height: 800 } });
  const memberCtx = await browser.newContext({ viewport: { width: 1280, height: 800 } });
  const ownerPage = await ownerCtx.newPage();
  const memberPage = await memberCtx.newPage();

  try {
    await loginAndOpenChannel(ownerPage, owner, server.id, channel.name);
    await loginAndOpenChannel(memberPage, member, server.id, channel.name);

    const ownerChat = ownerPage.locator('.community-channel-chat');
    const memberChat = memberPage.locator('.community-channel-chat');

    await expect(ownerPage.locator('.channel-chat-status')).toHaveAttribute('data-state', 'online');
    await expect(memberPage.locator('.channel-chat-status')).toHaveAttribute('data-state', 'online');

    // Owner sends message -> Member receives it live via ChatHub without clicking reload; Owner has 1 deduplicated row!
    await ownerChat.getByLabel('Nội dung tin nhắn phòng', { exact: true }).fill('Chào trực tiếp từ chủ phòng!');
    await expect(memberChat.locator('.chat-typing')).toContainText('đang nhắn tin');
    await expect(ownerChat.locator('.chat-typing')).toBeEmpty();
    await ownerChat.getByRole('button', { name: /Gửi/ }).click();

    await expect(memberChat.getByText('Chào trực tiếp từ chủ phòng!', { exact: true })).toBeVisible();
    await expect(memberChat.locator('.chat-typing')).toBeEmpty();
    await expect(ownerChat.locator('.channel-chat-message')).toHaveCount(1);
    await expect(memberChat.locator('.channel-chat-message')).toHaveCount(1);

    // Member replies -> Owner receives live via ChatHub!
    await memberChat.getByLabel('Nội dung tin nhắn phòng', { exact: true }).fill('Thành viên đã nhận ngay lập tức!');
    await memberChat.getByRole('button', { name: /Gửi/ }).click();

    await expect(ownerChat.getByText('Thành viên đã nhận ngay lập tức!', { exact: true })).toBeVisible();
    await expect(ownerChat.locator('.channel-chat-message')).toHaveCount(2);
    await expect(memberChat.locator('.channel-chat-message')).toHaveCount(2);

    // Simulate network drop on memberCtx, send 55 messages (> 1 page of 50!) while member is offline,
    // then restore network and verify automatic multi-page `after` catch-up (50 + 5) + live stream handoff!
    await memberCtx.setOffline(true);
    await expect(memberPage.locator('.channel-chat-status')).toHaveAttribute('data-state', 'offline');

    for (let i = 1; i <= 55; i++) {
      const res = await request.post(`/api/v1/servers/${server.id}/channels/${channel.id}/messages`, {
        headers: authHeaders(i % 5 === 0 ? member : owner),
        data: { clientMessageId: randomUUID(), content: `Tin gửi lúc thành viên rớt mạng #${i}` },
      });
      expect(res.status()).toBe(200);
    }

    await memberCtx.setOffline(false);
    await expect(memberPage.locator('.channel-chat-status')).toHaveAttribute('data-state', 'online', { timeout: 15_000 });
    await expect(memberChat.getByText('Tin gửi lúc thành viên rớt mạng #1', { exact: true })).toBeVisible();
    await expect(memberChat.getByText('Tin gửi lúc thành viên rớt mạng #55', { exact: true })).toBeVisible();
    await expect(memberChat.locator('.channel-chat-message')).toHaveCount(57);
    await expect(ownerChat.locator('.channel-chat-message')).toHaveCount(57, { timeout: 15_000 });

    // Subsequent live message after multi-page reconnect arrives immediately with zero duplicates!
    await ownerChat.getByLabel('Nội dung tin nhắn phòng', { exact: true }).fill('Tin trực tiếp sau khi khôi phục kết nối');
    await ownerChat.getByRole('button', { name: /Gửi/ }).click();
    await expect(memberChat.getByText('Tin trực tiếp sau khi khôi phục kết nối', { exact: true })).toBeVisible({ timeout: 10_000 });
    await expect(memberChat.locator('.channel-chat-message')).toHaveCount(58);
  } finally {
    await ownerCtx.close();
    await memberCtx.close();
  }
});

test('full-screen Discord-style workspace locks outer page scroll, builds categorized channel packs, and supports preset/custom room pages', async ({ page, request }) => {
  const { owner, server, channel } = await setupServerAndChannel(request, 'phong-khoi-dau');

  // Seed 22 messages in #phong-khoi-dau so the inner message timeline overflows vertically
  for (let i = 1; i <= 22; i++) {
    await request.post(`/api/v1/servers/${server.id}/channels/${channel.id}/messages`, {
      headers: authHeaders(owner),
      data: { clientMessageId: randomUUID(), content: `Tin nhắn kiểm tra thanh cuộn cố định dòng số ${i}` },
    });
  }

  await page.setViewportSize({ width: 1280, height: 800 });
  await page.goto('/');
  await page.locator('input[name="login"]').fill(owner.username);
  await page.locator('input[name="password"]').fill(password);
  await page.locator('.auth-form').getByRole('button', { name: 'Đăng nhập', exact: true }).click();
  await expect(page.getByRole('heading', { name: 'Cộng đồng của tôi' })).toBeVisible();

  await page.goto(`/#community/${server.id}`);
  await expect(page.getByRole('button', { name: 'Xem phòng cộng đồng' })).toHaveCount(0);

  // Verify Server Settings ("⚙️ Cài đặt trang") hides permissions under a `^` toggle (collapsed by default) for owner
  await page.getByRole('button', { name: 'Cài đặt trang', exact: true }).click();
  const settingsDialog = page.getByRole('dialog', { name: 'Cài đặt trang cộng đồng', exact: true });
  await expect(settingsDialog.getByText('Bạn là chủ sở hữu.', { exact: true })).toBeVisible();
  await expect(settingsDialog.getByText('Đang tham gia', { exact: true })).toBeVisible();
  await expect(settingsDialog.getByText('Quản lý phòng', { exact: true })).toHaveCount(0);
  await settingsDialog.getByRole('button', { name: /Quyền quản lý hiện tại/ }).click();
  await expect(settingsDialog.getByText('Quản lý phòng', { exact: true })).toBeVisible();
  await settingsDialog.getByRole('button', { name: 'Đóng', exact: true }).click();

  // Open #phong-khoi-dau and verify full-width, locked-viewport Discord geometry (ONLY timeline scrolls!)
  await page.getByRole('button', { name: 'Mở phòng phong-khoi-dau', exact: true }).click();
  await expect(page.getByText('Tin nhắn kiểm tra thanh cuộn cố định dòng số 22', { exact: true })).toBeVisible();

  const metrics = await page.evaluate(() => {
    const doc = document.documentElement;
    const stage = document.querySelector('.channel-workspace-stage');
    const layout = document.querySelector('.community-channel-layout');
    const timeline = document.querySelector('.channel-chat-timeline');
    return {
      docScroll: doc.scrollHeight,
      docClient: doc.clientHeight,
      stageScroll: stage.scrollHeight,
      stageClient: stage.clientHeight,
      layoutWidth: layout.clientWidth,
      timelineScroll: timeline.scrollHeight,
      timelineClient: timeline.clientHeight,
    };
  });
  expect(metrics.docScroll).toBe(metrics.docClient);
  expect(metrics.stageScroll).toBe(metrics.stageClient);
  expect(metrics.layoutWidth).toBeGreaterThanOrEqual(1180);
  expect(metrics.timelineScroll).toBeGreaterThan(metrics.timelineClient);

  const divider = page.getByRole('separator', { name: 'Chỉnh độ rộng danh sách phòng' });
  const sidebarWidth = () => page.locator('.channel-sidebar').evaluate(element => element.getBoundingClientRect().width);
  const initialWidth = await sidebarWidth();
  const dividerBox = await divider.boundingBox();
  const dividerX = dividerBox.x + dividerBox.width / 2;
  const dividerY = dividerBox.y + dividerBox.height / 2;
  await page.mouse.move(dividerX, dividerY);
  await page.mouse.down();
  await page.mouse.move(dividerX + 72, dividerY, { steps: 4 });
  await page.mouse.up();
  await expect.poll(sidebarWidth).toBe(initialWidth + 72);
  await divider.press('Home');
  await expect.poll(sidebarWidth).toBe(220);

  const detail = page.locator('.community-channel-detail');
  // Open Discord Channel-List Pack from the ☰ menu -> populates categorized sidebar automatically
  await detail.getByRole('button', { name: 'Menu chức năng phòng', exact: true }).click();
  await page.getByRole('dialog', { name: 'Menu chức năng phòng', exact: true }).getByRole('button', { name: /Mẫu danh sách phòng kiểu Discord/ }).click();
  const packDialog = page.getByRole('dialog', { name: 'Mẫu danh sách phòng kiểu Discord', exact: true });
  await expect(packDialog).toBeVisible();
  await packDialog.getByRole('button', { name: /Tạo \d+ phòng đã chọn/ }).click();
  await expect(packDialog).toHaveCount(0);

  const sidebar = page.locator('.channel-sidebar');
  await expect(sidebar.getByText('THÔNG TIN & BẮT ĐẦU', { exact: true })).toBeVisible();
  await expect(sidebar.getByText('KÊNH TRÒ CHUYỆN', { exact: true })).toBeVisible();
  await expect(sidebar.getByText('HOẠT ĐỘNG & HỖ TRỢ', { exact: true })).toBeVisible();
  await expect(sidebar.getByRole('button', { name: 'Mở phòng chao-mung', exact: true })).toBeVisible();
  await expect(sidebar.getByRole('button', { name: 'Mở phòng thong-bao', exact: true })).toBeVisible();

  // Main chat view is pure & uncluttered: no permanent tabbar or ACL form exposed
  await expect(detail.locator('.channel-tabbar')).toHaveCount(0);
  await expect(detail.locator('.community-access-editor')).toHaveCount(0);

  // Open Burger ("☰ Menu chức năng phòng") -> navigate to preset "Tài liệu"
  await detail.getByRole('button', { name: 'Menu chức năng phòng', exact: true }).click();
  let burger = page.getByRole('dialog', { name: 'Menu chức năng phòng', exact: true });
  await expect(burger).toBeVisible();
  await burger.locator('.burger-nav-list').getByRole('button', { name: /Tài liệu/ }).click();
  await detail.getByRole('button', { name: '+ Thêm tài liệu / liên kết', exact: true }).click();
  await detail.getByLabel('Tiêu đề mục', { exact: true }).fill('Quy chuẩn thiết kế SCDC');
  await detail.getByLabel('Liên kết hoặc ghi chú chi tiết', { exact: true }).fill('https://example.test/scdc-design');
  await detail.getByRole('button', { name: 'Lưu mục mới', exact: true }).click();
  await expect(detail.getByText('Quy chuẩn thiết kế SCDC', { exact: true })).toBeVisible();

  // Open Burger ("☰") -> search "việc" -> add "Việc cần làm" feature to the room
  await detail.getByRole('button', { name: 'Menu chức năng phòng', exact: true }).click();
  burger = page.getByRole('dialog', { name: 'Menu chức năng phòng', exact: true });
  await burger.getByLabel('Tìm chức năng phòng', { exact: true }).fill('việc');
  await burger.locator('.burger-template-card', { hasText: 'Việc cần làm' }).getByRole('button', { name: '+ Thêm', exact: true }).click();

  await expect(detail.locator('.channel-active-feature-pill')).toContainText('Việc cần làm');
  await detail.getByLabel('Đầu việc mới', { exact: true }).fill('Hoàn thiện giao diện tối giản');
  await detail.locator('.channel-checklist__add').getByRole('button', { name: '+ Thêm', exact: true }).click();
  await expect(detail.getByText('Hoàn thiện giao diện tối giản', { exact: true })).toBeVisible();
  await detail.getByLabel('Hoàn thiện giao diện tối giản').check();
  await expect(detail.locator('.channel-checklist__meta strong')).toContainText('2/4 (50%)');

  // 1-click return to pure chat view
  await detail.getByRole('button', { name: '← Trò chuyện', exact: true }).click();
  await expect(detail.locator('.channel-active-feature-pill')).toHaveCount(0);

  // Mobile 390x844 check: zero horizontal overflow
  await page.setViewportSize({ width: 390, height: 844 });
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(390);
});

test('member role revocation (UC-COM-21) and role deletion (UC-COM-20) cut off live channel view within 5 seconds, purge cached messages & draft, and block reload', async ({ browser, request }) => {
  const { owner, member, server, channel } = await setupServerAndChannel(request, 'phong-vai-tro-vip');

  // Create custom role `Thành viên VIP` and configure channel defaultView = deny with `Thành viên VIP` = allow
  const createRoleRes = await request.post(`/api/v1/servers/${server.id}/roles`, {
    headers: authHeaders(owner, server),
    data: { clientOperationId: randomUUID(), name: 'Thành viên VIP', permissions: [] },
  });
  expect(createRoleRes.status()).toBe(201);
  const vipRole = await createRoleRes.json();

  const aclRes = await request.put(`/api/v1/servers/${server.id}/channels/${channel.id}/access`, {
    headers: authHeaders(owner, server),
    data: {
      expectedAccessVersion: '1',
      defaultView: 'deny',
      roleOverrides: [{ roleId: vipRole.id, effect: 'allow' }],
      memberOverrides: [],
    },
  });
  expect(aclRes.status()).toBe(200);

  // Assign `Thành viên VIP` to member
  const memberRolesGet1 = await (await request.get(`/api/v1/servers/${server.id}/members/${member.session.user.id}/roles`, {
    headers: authHeaders(owner),
  })).json();
  const assignRes = await request.put(`/api/v1/servers/${server.id}/members/${member.session.user.id}/roles`, {
    headers: authHeaders(owner, server),
    data: {
      membershipId: memberRolesGet1.membershipId,
      expectedVersion: memberRolesGet1.version,
      roleIds: [vipRole.id],
    },
  });
  expect(assignRes.status()).toBe(200);

  // Seed confidential message in #phong-vai-tro-vip
  const seedRes = await request.post(`/api/v1/servers/${server.id}/channels/${channel.id}/messages`, {
    headers: authHeaders(owner),
    data: { clientMessageId: randomUUID(), content: 'Tài liệu mật chỉ dành cho vai trò VIP' },
  });
  expect(seedRes.status()).toBe(200);

  const memberCtx = await browser.newContext({ viewport: { width: 1280, height: 800 } });
  const memberPage = await memberCtx.newPage();
  try {
    await loginAndOpenChannel(memberPage, member, server.id, channel.name);
    const memberChat = memberPage.locator('.community-channel-chat');
    await expect(memberPage.locator('.channel-chat-status')).toHaveAttribute('data-state', 'online');
    await expect(memberChat.getByText('Tài liệu mật chỉ dành cho vai trò VIP', { exact: true })).toBeVisible();

    // Member starts typing an unsent draft
    await memberChat.getByLabel('Nội dung tin nhắn phòng', { exact: true }).fill('Bản nháp nhạy cảm đang soạn dở');

    // Case 1 (UC-COM-21): Revoke `Thành viên VIP` from member -> measure < 5,000 ms live cutoff!
    const memberRolesGet2 = await (await request.get(`/api/v1/servers/${server.id}/members/${member.session.user.id}/roles`, {
      headers: authHeaders(owner),
    })).json();
    const revokeStart = Date.now();
    const revokeRoleRes = await request.put(`/api/v1/servers/${server.id}/members/${member.session.user.id}/roles`, {
      headers: authHeaders(owner, server),
      data: {
        membershipId: memberRolesGet2.membershipId,
        expectedVersion: memberRolesGet2.version,
        roleIds: [],
      },
    });
    expect(revokeRoleRes.status()).toBe(200);

    await expect(memberChat.getByText('Tài liệu mật chỉ dành cho vai trò VIP', { exact: true })).toHaveCount(0, { timeout: 5_000 });
    const roleRevokeCutoffMs = Date.now() - revokeStart;
    console.log(`[COM-W05] E2E UC-COM-21 role revoke live cutoff: ${roleRevokeCutoffMs} ms`);
    expect(roleRevokeCutoffMs).toBeLessThan(5_000);
    await expect(memberChat.getByLabel('Nội dung tin nhắn phòng', { exact: true })).toHaveCount(0);
    await expect(memberChat.getByText(/không còn khả dụng|bị thu hồi|không còn quyền xem/)).toBeVisible();

    // Re-grant `Thành viên VIP`, reload member browser so member re-enters #phong-vai-tro-vip cleanly, then test Case 2 (UC-COM-20: Delete Role!)
    const memberRolesGet3 = await (await request.get(`/api/v1/servers/${server.id}/members/${member.session.user.id}/roles`, {
      headers: authHeaders(owner),
    })).json();
    const regrantRes = await request.put(`/api/v1/servers/${server.id}/members/${member.session.user.id}/roles`, {
      headers: authHeaders(owner, server),
      data: {
        membershipId: memberRolesGet3.membershipId,
        expectedVersion: memberRolesGet3.version,
        roleIds: [vipRole.id],
      },
    });
    expect(regrantRes.status()).toBe(200);

    await memberPage.reload();
    await memberPage.getByRole('button', { name: `Mở phòng ${channel.name}`, exact: true }).click();
    await expect(memberPage.locator('.channel-chat-status')).toHaveAttribute('data-state', 'online');
    await expect(memberChat.getByText('Tài liệu mật chỉ dành cho vai trò VIP', { exact: true })).toBeVisible();
    await memberChat.getByLabel('Nội dung tin nhắn phòng', { exact: true }).fill('Nháp lần 2 trước khi xóa vai trò');

    // Case 2 (UC-COM-20): Delete `Thành viên VIP` role completely -> measure < 5,000 ms live cutoff!
    const rolesList = await (await request.get(`/api/v1/servers/${server.id}/roles?limit=50`, {
      headers: authHeaders(owner),
    })).json();
    const currentVipRole = rolesList.items.find((r) => r.id === vipRole.id);
    const deleteStart = Date.now();
    const deleteRoleRes = await request.delete(
      `/api/v1/servers/${server.id}/roles/${vipRole.id}?expectedVersion=${encodeURIComponent(currentVipRole.version)}`,
      { headers: authHeaders(owner, server) },
    );
    expect([200, 204]).toContain(deleteRoleRes.status());

    await expect(memberChat.getByText('Tài liệu mật chỉ dành cho vai trò VIP', { exact: true })).toHaveCount(0, { timeout: 5_000 });
    const roleDeleteCutoffMs = Date.now() - deleteStart;
    console.log(`[COM-W05] E2E UC-COM-20 role delete live cutoff: ${roleDeleteCutoffMs} ms`);
    expect(roleDeleteCutoffMs).toBeLessThan(5_000);
    await expect(memberChat.getByLabel('Nội dung tin nhắn phòng', { exact: true })).toHaveCount(0);

    // Reloading member's browser confirms #phong-vai-tro-vip is completely hidden from sidebar
    await memberPage.reload();
    await expect(memberPage.getByText('Chưa có phòng bạn được phép xem.', { exact: true })).toBeVisible();
  } finally {
    await memberCtx.close();
  }
});

test('author edits and deletes own channel message live across two accounts, owner cannot edit/delete member message, and VERSION_CONFLICT reconciles cleanly', async ({ browser, request }) => {
  const { owner, member, server, channel } = await setupServerAndChannel(request, 'phong-sua-xoa');

  const ownerCtx = await browser.newContext({ viewport: { width: 1280, height: 800 } });
  const memberCtx = await browser.newContext({ viewport: { width: 1280, height: 800 } });
  const ownerPage = await ownerCtx.newPage();
  const memberPage = await memberCtx.newPage();

  try {
    await loginAndOpenChannel(ownerPage, owner, server.id, channel.name);
    await loginAndOpenChannel(memberPage, member, server.id, channel.name);

    const ownerChat = ownerPage.locator('.community-channel-chat');
    const memberChat = memberPage.locator('.community-channel-chat');
    await expect(ownerPage.locator('.channel-chat-status')).toHaveAttribute('data-state', 'online');
    await expect(memberPage.locator('.channel-chat-status')).toHaveAttribute('data-state', 'online');

    // Member sends message -> both tabs see it
    await memberChat.getByLabel('Nội dung tin nhắn phòng', { exact: true }).fill('Tin gốc cần chỉnh sửa');
    await memberChat.getByRole('button', { name: /Gửi/ }).click();
    await expect(ownerChat.getByText('Tin gốc cần chỉnh sửa', { exact: true })).toBeVisible();
    await expect(memberChat.getByText('Tin gốc cần chỉnh sửa', { exact: true })).toBeVisible();

    const ownerMsgRow = ownerChat.locator('.channel-chat-message').first();
    const memberMsgRow = memberChat.locator('.channel-chat-message').first();
    const msgId = await memberMsgRow.getAttribute('data-message-id');

    // Server owner sees NO edit/delete menu on member's message, and direct API PATCH/DELETE returns 403 AUTHOR_REQUIRED!
    await ownerMsgRow.getByRole('button', { name: 'Tùy chọn tin nhắn', exact: true }).click();
    await expect(ownerMsgRow.getByRole('button', { name: 'Sao chép nội dung' })).toBeVisible();
    await expect(ownerMsgRow.getByRole('button', { name: 'Sửa', exact: true })).toHaveCount(0);
    await expect(ownerMsgRow.getByRole('button', { name: 'Xóa', exact: true })).toHaveCount(0);

    const ownerPatchRes = await request.patch(`/api/v1/servers/${server.id}/channels/${channel.id}/messages/${msgId}`, {
      headers: authHeaders(owner),
      data: { content: 'Chủ phòng cố sửa', expectedVersion: '1' },
    });
    expect(ownerPatchRes.status()).toBe(403);
    expect((await ownerPatchRes.json()).errorCode).toBe('AUTHOR_REQUIRED');

    const ownerDelRes = await request.delete(`/api/v1/servers/${server.id}/channels/${channel.id}/messages/${msgId}?expectedVersion=1`, {
      headers: authHeaders(owner),
    });
    expect(ownerDelRes.status()).toBe(403);
    expect((await ownerDelRes.json()).errorCode).toBe('AUTHOR_REQUIRED');

    // Author opens Sửa: invalid empty input keeps editor open and shows alert without calling PATCH
    await memberMsgRow.getByRole('button', { name: 'Tùy chọn tin nhắn', exact: true }).click();
    await memberMsgRow.getByRole('button', { name: 'Sửa', exact: true }).click();
    const editBox = memberMsgRow.getByLabel('Sửa nội dung tin nhắn', { exact: true });
    await expect(editBox).toHaveValue('Tin gốc cần chỉnh sửa');
    await editBox.fill('   ');
    await memberMsgRow.getByRole('button', { name: 'Lưu thay đổi', exact: true }).click();
    await expect(memberChat.getByRole('alert')).toContainText('ký tự hiển thị');
    await expect(editBox).toBeVisible();

    // Valid edit saves v2 and updates both memberChat & ownerChat live with "Đã sửa" badge!
    await editBox.fill('Tin đã cập nhật chuẩn xác 👨‍👩‍👧‍👦');
    await memberMsgRow.getByRole('button', { name: 'Lưu thay đổi', exact: true }).click();
    await expect(memberMsgRow.getByText('Tin đã cập nhật chuẩn xác 👨‍👩‍👧‍👦', { exact: true })).toBeVisible();
    await expect(memberMsgRow.getByText('Đã sửa', { exact: true })).toBeVisible();
    await expect(ownerMsgRow.getByText('Tin đã cập nhật chuẩn xác 👨‍👩‍👧‍👦', { exact: true })).toBeVisible();
    await expect(ownerMsgRow.getByText('Đã sửa', { exact: true })).toBeVisible();

    // Concurrent edit conflict (409 VERSION_CONFLICT): open Sửa at v2, block realtime momentarily or bump via API while offline/before flush,
    // verify stale save reconciles current v3 content instead of overwriting!
    await memberMsgRow.getByRole('button', { name: 'Tùy chọn tin nhắn', exact: true }).click();
    await memberMsgRow.getByRole('button', { name: 'Sửa', exact: true }).click();
    await expect(memberMsgRow.getByLabel('Sửa nội dung tin nhắn', { exact: true })).toBeVisible();

    const apiBump = await request.patch(`/api/v1/servers/${server.id}/channels/${channel.id}/messages/${msgId}`, {
      headers: authHeaders(member),
      data: { content: 'Bản v3 đã lưu từ thiết bị khác', expectedVersion: '2' },
    });
    expect(apiBump.status()).toBe(200);

    await memberMsgRow.getByLabel('Sửa nội dung tin nhắn', { exact: true }).fill('Bản sửa trên v2 cũ');
    await memberMsgRow.getByRole('button', { name: 'Lưu thay đổi', exact: true }).click();
    await expect(memberChat.getByRole('alert')).toContainText('Tin đã thay đổi');
    await expect(memberMsgRow.getByText('Bản v3 đã lưu từ thiết bị khác', { exact: true })).toBeVisible();
    await expect(memberMsgRow.getByLabel('Sửa nội dung tin nhắn', { exact: true })).toHaveCount(0);

    // Author deletes message -> confirmation alertdialog -> live tombstone "Tin nhắn đã bị xóa." on both tabs + survives reload!
    await memberMsgRow.getByRole('button', { name: 'Tùy chọn tin nhắn', exact: true }).click();
    await memberMsgRow.getByRole('button', { name: 'Xóa', exact: true }).click();
    const delDialog = memberMsgRow.getByRole('alertdialog', { name: 'Xác nhận xóa tin nhắn', exact: true });
    await expect(delDialog).toBeVisible();
    await delDialog.getByRole('button', { name: 'Xác nhận xóa', exact: true }).click();

    await expect(memberMsgRow.getByText('Tin nhắn đã bị xóa.', { exact: true })).toBeVisible();
    await expect(ownerMsgRow.getByText('Tin nhắn đã bị xóa.', { exact: true })).toBeVisible();
    await expect(memberMsgRow.getByRole('button', { name: 'Tùy chọn tin nhắn', exact: true })).toHaveCount(0);
    await expect(memberMsgRow.getByRole('button', { name: 'Sửa', exact: true })).toHaveCount(0);
    await expect(memberMsgRow.getByRole('button', { name: 'Xóa', exact: true })).toHaveCount(0);

    await ownerPage.reload();
    await ownerPage.getByRole('button', { name: `Mở phòng ${channel.name}`, exact: true }).click();
    await expect(ownerChat.getByText('Tin nhắn đã bị xóa.', { exact: true })).toBeVisible();
    await expect(ownerChat.getByText('Bản v3 đã lưu từ thiết bị khác', { exact: true })).toHaveCount(0);
  } finally {
    await ownerCtx.close();
    await memberCtx.close();
  }
});

test('channel photos persist for members only and moderation requires consent', async ({ page, request, browser }) => {
  test.skip(process.env.SCDC_TEST_MODERATION !== '1', 'Requires the local moderation models');
  test.setTimeout(90000);
  const { owner, member, server, channel } = await setupServerAndChannel(request, 'phong-anh');
  const path = `/api/v1/servers/${server.id}/channels/${channel.id}/messages`;
  await loginAndOpenChannel(page, owner, server.id, channel.name);
  const peer = await browser.newPage();
  try {
    await loginAndOpenChannel(peer, member, server.id, channel.name);
    const chat = page.locator('.community-channel-chat');
    const png = await page.evaluate(() => {
      const canvas = document.createElement('canvas');
      canvas.width = 440;
      canvas.height = 280;
      const ctx = canvas.getContext('2d');
      ctx.fillStyle = '#67b8f8';
      ctx.fillRect(0, 0, 440, 280);
      ctx.fillStyle = '#ffdb66';
      ctx.beginPath();
      ctx.arc(320, 76, 47, 0, Math.PI * 2);
      ctx.fill();
      ctx.fillStyle = '#165138';
      ctx.beginPath();
      ctx.moveTo(0, 225);
      for (const [x, y] of [[142, 88], [310, 260], [440, 176], [440, 280], [0, 280]]) ctx.lineTo(x, y);
      ctx.fill();
      return canvas.toDataURL().split(',')[1];
    });
    await chat.getByLabel('Chọn ảnh', { exact: true }).setInputFiles({
      name: 'test.png', mimeType: 'image/png', buffer: Buffer.from(png, 'base64'),
    });
    await expect(chat.locator('.dm-image-draft')).toBeVisible();
    const sent = () => page.waitForResponse(r => r.request().method() === 'POST' && new URL(r.url()).pathname === path);
    const send = chat.locator('.chat-composer-row .chat-primary');
    const response = sent();
    await send.click();
    const photo = await (await response).json();
    expect(photo.moderation).toBe('IMAGE');
    const width = p => p.locator('.community-channel-chat .dm-photo').evaluate(img => img.naturalWidth);
    await expect.poll(() => width(page)).toBe(440);
    await expect.poll(() => width(peer)).toBe(440);
    await peer.getByRole('button', { name: '↻ Tải lại tin nhắn', exact: true }).click();
    await expect.poll(() => width(peer)).toBe(440);
    const url = `${path}/${photo.id}/image`;
    const outsider = await registerAccount(request, 'Khách');
    expect([403, 404]).toContain((await request.get(url, { headers: authHeaders(outsider) })).status());
    const composer = chat.getByLabel('Nội dung tin nhắn phòng', { exact: true });
    await composer.fill('chán vl');
    const challenge = sent();
    await send.click();
    expect((await challenge).status()).toBe(409);
    const confirmed = sent();
    await chat.getByRole('button', { name: 'Gửi kèm cảnh báo' }).click();
    const warning = await (await confirmed).json();
    expect(warning.moderation).toBe('WARN');
    const feedback = await request.post(`${path}/${warning.id}/feedback?version=${warning.version}`, {
      headers: authHeaders(member),
    });
    expect(feedback.status()).toBe(200);
    const denied = await request.patch(`${path}/${warning.id}`, {
      headers: authHeaders(owner), data: { content: 'mày là thằng ngu', expectedVersion: warning.version },
    });
    expect(denied.status()).toBe(400);
    expect((await denied.json()).errorCode).toBe('CONTENT_REJECTED');
    const deleted = await request.delete(`${path}/${photo.id}?expectedVersion=${photo.version}`, {
      headers: authHeaders(owner),
    });
    expect(deleted.ok()).toBeTruthy();
    expect((await request.get(url, { headers: authHeaders(member) })).status()).toBe(404);
  } finally {
    await peer.close();
  }
});
