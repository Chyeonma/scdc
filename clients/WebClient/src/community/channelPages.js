const STORAGE_PREFIX = 'scdc.channel.pages.v1';
const SERVER_CATEGORY_PREFIX = 'scdc.server.categories.v1';

const storageKey = (actorId, serverId, channelId) =>
  `${STORAGE_PREFIX}:${actorId}:${serverId}:${channelId}`;

const categoryStorageKey = (serverId) => `${SERVER_CATEGORY_PREFIX}:${serverId}`;

const uid = () =>
  typeof crypto !== 'undefined' && typeof crypto.randomUUID === 'function'
    ? crypto.randomUUID()
    : `p-${Date.now()}-${Math.random().toString(36).slice(2, 8)}`;

export const QUICK_CHANNEL_TEMPLATES = [
  {
    id: 'welcome',
    icon: '👋',
    label: 'Chào mừng',
    name: 'chao-mung',
    topic: 'Không gian chào đón thành viên mới, giới thiệu bản thân và hướng dẫn bắt đầu nhanh.',
  },
  {
    id: 'announcements',
    icon: '📢',
    label: 'Thông báo',
    name: 'thong-bao',
    topic: 'Cập nhật tin tức quan trọng, lịch trình và thông báo chính thức của cộng đồng.',
  },
  {
    id: 'general',
    icon: '💬',
    label: 'Thảo luận chung',
    name: 'thao-luan-chung',
    topic: 'Trao đổi hàng ngày, chia sẻ câu chuyện và kết nối giữa các thành viên.',
  },
  {
    id: 'resources',
    icon: '📚',
    label: 'Tài liệu',
    name: 'tai-lieu-chung',
    topic: 'Tổng hợp tài liệu tham khảo, biểu mẫu và các liên kết hữu ích.',
  },
  {
    id: 'qna',
    icon: '❓',
    label: 'Hỏi đáp & Hỗ trợ',
    name: 'hoi-dap-ho-tro',
    topic: 'Đặt câu hỏi, giải đáp thắc mắc và hỗ trợ lẫn nhau trong quá trình làm việc.',
  },
];

export const PAGE_TEMPLATE_CATALOG = [
  {
    key: 'checklist',
    icon: '✅',
    title: 'Việc cần làm',
    description: 'Danh sách đầu việc có thanh tiến độ, đánh dấu hoàn thành trực tiếp.',
    build: () => ({
      id: `checklist-${uid().slice(0, 8)}`,
      kind: 'checklist',
      icon: '✅',
      title: 'Việc cần làm',
      subtitle: 'Theo dõi các hạng mục đang triển khai trong phòng.',
      removable: true,
      items: [
        { id: uid(), text: 'Thống nhất mục tiêu và phạm vi công việc tuần này', done: true },
        { id: uid(), text: 'Cập nhật tài liệu hướng dẫn tại trang Tài liệu', done: false },
        { id: uid(), text: 'Tổng hợp phản hồi từ các thành viên trong phòng', done: false },
      ],
    }),
  },
  {
    key: 'schedule',
    icon: '📅',
    title: 'Lịch hẹn & Sự kiện',
    description: 'Bảng lịch sinh hoạt, họp nhóm và các mốc thời gian sắp tới.',
    build: () => ({
      id: `schedule-${uid().slice(0, 8)}`,
      kind: 'resources',
      icon: '📅',
      title: 'Lịch hẹn & Sự kiện',
      subtitle: 'Các buổi trao đổi và mốc thời gian đáng chú ý của phòng.',
      removable: true,
      addLabel: 'Thêm mốc sự kiện',
      items: [
        { id: uid(), title: 'Họp đồng bộ đầu tuần', url: 'Thứ Hai · 09:00 – 09:30', tag: 'Định kỳ' },
        { id: uid(), title: 'Tổng kết & chia sẻ kinh nghiệm', url: 'Thứ Sáu · 16:30 – 17:00', tag: 'Sự kiện' },
      ],
    }),
  },
  {
    key: 'notes',
    icon: '💡',
    title: 'Ghi chú & Ý tưởng',
    description: 'Trang ghi nhanh biên bản cuộc họp, ý tưởng mới và đề xuất.',
    build: () => ({
      id: `notes-${uid().slice(0, 8)}`,
      kind: 'doc',
      icon: '💡',
      title: 'Ghi chú & Ý tưởng',
      subtitle: 'Lưu nhanh những ý tưởng hay để không bị trôi theo dòng tin nhắn.',
      removable: true,
      highlights: ['Đề xuất mới', 'Ghi chú nhanh', 'Điểm cần lưu ý'],
      content:
        '• Ý tưởng 1: Tối ưu quy trình phối hợp giữa các nhóm.\n• Ý tưởng 2: Tổ chức buổi chia sẻ ngắn mỗi hai tuần.\n• Bấm "Chỉnh sửa trang" để bổ sung nội dung của bạn.',
    }),
  },
  {
    key: 'faq',
    icon: '❓',
    title: 'Câu hỏi thường gặp',
    description: 'Giải đáp sẵn các thắc mắc phổ biến cho thành viên mới vào phòng.',
    build: () => ({
      id: `faq-${uid().slice(0, 8)}`,
      kind: 'resources',
      icon: '❓',
      title: 'Hỏi đáp nhanh (FAQ)',
      subtitle: 'Các câu hỏi phổ biến để thành viên tra cứu ngay không cần hỏi lại.',
      removable: true,
      addLabel: 'Thêm câu hỏi & giải đáp',
      items: [
        { id: uid(), title: 'Làm sao để tìm lại tin nhắn hoặc tài liệu quan trọng?', url: 'Mở tab Tài liệu hoặc dùng nút Tải tin cũ hơn trong Trò chuyện.', tag: 'Hướng dẫn' },
        { id: uid(), title: 'Ai có quyền thêm thành viên hoặc đổi quyền xem phòng?', url: 'Chủ cộng đồng hoặc thành viên có quyền Quản lý quyền xem phòng trong tab Cài đặt.', tag: 'Quyền hạn' },
      ],
    }),
  },
  {
    key: 'custom',
    icon: '📄',
    title: 'Trang tùy chỉnh',
    description: 'Tạo trang nội dung riêng với tiêu đề và bố cục theo nhu cầu của phòng.',
    build: (options = {}) => ({
      id: `custom-${uid().slice(0, 8)}`,
      kind: 'doc',
      icon: options.icon || '📄',
      title: options.title?.trim() || 'Trang mới',
      subtitle: options.subtitle?.trim() || 'Trang thông tin tùy chỉnh của phòng.',
      removable: true,
      highlights: ['Thông tin chính'],
      content: options.content?.trim() || 'Nhập nội dung cần lưu trữ cho phòng tại đây…',
    }),
  },
];

