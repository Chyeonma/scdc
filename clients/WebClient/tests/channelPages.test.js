import test from 'node:test';
import assert from 'node:assert/strict';
import {
  QUICK_CHANNEL_TEMPLATES,
  PAGE_TEMPLATE_CATALOG,
  DISCORD_CHANNEL_CATEGORIES,
  DISCORD_CHANNEL_PACKS,
  loadServerCategories,
  addServerCategory,
  assignChannelCategory,
  groupChannelsByCategory,
  filterMissingPackChannels,
  loadChannelPages,
  addChannelPageFromTemplate,
  updateChannelPage,
  toggleChecklistItem,
  addChecklistItem,
  addResourceItem,
  removeChannelPage,
  purgeChannelPages,
} from '../src/community/channelPages.js';

function createMemoryStorage(throwOnWrite = false) {
  const map = new Map();
  return {
    getItem: (k) => map.get(k) ?? null,
    setItem: (k, v) => {
      if (throwOnWrite) throw new Error('Storage blocked');
      map.set(k, String(v));
    },
    removeItem: (k) => map.delete(k),
  };
}

test('default channel pages provide preset Overview and Resources templates, and quick channel templates cover common rooms', () => {
  assert.ok(QUICK_CHANNEL_TEMPLATES.length >= 5);
  assert.ok(PAGE_TEMPLATE_CATALOG.length >= 5);

  const storage = createMemoryStorage();
  const pages = loadChannelPages(storage, 'u1', 'srv1', 'ch1', 'phong-chung');
  assert.equal(pages.length, 2);
  assert.equal(pages[0].id, 'overview');
  assert.equal(pages[0].removable, false);
  assert.match(pages[0].content, /phong-chung/);
  assert.equal(pages[1].id, 'resources');
  assert.equal(pages[1].kind, 'resources');
  assert.ok(pages[1].items.length >= 2);
});

test('adding template pages (checklist, schedule, faq, custom), interactive updates, removal and access-loss purge work cleanly', () => {
  const storage = createMemoryStorage();
  let pages = loadChannelPages(storage, 'u1', 'srv1', 'ch1', 'phong-chung');

  const addedChecklist = addChannelPageFromTemplate(storage, 'u1', 'srv1', 'ch1', pages, 'checklist');
  pages = addedChecklist.pages;
  const checklistPage = addedChecklist.created;
  assert.equal(checklistPage.kind, 'checklist');
  assert.equal(pages.length, 3);

  const firstItemId = checklistPage.items[0].id;
  const initialDone = checklistPage.items[0].done;
  pages = toggleChecklistItem(storage, 'u1', 'srv1', 'ch1', pages, checklistPage.id, firstItemId);
  assert.equal(pages.find((p) => p.id === checklistPage.id).items[0].done, !initialDone);

  pages = addChecklistItem(storage, 'u1', 'srv1', 'ch1', pages, checklistPage.id, 'Hoàn tất review thiết kế');
  assert.equal(
    pages.find((p) => p.id === checklistPage.id).items.some((i) => i.text === 'Hoàn tất review thiết kế'),
    true,
  );

  pages = addResourceItem(storage, 'u1', 'srv1', 'ch1', pages, 'resources', {
    title: 'Tài liệu kiến trúc SCDC',
    url: 'https://example.org/docs',
    tag: 'Tài liệu',
  });
  assert.equal(
    pages.find((p) => p.id === 'resources').items.some((i) => i.title === 'Tài liệu kiến trúc SCDC'),
    true,
  );

  pages = updateChannelPage(storage, 'u1', 'srv1', 'ch1', pages, 'overview', {
    title: 'Nội quy chung',
    content: 'Tôn trọng các thành viên.',
  });
  assert.equal(pages[0].title, 'Nội quy chung');

  // Preset pages cannot be deleted accidentally; added template pages can be removed cleanly.
  const afterAttemptPresetRemove = removeChannelPage(storage, 'u1', 'srv1', 'ch1', pages, 'overview');
  assert.equal(afterAttemptPresetRemove.length, 3);

  const afterRemoveChecklist = removeChannelPage(storage, 'u1', 'srv1', 'ch1', pages, checklistPage.id);
  assert.equal(afterRemoveChecklist.length, 2);

  // Reloading from storage preserves user customizations; purging on access loss wipes stored data.
  const reloaded = loadChannelPages(storage, 'u1', 'srv1', 'ch1', 'phong-chung');
  assert.equal(reloaded[0].title, 'Nội quy chung');

  purgeChannelPages(storage, 'u1', 'srv1', 'ch1');
  const freshAfterPurge = loadChannelPages(storage, 'u1', 'srv1', 'ch1', 'phong-chung');
  assert.equal(freshAfterPurge[0].title, 'Tổng quan');
});

