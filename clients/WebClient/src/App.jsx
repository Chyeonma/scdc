import React, { lazy, Suspense, useCallback, useEffect, useMemo, useRef, useState, useSyncExternalStore } from 'react';
import { bootstrapSession, sessionStore, getMe, listGroupConversations } from './api.js';
import { initials, ServerRail } from './components/ServerRail.jsx';
import { SubSidebar } from './components/SubSidebar.jsx';
import { ChatHeader } from './components/ChatHeader.jsx';
import { GroupSettings } from './components/GroupSettings.jsx';
import { ChatMemberProfile } from './components/ChatMemberProfile.jsx';
import { ChatSidebarResize, useChatSidebarWidth } from './components/ChatSidebarResize.jsx';
import { UserSettingsModal } from './components/UserSettingsModal.jsx';
import { CreateServerModal } from './components/CreateServerModal.jsx';
import { CreateDmModal } from './components/CreateDmModal.jsx';
import { AuthScreen } from './components/AuthScreen.jsx';
import { EmailVerificationScreen } from './components/EmailVerificationScreen.jsx';
import { PasswordResetScreen } from './components/PasswordResetScreen.jsx';
import { readEmailLink, leaveEmailLink } from './auth/emailLink.js';
import { DmChat } from './components/DmChat.jsx';
import { useConversationInbox } from './useConversationInbox.js';
import { useCommunityList } from './community/useCommunityList.js';
import { CommunityList, CommunityDetail } from './community/CommunityViews.jsx';
import { CommunityDiscovery } from './community/CommunityDiscovery.jsx';
import { CommunityRoles } from './community/CommunityRoles.jsx';
import { CommunityChannels } from './community/CommunityChannels.jsx';
import { CommunityAdmission, CommunityInvitations } from './community/CommunityAdmission.jsx';
import { InvitationLanding } from './community/InvitationLanding.jsx';
import { readInvitationLink } from './community/invitationLink.js';
import { IS_CHANNEL_CHAT_MOCK } from './community/channelChatConfig.js';
import { ChannelChatMockWorkspace } from './community/ChannelChatMockWorkspace.jsx';
import { readPending } from './community/pendingCreate.js';
import { mediaEnabled, useMediaCall } from './media/useMediaCall.js';
import { ThemeBackdrop } from './theme/ThemeBackdrop.jsx';
const MediaCall = lazy(() => import('./media/MediaCall.jsx').then(module => ({ default: module.MediaCall })));
import './chat.css';
import './community/community.css';

const initialEmailLink = readEmailLink(window);
const initialInvitationLink = readInvitationLink(window);

export default function App() {
  if (IS_CHANNEL_CHAT_MOCK) {
    return <ChannelChatMockWorkspace />;
  }
  const session = useSyncExternalStore(sessionStore.subscribe, sessionStore.getSnapshot);
  const [bootstrapping, setBootstrapping] = useState(() => !sessionStore.getSnapshot());
  const [emailLink, setEmailLink] = useState(initialEmailLink);
  const [invitationLink, setInvitationLink] = useState(initialInvitationLink);
  const [authEntry, setAuthEntry] = useState(null);
  const [linkRevision, setLinkRevision] = useState(0);
  const activeEmailLink = useRef(initialEmailLink);
  useEffect(() => {
    let cancelled = false;
    if (sessionStore.getSnapshot()) {
      setBootstrapping(false);
      return undefined;
    }
    void bootstrapSession().finally(() => {
      if (!cancelled) setBootstrapping(false);
    });
    return () => { cancelled = true; };
  }, []);
  useEffect(() => {
    const navigate = (event) => {
      // Fragment navigation can emit popstate followed by hashchange. The first
      // event already erased the fragment; never replace that token with an empty read.
      if (event.newURL && event.newURL !== window.location.href) return;
      const next = readEmailLink(window);
      if (!next) {
        const invitation = readInvitationLink(window);
        if (invitation) setInvitationLink(previous => { if (previous) previous.token = null; return invitation; });
      }
      if (!next) return;
      if (activeEmailLink.current) activeEmailLink.current.token = null;
      activeEmailLink.current = next;
      setEmailLink(next);
      setLinkRevision(value => value + 1);
    };
    window.addEventListener('hashchange', navigate);
    window.addEventListener('popstate', navigate);
    return () => {
      window.removeEventListener('hashchange', navigate);
      window.removeEventListener('popstate', navigate);
    };
  }, []);
  const LinkScreen = emailLink?.kind === 'reset' ? PasswordResetScreen : EmailVerificationScreen;
  if (emailLink) return <LinkScreen key={linkRevision} link={emailLink} onLeave={(entry) => {
    if (activeEmailLink.current !== emailLink) return;
    leaveEmailLink(window, emailLink);
    activeEmailLink.current = null;
    setAuthEntry(entry);
    setEmailLink(null);
  }} />;
  if (invitationLink) return <InvitationLanding session={session} link={invitationLink} onLeave={server => {
    invitationLink.token = null; setInvitationLink(null);
    window.history.replaceState(null, '', server ? `/#community/${server}` : '/#communities');
  }} />;
  if (authEntry) return <AuthScreen entry={authEntry} onAuthenticated={() => setAuthEntry(null)} />;
  if (bootstrapping && !session) return <main className="auth-shell" role="status">Đang khôi phục phiên…</main>;
  // Actor changes unmount private state and cancel pending requests.
  return <Application key={session?.user?.id || 'anonymous'} session={session} onAuthRequired={entry => {
    if (!sessionStore.getSnapshot()) setAuthEntry(entry);
  }} />;
}