export function buildPresetChannelPages(channelName = 'phòng', topic = '') {
  return [
    {
      id: 'overview',
      kind: 'doc',
      icon: '📌',
      title: 'Tổng quan',
      subtitle: topic || `Điểm bắt đầu nhanh cho mọi thành viên trong #${channelName}.`,
      removable: false,
      highlights: ['Mục tiêu rõ ràng', 'Trao đổi văn minh', 'Ghim thông tin cốt lõi'],
      content: [
        `Chào mừng bạn đến với không gian #${channelName}!`,
        topic ? `• Chủ đề trọng tâm: ${topic}` : '• Dùng trang này để tóm tắt mục đích hoạt động và quy ước chung của phòng.',
        '• Các tài liệu, liên kết quan trọng nên ghim sang tab "Tài liệu" để mọi người tra cứu nhanh.',
        '• Cần mở rộng không gian? Bấm "+ Thêm trang" trên thanh tab để gắn thêm Việc cần làm, Lịch hẹn hoặc FAQ.',
      ].join('\n'),
    },
    {
      id: 'resources',
      kind: 'resources',
      icon: '📚',
      title: 'Tài liệu',
      subtitle: 'Các liên kết, hướng dẫn và biểu mẫu dùng chung trong phòng.',
      removable: false,
      addLabel: 'Thêm tài liệu / liên kết',
      items: [
        {
          id: 'res-guide',
          title: 'Hướng dẫn sử dụng phòng thảo luận',
          url: 'Nhắn tin trực tiếp tại tab Trò chuyện, hoặc chuyển tab để xem nội dung tổng hợp.',
          tag: 'Bắt đầu',
        },
        {
          id: 'res-rules',
          title: 'Quy ước đặt tên & chia sẻ thông tin',
          url: 'Giữ trao đổi ngắn gọn, đúng chủ đề; tài liệu dài đặt tại đây để dễ tìm.',
          tag: 'Quy ước',
        },
      ],
    },
  ];
}

function persist(storage, actorId, serverId, channelId, pages) {
  if (!storage || !actorId || !serverId || !channelId) return;
  try {
    storage.setItem(storageKey(actorId, serverId, channelId), JSON.stringify(pages));
  } catch {
    // Restricted or full storage must never interrupt UI state updates.
  }
}

