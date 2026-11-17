import { useEffect, useState, type PropsWithChildren, type ReactNode } from 'react';
import { validateNavigationGroups, type NavigationGroup } from './navigation';
import './app-shell.css';

interface AppShellProps {
  productName: string;
  productMark?: ReactNode;
  environment?: string;
  navigation: readonly NavigationGroup[];
  activeId: string;
  onNavigate: (id: string) => void;
  userLabel: string;
  footer?: ReactNode;
}

export function AppShell({
  productName,
  productMark,
  navigation,
  activeId,
  onNavigate,
  userLabel,
  footer,
  children,
}: PropsWithChildren<AppShellProps>) {
  const [collapsed, setCollapsed] = useState(() => window.localStorage.getItem('iot.sidebarCollapsed') === 'true');
  const [collapsedGroups, setCollapsedGroups] = useState<Record<string, boolean>>(() => readCollapsedGroups(navigation, activeId));
  const [mobileNavigationOpen, setMobileNavigationOpen] = useState(false);
  useEffect(() => validateNavigationGroups(navigation), [navigation]);
  useEffect(() => window.localStorage.setItem('iot.sidebarCollapsed', String(collapsed)), [collapsed]);
  useEffect(() => window.localStorage.setItem('iot.sidebarGroups.v3', JSON.stringify(collapsedGroups)), [collapsedGroups]);
  useEffect(() => {
    const activeGroup = navigation.find((group) => group.items.some((item) => item.id === activeId));
    if (!activeGroup) return;
    setCollapsedGroups(Object.fromEntries(navigation.map((group) => [group.id, group.id !== activeGroup.id])));
    setMobileNavigationOpen(false);
  }, [activeId, navigation]);

  return (
    <div className={`app-shell ${collapsed ? 'app-shell--collapsed' : ''} ${mobileNavigationOpen ? 'app-shell--mobile-nav-open' : ''}`.trim()}>
      <a className="app-shell__skip-link" href="#main-content">跳到主要内容</a>
      <aside className="app-shell__sidebar">
        <div className="app-shell__brand">
          <span className="app-shell__brand-mark">{productMark ?? productName.slice(0, 1)}</span>
          <div className="app-shell__brand-copy">
            <strong>{productName}</strong>
          </div>
          <button
            className="app-shell__mobile-menu"
            type="button"
            aria-label={mobileNavigationOpen ? '关闭主菜单' : '打开主菜单'}
            aria-expanded={mobileNavigationOpen}
            aria-controls="app-shell-navigation"
            onClick={() => setMobileNavigationOpen((value) => !value)}
          >
            <span aria-hidden="true"><i /><i /><i /></span>
          </button>
        </div>
        <nav id="app-shell-navigation" aria-label="主导航">
          {navigation.map((group) => (
            <section
              className="app-shell__nav-group"
              key={group.id}
              aria-label={group.label}
              data-accent={group.accent}
              data-active={group.items.some((item) => item.id === activeId)}
              data-collapsed={Boolean(collapsedGroups[group.id])}
            >
              <button
                className="app-shell__nav-group-toggle"
                type="button"
                aria-expanded={!collapsedGroups[group.id]}
                aria-controls={`nav-group-${group.id}`}
                onClick={() => setCollapsedGroups((current) => {
                  const closeCurrent = !current[group.id];
                  return Object.fromEntries(navigation.map((item) => [item.id, item.id === group.id ? closeCurrent : true]));
                })}
              >
                <span className="app-shell__nav-group-title">
                  {group.icon ? <span className="app-shell__nav-group-icon" aria-hidden="true">{group.icon}</span> : null}
                  <span>{group.label}</span>
                </span>
                <svg className="app-shell__nav-group-chevron" viewBox="0 0 20 20" aria-hidden="true"><path d="m6 8 4 4 4-4" /></svg>
              </button>
              <div className="app-shell__nav-items" id={`nav-group-${group.id}`}>
                {group.items.map((item) => (
                  <a
                    className="app-shell__nav-item"
                    data-active={item.id === activeId}
                    aria-current={item.id === activeId ? 'page' : undefined}
                    key={item.id}
                    href={`#/${item.id}`}
                    onClick={(event) => {
                      if (event.button !== 0 || event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) return;
                      event.preventDefault();
                      onNavigate(item.id);
                      setMobileNavigationOpen(false);
                    }}
                    title={item.description}
                  >
                    <span className="app-shell__nav-icon" aria-hidden="true">{item.icon}</span>
                    <span className="app-shell__nav-copy"><span>{item.label}</span></span>
                    {item.badge ? <span className="app-shell__nav-badge">{item.badge}</span> : null}
                  </a>
                ))}
              </div>
            </section>
          ))}
        </nav>
        <div className="app-shell__user">
          <span className="app-shell__avatar" aria-hidden="true">{userLabel.trim().slice(0, 1).toUpperCase() || 'U'}</span>
          <span className="app-shell__user-copy"><strong>{userLabel}</strong></span>
        </div>
        {footer ? <div className="app-shell__footer">{footer}</div> : null}
      </aside>
      <button
        className="app-shell__collapse"
        type="button"
        aria-label={collapsed ? '展开主菜单' : '收起主菜单'}
        aria-expanded={!collapsed}
        onClick={() => setCollapsed((value) => !value)}
        title={collapsed ? '展开主菜单' : '收起主菜单'}
      >
        <svg viewBox="0 0 20 20" aria-hidden="true">
          <path d="M3 5h14M3 10h8M3 15h14" />
          <path d={collapsed ? 'm13 8 2 2-2 2' : 'm15 8-2 2 2 2'} />
        </svg>
      </button>
      <main id="main-content" className="app-shell__content" tabIndex={-1}>{children}</main>
    </div>
  );
}

function readCollapsedGroups(navigation: readonly NavigationGroup[], activeId: string): Record<string, boolean> {
  try {
    const stored = window.localStorage.getItem('iot.sidebarGroups.v3');
    if (stored) return JSON.parse(stored) as Record<string, boolean>;
  } catch {
    // Fall through to the clean first-run layout.
  }
  const activeGroupId = navigation.find((group) => group.items.some((item) => item.id === activeId))?.id;
  return Object.fromEntries(navigation.map((group) => [group.id, group.id !== activeGroupId]));
}