function Application({ session, onAuthRequired }) {
  const actorId = session?.user?.id;
  const media = useMediaCall(actorId);
  const list = useCommunityList(actorId);
  const inbox = useConversationInbox(actorId);
  const [groupMode, setGroupMode] = useState(false);
  const [groupsOpened, setGroupsOpened] = useState(false);
  const groupInbox = useConversationInbox(groupsOpened ? actorId : null, listGroupConversations);
  const refreshGroups = groupInbox.refreshInBackground;
  const loadedGroupCount = groupInbox.items.length;
  const [route, setRoute] = useState(window.location.hash);
  const communityRoute = /^#community\/([^/]+)(\/(?:roles|channels|settings))?$/.exec(route);
  const activeServerId = communityRoute?.[1] || null;
  const isRoleManagement = communityRoute?.[2] === '/roles';
  const isChannels = communityRoute?.[2] === '/channels';
  const isAdmission = communityRoute?.[2] === '/settings';
  const isInvitations = route === '#invitations';
  const isDiscovery = route === '#discover' || route.startsWith('#discover?');
  const discoveryQuery = isDiscovery ? new URLSearchParams(route.split('?')[1] || '').get('q') || '' : '';
  const [communityReturnTo, setCommunityReturnTo] = useState('#communities');
  const isHomeActive = route === '#home';
  const [hasPending, setHasPending] = useState(false);
  const checkPending = useCallback(() => {
    try { setHasPending(Boolean(actorId && readPending(window.sessionStorage, actorId))); }
    catch { setHasPending(Boolean(actorId)); }
  }, [actorId]);
  useEffect(() => {
    const navigate = () => setRoute(window.location.hash);
    window.addEventListener('hashchange', navigate);
    checkPending();
    return () => window.removeEventListener('hashchange', navigate);
  }, [checkPending]);
  function selectServer(id) {
    setCommunityReturnTo(isDiscovery ? route : '#communities');
    window.location.hash = `community/${id}`;
  }
  function setIsHomeActive(value) { window.location.hash = value ? 'home' : 'communities'; }

  const [toast, setToast] = useState(null);
  const toastTimer = useRef(null);
  const notify = useCallback((type, message) => {
    clearTimeout(toastTimer.current);
    setToast({ type, message });
    toastTimer.current = setTimeout(() => setToast(null), 4500);
  }, []);
  useEffect(() => () => clearTimeout(toastTimer.current), []);
  const [currentUser, setCurrentUser] = useState(null);
  const [userStatus, setUserStatus] = useState('online');
  const [activeDmId, setActiveDmId] = useState(null);
  const [activeGroupId, setActiveGroupId] = useState(null);
  const [groupSettingsId, setGroupSettingsId] = useState(null);
  const [connectionState, setConnectionState] = useState('offline');
  const [showUserSettings, setShowUserSettings] = useState(false);
  const [showCreateServer, setShowCreateServer] = useState(false);
  const [showCreateDm, setShowCreateDm] = useState(false);
  const [threadOpen, setThreadOpen] = useState(false);
  const [memberProfile, setMemberProfile] = useState(null);
  const [inboxWidth, setInboxWidth] = useChatSidebarWidth('scdc.chat.inboxWidth', 300);
  const searchTrigger = useRef(null);
  const dms = useMemo(() => inbox.items.map(conversation => ({ ...conversation,
    spaceId: conversation.id, spaceType: 1,
    user: conversation.participants.find(user => user.id !== actorId),
  })), [inbox.items, actorId]);
  const activeDm = dms.find(dm => dm.spaceId === activeDmId) || dms[0];
  const groups = useMemo(() => groupInbox.items.map(group => ({ ...group, spaceId: group.id, spaceType: 2 })), [groupInbox.items]);
  const activeGroup = groups.find(group => group.id === activeGroupId) || groups[0];
  const settingsGroup = isHomeActive && groupMode ? groups.find(group => group.id === groupSettingsId) : null;
  const selectedGroupId = activeGroup?.id;
  const conversation = groupMode ? activeGroup : activeDm;
  const conversationTitle = conversation?.name || conversation?.user?.displayName || conversation?.user?.username;

  const openConversationSearch = useCallback(() => {
    searchTrigger.current = document.activeElement;
    setShowCreateDm(true);
  }, []);

  function closeConversationSearch() {
    setShowCreateDm(false);
    requestAnimationFrame(() => searchTrigger.current?.focus());
  }

  useEffect(() => {
    if (!actorId || !isHomeActive || showCreateDm || showUserSettings || showCreateServer || memberProfile) return;
    const openSearch = event => {
      if ((event.ctrlKey || event.metaKey) && event.key.toLowerCase() === 'k') {
        event.preventDefault();
        openConversationSearch();
      }
    };
    window.addEventListener('keydown', openSearch);
    return () => window.removeEventListener('keydown', openSearch);
  }, [actorId, isHomeActive, showCreateDm, showUserSettings, showCreateServer, memberProfile, openConversationSearch]);

  useEffect(() => {
    if (!actorId || !isHomeActive) return;
    const refreshDms = inbox.refreshInBackground;
    const loadedDmCount = inbox.items.length;
    const selectedDmId = activeDm?.id;
    const check = () => {
      if (document.visibilityState !== 'visible') return;
      if (groupMode) refreshGroups(loadedGroupCount, selectedGroupId);
      else refreshDms(loadedDmCount, selectedDmId);
    };
    const steadyMs = (groupMode ? groupInbox.status : inbox.status) === 'error' ? 3500 : 8000;
    const timer = window.setInterval(check, steadyMs);
    window.addEventListener('focus', check);
    document.addEventListener('visibilitychange', check);
    return () => {
      window.clearInterval(timer);
      window.removeEventListener('focus', check);
      document.removeEventListener('visibilitychange', check);
    };
  }, [actorId, isHomeActive, groupMode, refreshGroups, loadedGroupCount, selectedGroupId, groupInbox.status,
    inbox.refreshInBackground, inbox.items.length, activeDm?.id, inbox.status]);

  function selectInbox(showGroups) {
    if (showGroups) {
      if (groupsOpened) refreshGroups(loadedGroupCount, selectedGroupId);
      else setGroupsOpened(true);
    }
    setGroupMode(showGroups);
  }

  function selectConversation(id) {
    if (groupMode) setActiveGroupId(id);
    else setActiveDmId(id);
    setThreadOpen(true);
  }

  useEffect(() => {
    if (!actorId) return;
    let disposed = false;
    setCurrentUser(session.user);
    getMe().then(user => { if (!disposed && user?.id === actorId) setCurrentUser(user); }).catch(() => {});
    return () => { disposed = true; };
  }, [session, actorId]);
  useEffect(() => {
    setActiveDmId(previous => dms.some(dm => dm.spaceId === previous) ? previous : dms[0]?.spaceId ?? null);
  }, [dms]);

  function handleOpenedConversation(conversation) {
    if (sessionStore.getSnapshot()?.user?.id !== actorId) return;
    if (groupMode) {
      groupInbox.opened(conversation);
    } else {
      inbox.opened(conversation);
    }
    selectConversation(conversation.id);
    setIsHomeActive(true);
    setShowCreateDm(false);
  }
  function handleCreateServer(server) {
    list.reload();
    selectServer(server.id);
    notify('success', `Đã xác nhận cộng đồng "${server.name}".`);
  }
  const toastView = toast && <div className="toast-container">
    <div className={`toast toast--${toast.type}`} role={toast.type === 'error' ? 'alert' : 'status'}>
      <span>{toast.message}</span>
      <button type="button" className="toast-close-btn" onClick={() => setToast(null)}>✕</button>
    </div>
  </div>;
  if (!session) return <><AuthScreen notify={notify} />{toastView}</>;

  return <div className="app-stage"><ThemeBackdrop /><div className={`app-shell ${isHomeActive ? 'chat-shell' : 'community-shell'}${isHomeActive && threadOpen && conversation ? ' is-thread-open' : ''}`}
    style={isHomeActive ? { '--chat-inbox-width': `${inboxWidth}px` } : undefined}>
    <ServerRail servers={list.items} activeServerId={activeServerId} isHomeActive={isHomeActive}
      onSelectHome={() => { setThreadOpen(false); setIsHomeActive(true); }} onSelectOverview={() => setIsHomeActive(false)}
      onSelectServer={selectServer} onOpenCreateServer={() => setShowCreateServer(true)} />
    {isHomeActive && <SubSidebar isHomeActive={true} dms={groupMode ? groups : dms} inbox={groupMode ? groupInbox : inbox}
      groupMode={groupMode} onSelectInbox={selectInbox}
      activeDmId={conversation?.id} onSelectDm={selectConversation} onOpenCreateDm={openConversationSearch}
      currentUser={currentUser} onOpenUserSettings={() => setShowUserSettings(true)}
      userStatus={userStatus} onChangeStatus={setUserStatus} />}
    {isHomeActive && <ChatSidebarResize width={inboxWidth} onChange={setInboxWidth} />}
      {!isHomeActive && <div className={`community-workspace${activeServerId && !isRoleManagement && !isAdmission ? ' is-channels-fullscreen' : ''}`}>
        {(!activeServerId || isRoleManagement || isAdmission) && <div className="community-toolbar">
          <nav className="community-tabs" aria-label="Điều hướng cộng đồng">
            <a href="#communities" aria-current={!isDiscovery && !isInvitations ? 'page' : undefined}>Của tôi</a>
            <a href="#discover" aria-current={isDiscovery ? 'page' : undefined}>Khám phá</a>
          </nav>
          <button className="community-account" type="button" aria-label="Cài đặt tài khoản" title="Cài đặt tài khoản"
            onClick={() => setShowUserSettings(true)}>
            <span className="chat-avatar" aria-hidden="true">{initials(currentUser?.displayName || session.user.username)}</span>
            <span>{currentUser?.displayName || session.user.username}</span>
          </button>
        </div>}
        {hasPending && <div className="community-pending" role="status">
          <span>Có yêu cầu tạo chưa được xác nhận.</span>
          <button className="btn btn--secondary" onClick={() => setShowCreateServer(true)}>Tiếp tục yêu cầu</button>
        </div>}
        {activeServerId
          ? isRoleManagement
            ? <CommunityRoles key={`${actorId}:${activeServerId}`} actorId={actorId} serverId={activeServerId}
              onBack={() => { window.location.hash = `community/${activeServerId}`; }} />
            : isAdmission
              ? <CommunityAdmission key={`${actorId}:${activeServerId}`} actorId={actorId} serverId={activeServerId}
                onBack={() => { window.location.hash = `community/${activeServerId}`; }} />
            : isChannels
              ? <CommunityChannels key={`${actorId}:${activeServerId}:channels`} actorId={actorId} author={currentUser || session.user}
                serverId={activeServerId}
                notify={notify}
                onManage={() => { window.location.hash = `community/${activeServerId}/roles`; }}
                onSettings={() => { window.location.hash = `community/${activeServerId}/settings`; }}
                onOpenProfile={setMemberProfile}
                onOpenUserSettings={() => setShowUserSettings(true)}
                onBack={() => { window.location.hash = communityReturnTo; }}
                backLabel={communityReturnTo.startsWith('#discover') ? '← Kết quả tìm kiếm' : '← Cộng đồng của tôi'} />
              : <CommunityDetail key={`${actorId}:${activeServerId}`} actorId={actorId} author={currentUser || session.user}
                serverId={activeServerId}
                notify={notify}
                onBack={() => { window.location.hash = communityReturnTo; }}
                onJoined={list.reload}
                onManage={() => { window.location.hash = `community/${activeServerId}/roles`; }}
                onSettings={() => { window.location.hash = `community/${activeServerId}/settings`; }}
                onOpenProfile={setMemberProfile}
                onOpenUserSettings={() => setShowUserSettings(true)}
                backLabel={communityReturnTo.startsWith('#discover') ? '← Kết quả tìm kiếm' : '← Cộng đồng của tôi'} />
          : isInvitations
            ? <CommunityInvitations actorId={actorId} onBack={() => setIsHomeActive(false)} onSelect={id => { list.reload(); selectServer(id); }} />
          : isDiscovery
            ? <CommunityDiscovery key={`${actorId}:${discoveryQuery}`} actorId={actorId} query={discoveryQuery} onSelect={selectServer}
              onSearch={(query) => { window.location.hash = `discover?${new URLSearchParams({ q: query })}`; }}
              onBack={() => setIsHomeActive(false)} />
            : <CommunityList list={list} onSelect={selectServer} onCreate={() => setShowCreateServer(true)}
              onInvitations={() => { window.location.hash = 'invitations'; }}
              onDiscover={() => { window.location.hash = 'discover'; }} />}
      </div>}


    {isHomeActive && <main className="main-chat">
      <ChatHeader title={conversationTitle || (groupMode ? 'Chat nhóm' : 'Tin nhắn trực tiếp')}
        topic={groupMode ? activeGroup && `${activeGroup.memberCount} thành viên` : activeDm?.user && `@${activeDm.user.username}`}
        icon={conversationTitle ? initials(conversationTitle) : groupMode ? '#' : '@'}
        onOpenProfile={!groupMode && activeDm?.user ? () => setMemberProfile(activeDm.user) : undefined}
        onBack={threadOpen ? () => setThreadOpen(false) : undefined}
        connectionState={connectionState} showConnectionStatus={Boolean(conversation)}
        onGroupSettings={groupMode && activeGroup ? () => setGroupSettingsId(activeGroup.id) : undefined} isDirectMessage={true}
        callLabel={groupMode ? 'Gọi nhóm' : 'Gọi thoại / video'}
        onCall={mediaEnabled && conversation ? () => groupMode ? media.startGroup(selectedGroupId) : media.start(activeDm.user.id) : undefined}
        canCall={!!(groupMode ? selectedGroupId : activeDm?.user?.id) && media.ready && !media.busy && !media.pending && (!media.call || media.call.status === 'ended')} />
      <DmChat key={actorId} actorId={actorId} author={currentUser || session.user}
        conversation={conversation} groupMode={groupMode} threadOpen={threadOpen} onStart={openConversationSearch} onOpenProfile={setMemberProfile}
        notify={notify} onCommitted={groupMode ? undefined : inbox.refresh} onConnectionState={setConnectionState} />
    </main>}
    {settingsGroup && <GroupSettings key={settingsGroup.id} group={settingsGroup} actorId={actorId}
      onClose={() => setGroupSettingsId(null)}
      onRenamed={updated => {
        groupInbox.opened(updated);
        setGroupSettingsId(null);
        notify('success', 'Đã lưu tên nhóm.');
      }}
      onDeleted={id => {
        void groupInbox.removed(id);
        setGroupSettingsId(null);
        setActiveGroupId(null);
        setThreadOpen(false);
        notify('success', 'Đã xóa nhóm.');
      }} />}
      {/* USER SETTINGS MODAL */}
      {showUserSettings && (
        <UserSettingsModal
          currentUser={currentUser || session.user}
          onClose={() => setShowUserSettings(false)}
          onUserUpdated={(updated) => setCurrentUser(updated)}
          notify={notify}
          onAuthRequired={onAuthRequired}
        />
      )}

      {showCreateServer && <CreateServerModal
        actorId={actorId}
        onClose={() => setShowCreateServer(false)}
        onCreateServer={handleCreateServer}
        onPendingChange={checkPending}
      />}


    {showCreateDm && <CreateDmModal group={groupMode} onClose={closeConversationSearch} onOpened={handleOpenedConversation} />}
    {memberProfile && <ChatMemberProfile person={memberProfile} ownProfile={memberProfile.id === actorId}
      onClose={() => setMemberProfile(null)}
      onSettings={() => { setMemberProfile(null); setShowUserSettings(true); }}
      onOpened={conversation => {
        if (sessionStore.getSnapshot()?.user?.id !== actorId) return;
        inbox.opened(conversation);
        setActiveDmId(conversation.id);
        setGroupMode(false);
        setThreadOpen(true);
        setMemberProfile(null);
      }} />}
    {toastView}
    {mediaEnabled && <Suspense fallback={null}><MediaCall media={media} actorId={actorId} /></Suspense>}
  </div></div>;
}