export function loadChannelPages(storage, actorId, serverId, channelId, channelName = 'phòng', topic = '') {
  const fallback = buildPresetChannelPages(channelName, topic);
  if (!storage || !actorId || !serverId || !channelId) return fallback;
  try {
    const raw = storage.getItem(storageKey(actorId, serverId, channelId));
    if (!raw) return fallback;
    const parsed = JSON.parse(raw);
    if (!Array.isArray(parsed) || parsed.length === 0) return fallback;
    return parsed;
  } catch {
    return fallback;
  }
}

export function addChannelPageFromTemplate(storage, actorId, serverId, channelId, currentPages, templateKey, options = {}) {
  const entry = PAGE_TEMPLATE_CATALOG.find((t) => t.key === templateKey) || PAGE_TEMPLATE_CATALOG[PAGE_TEMPLATE_CATALOG.length - 1];
  const created = entry.build(options);
  const pages = [...currentPages, created];
  persist(storage, actorId, serverId, channelId, pages);
  return { pages, created };
}

export function updateChannelPage(storage, actorId, serverId, channelId, currentPages, pageId, patch) {
  const pages = currentPages.map((page) => (page.id === pageId ? { ...page, ...patch } : page));
  persist(storage, actorId, serverId, channelId, pages);
  return pages;
}

export function toggleChecklistItem(storage, actorId, serverId, channelId, currentPages, pageId, itemId) {
  const pages = currentPages.map((page) => {
    if (page.id !== pageId || !Array.isArray(page.items)) return page;
    return {
      ...page,
      items: page.items.map((item) => (item.id === itemId ? { ...item, done: !item.done } : item)),
    };
  });
  persist(storage, actorId, serverId, channelId, pages);
  return pages;
}

export function addChecklistItem(storage, actorId, serverId, channelId, currentPages, pageId, text) {
  const trimmed = text?.trim();
  if (!trimmed) return currentPages;
  const pages = currentPages.map((page) => {
    if (page.id !== pageId || !Array.isArray(page.items)) return page;
    return {
      ...page,
      items: [...page.items, { id: uid(), text: trimmed, done: false }],
    };
  });
  persist(storage, actorId, serverId, channelId, pages);
  return pages;
}

export function addResourceItem(storage, actorId, serverId, channelId, currentPages, pageId, { title, url, tag }) {
  const cleanTitle = title?.trim();
  if (!cleanTitle) return currentPages;
  const pages = currentPages.map((page) => {
    if (page.id !== pageId || !Array.isArray(page.items)) return page;
    return {
      ...page,
      items: [
        ...page.items,
        {
          id: uid(),
          title: cleanTitle,
          url: url?.trim() || '',
          tag: tag?.trim() || 'Chung',
        },
      ],
    };
  });
  persist(storage, actorId, serverId, channelId, pages);
  return pages;
}

export function removeChannelPage(storage, actorId, serverId, channelId, currentPages, pageId) {
  const target = currentPages.find((p) => p.id === pageId);
  if (!target || target.removable === false) return currentPages;
  const pages = currentPages.filter((p) => p.id !== pageId);
  persist(storage, actorId, serverId, channelId, pages);
  return pages;
}

export function purgeChannelPages(storage, actorId, serverId, channelId) {
  if (!storage || !actorId || !serverId || !channelId) return;
  try {
    storage.removeItem(storageKey(actorId, serverId, channelId));
  } catch {
    // Ignore restricted storage errors.
  }
}

export const DISCORD_CHANNEL_CATEGORIES = [
  {
    id: 'info',
    label: 'THÔNG TIN & BẮT ĐẦU',
    defaultTemplate: QUICK_CHANNEL_TEMPLATES[1],
  },
  {
    id: 'chat',
    label: 'KÊNH TRÒ CHUYỆN',
    defaultTemplate: QUICK_CHANNEL_TEMPLATES[2],
  },
  {
    id: 'support',
    label: 'HOẠT ĐỘNG & HỖ TRỢ',
    defaultTemplate: QUICK_CHANNEL_TEMPLATES[4],
  },
];

const INFO_NAME_PATTERN = /(chao-mung|welcome|thong-bao|announce|noi-quy|rules|tai-lieu|huong-dan|gioi-thieu|pinned|tong-quan)/i;
const SUPPORT_NAME_PATTERN = /(hoi-dap|ho-tro|qna|faq|gop-y|bao-loi|bug|help|lich-hen|su-kien|event|task|phan-cong)/i;