test('restricted or throwing localStorage falls back gracefully without crashing UI operations', () => {
  const blocked = createMemoryStorage(true);
  const pages = loadChannelPages(blocked, 'u1', 'srv1', 'ch1', 'phong-an-toan');
  const { pages: nextPages, created } = addChannelPageFromTemplate(blocked, 'u1', 'srv1', 'ch1', pages, 'custom', {
    title: 'Trang tùy chỉnh',
  });
  assert.equal(nextPages.length, 3);
  assert.equal(created.title, 'Trang tùy chỉnh');
});

test('Discord channel categories group rooms cleanly and Discord starter packs skip already-existing channel names', () => {
  assert.ok(DISCORD_CHANNEL_CATEGORIES.length >= 3);
  assert.ok(DISCORD_CHANNEL_PACKS.length >= 4);

  const grouped = groupChannelsByCategory([
    { id: '1', name: 'chao-mung', kind: 'text' },
    { id: '2', name: 'thong-bao', kind: 'text' },
    { id: '3', name: 'phong-chung', kind: 'text' },
    { id: '4', name: 'hoi-dap-ho-tro', kind: 'text' },
  ]);
  const infoCat = grouped.find((g) => g.id === 'info');
  const chatCat = grouped.find((g) => g.id === 'chat');
  const supportCat = grouped.find((g) => g.id === 'support');
  assert.deepEqual(infoCat.items.map((i) => i.name), ['chao-mung', 'thong-bao']);
  assert.deepEqual(chatCat.items.map((i) => i.name), ['phong-chung']);
  assert.deepEqual(supportCat.items.map((i) => i.name), ['hoi-dap-ho-tro']);

  const classicPack = DISCORD_CHANNEL_PACKS[0];
  const missing = filterMissingPackChannels(classicPack, [{ id: '1', name: 'CHAO-MUNG' }]);
  assert.equal(missing.some((ch) => ch.name === 'chao-mung'), false);
  assert.ok(missing.length >= 3);
});

test('custom categories and channel assignments persist cleanly per server and place custom channels correctly', () => {
  const storage = createMemoryStorage();
  const initial = loadServerCategories(storage, 'srv-cat-1');
  assert.deepEqual(initial, { customCategories: [], assignments: {} });

  const { state: afterEmpty, created: ignored } = addServerCategory(storage, 'srv-cat-1', '   ');
  assert.equal(ignored, null);
  assert.equal(afterEmpty.customCategories.length, 0);

  const { state: withCat, created } = addServerCategory(storage, 'srv-cat-1', 'Nhóm dự án');
  assert.ok(created);
  assert.equal(created.label, 'NHÓM DỰ ÁN');
  assert.equal(withCat.customCategories.length, 1);

  // Deduplicates matching category names (case-insensitive)
  const { state: afterDup, created: dup } = addServerCategory(storage, 'srv-cat-1', 'nhóm dự án');
  assert.equal(dup.id, created.id);
  assert.equal(afterDup.customCategories.length, 1);

  const afterAssign = assignChannelCategory(storage, 'srv-cat-1', ['11111111-1111-1111-1111-111111111111', 'Sprint 1'], created.id);
  const grouped = groupChannelsByCategory(
    [
      { id: '11111111-1111-1111-1111-111111111111', name: 'Sprint 1', kind: 'text' },
      { id: '22222222-2222-2222-2222-222222222222', name: 'ngau-nhien', kind: 'text' },
    ],
    afterAssign,
  );
  const customGroup = grouped.find((g) => g.id === created.id);
  assert.deepEqual(customGroup.items.map((c) => c.name), ['Sprint 1']);
  const defaultChat = grouped.find((g) => g.id === 'chat');
  assert.deepEqual(defaultChat.items.map((c) => c.name), ['ngau-nhien']);
});