export function categorizeChannelName(rawName = '') {
  const normalized = String(rawName)
    .normalize('NFD')
    .replace(/[\u0300-\u036f]/g, '')
    .toLowerCase();
  if (INFO_NAME_PATTERN.test(normalized)) return 'info';
  if (SUPPORT_NAME_PATTERN.test(normalized)) return 'support';
  return 'chat';
}

export function groupChannelsByCategory(channels = [], categoryState = null) {
  const customCategories = Array.isArray(categoryState?.customCategories) ? categoryState.customCategories : [];
  const assignments = categoryState?.assignments && typeof categoryState.assignments === 'object'
    ? categoryState.assignments
    : {};
  const allCategories = [...DISCORD_CHANNEL_CATEGORIES, ...customCategories];
  const validIds = new Set(allCategories.map((cat) => cat.id));
  const buckets = new Map(allCategories.map((cat) => [cat.id, []]));

  for (const ch of channels) {
    const byId = ch?.id ? assignments[ch.id] : null;
    const byName = assignments[normalizeKey(ch?.name)];
    const assigned = validIds.has(byId) ? byId : validIds.has(byName) ? byName : categorizeChannelName(ch?.name);
    buckets.get(assigned)?.push(ch);
  }
  return allCategories.map((cat) => ({
    ...cat,
    items: buckets.get(cat.id) || [],
  }));
}

export function loadServerCategories(storage, serverId) {
  const emptyState = { customCategories: [], assignments: {} };
  if (!storage || !serverId) return emptyState;
  try {
    const raw = storage.getItem(categoryStorageKey(serverId));
    if (!raw) return emptyState;
    const parsed = JSON.parse(raw);
    return {
      customCategories: Array.isArray(parsed?.customCategories)
        ? parsed.customCategories.filter((c) => c?.id && c?.label)
        : [],
      assignments: parsed?.assignments && typeof parsed.assignments === 'object' ? parsed.assignments : {},
    };
  } catch {
    return emptyState;
  }
}

function saveServerCategories(storage, serverId, nextState) {
  if (!storage || !serverId) return;
  try {
    storage.setItem(categoryStorageKey(serverId), JSON.stringify(nextState));
  } catch {
    // Ignore storage errors so UI state updates remain uninterrupted.
  }
}

export function addServerCategory(storage, serverId, rawLabel) {
  const trimmed = String(rawLabel || '').trim();
  const current = loadServerCategories(storage, serverId);
  if (!trimmed) return { state: current, created: null };
  const label = trimmed.toLocaleUpperCase('vi-VN');
  const existing = [...DISCORD_CHANNEL_CATEGORIES, ...current.customCategories].find(
    (cat) => normalizeKey(cat.label) === normalizeKey(label),
  );
  if (existing) return { state: current, created: existing };
  const created = {
    id: `cat-${uid().slice(0, 8)}`,
    label,
    custom: true,
    defaultTemplate: null,
  };
  const nextState = {
    ...current,
    customCategories: [...current.customCategories, created],
  };
  saveServerCategories(storage, serverId, nextState);
  return { state: nextState, created };
}

export function assignChannelCategory(storage, serverId, channelKeys, categoryId) {
  const current = loadServerCategories(storage, serverId);
  if (!categoryId || !channelKeys) return current;
  const validIds = new Set([
    ...DISCORD_CHANNEL_CATEGORIES.map((c) => c.id),
    ...current.customCategories.map((c) => c.id),
  ]);
  if (!validIds.has(categoryId)) return current;
  const keys = Array.isArray(channelKeys) ? channelKeys : [channelKeys];
  const nextAssignments = { ...current.assignments };
  for (const key of keys) {
    if (!key) continue;
    const normalized = typeof key === 'string' && key.includes('-') && /^[0-9a-f-]{36}$/i.test(key)
      ? key
      : normalizeKey(key);
    if (normalized) nextAssignments[normalized] = categoryId;
  }
  const nextState = { ...current, assignments: nextAssignments };
  saveServerCategories(storage, serverId, nextState);
  return nextState;
}

export const DISCORD_CHANNEL_PACKS = [
  {
    id: 'discord-community',
    icon: '🌐',
    title: 'Cộng đồng chuẩn Discord',
    subtitle: 'Bộ kênh kinh điển cho cộng đồng giao lưu, thông báo và hỗ trợ thành viên.',
    channels: [
      { category: 'THÔNG TIN & BẮT ĐẦU', name: 'chao-mung', topic: 'Chào đón thành viên mới và hướng dẫn làm quen nhanh với cộng đồng.' },
      { category: 'THÔNG TIN & BẮT ĐẦU', name: 'thong-bao', topic: 'Các thông báo, cập nhật quan trọng từ quản trị viên.' },
      { category: 'THÔNG TIN & BẮT ĐẦU', name: 'tai-lieu-chung', topic: 'Tổng hợp nội quy, tài liệu và liên kết quan trọng.' },
      { category: 'KÊNH TRÒ CHUYỆN', name: 'thao-luan-chung', topic: 'Trò chuyện, chia sẻ hàng ngày giữa tất cả thành viên.' },
      { category: 'HOẠT ĐỘNG & HỖ TRỢ', name: 'hoi-dap-ho-tro', topic: 'Giải đáp thắc mắc và hỗ trợ kỹ thuật cho thành viên.' },
    ],
  },
  {
    id: 'study-project',
    icon: '🎓',
    title: 'Học tập & Nhóm Đồ án',
    subtitle: 'Phân chia rõ thông báo lớp, kho tài liệu, thảo luận bài và phân công việc.',
    channels: [
      { category: 'THÔNG TIN & BẮT ĐẦU', name: 'thong-bao-nhom', topic: 'Lịch học, deadline đồ án và thông báo quan trọng.' },
      { category: 'THÔNG TIN & BẮT ĐẦU', name: 'tai-lieu-hoc-tap', topic: 'Slide, giáo trình, link tham khảo và biểu mẫu.' },
      { category: 'KÊNH TRÒ CHUYỆN', name: 'thao-luan-bai-tap', topic: 'Trao đổi chuyên môn và giải quyết vấn đề chung.' },
      { category: 'HOẠT ĐỘNG & HỖ TRỢ', name: 'phan-cong-task', topic: 'Theo dõi tiến độ đầu việc và báo cáo kết quả.' },
      { category: 'HOẠT ĐỘNG & HỖ TRỢ', name: 'hoi-dap-nhanh', topic: 'Hỏi đáp khúc mắc khi làm bài hoặc cài đặt môi trường.' },
    ],
  },
  {
    id: 'gaming-club',
    icon: '🎮',
    title: 'Gaming & Giải trí',
    subtitle: 'Sảnh chờ tìm đồng đội, thông báo sự kiện giải đấu và khoe khoảnh khắc.',
    channels: [
      { category: 'THÔNG TIN & BẮT ĐẦU', name: 'chao-mung', topic: 'Điểm danh thành viên mới và giới thiệu tựa game yêu thích.' },
      { category: 'HOẠT ĐỘNG & HỖ TRỢ', name: 'su-kien-giai-dau', topic: 'Lịch giao hữu, custom room và hoạt động cuối tuần.' },
      { category: 'KÊNH TRÒ CHUYỆN', name: 'sanh-cho-lobby', topic: 'Tán gẫu tự do và rủ nhau vào trận.' },
      { category: 'KÊNH TRÒ CHUYỆN', name: 'tim-dong-doi', topic: 'Tìm team leo rank, phối hợp theo vai trò.' },
    ],
  },
  {
    id: 'work-team',
    icon: '🚀',
    title: 'Team Làm việc & Kỹ thuật',
    subtitle: 'Không gian làm việc gọn gàng cho standup, kỹ thuật và theo dõi lỗi.',
    channels: [
      { category: 'THÔNG TIN & BẮT ĐẦU', name: 'thong-bao-chung', topic: 'Cập nhật mục tiêu sprint và thông tin toàn nhóm.' },
      { category: 'THÔNG TIN & BẮT ĐẦU', name: 'tai-lieu-du-an', topic: 'Kiến trúc hệ thống, quy chuẩn code và tài liệu API.' },
      { category: 'KÊNH TRÒ CHUYỆN', name: 'daily-cap-nhat', topic: 'Cập nhật nhanh công việc mỗi ngày.' },
      { category: 'KÊNH TRÒ CHUYỆN', name: 'thao-luan-ky-thuat', topic: 'Trao đổi thiết kế, giải pháp và review.' },
      { category: 'HOẠT ĐỘNG & HỖ TRỢ', name: 'bao-loi-gop-y', topic: 'Ghi nhận bug, đề xuất cải tiến giao diện & hiệu năng.' },
    ],
  },
];

const normalizeKey = (name = '') => String(name).trim().normalize('NFC').toLowerCase();

export function filterMissingPackChannels(pack, existingChannels = []) {
  if (!pack || !Array.isArray(pack.channels)) return [];
  const existingSet = new Set(existingChannels.map((c) => normalizeKey(c.name)));
  return pack.channels.filter((ch) => !existingSet.has(normalizeKey(ch.name)));
}

