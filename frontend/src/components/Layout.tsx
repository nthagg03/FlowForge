import { Activity, GitBranch, LayoutDashboard, LogOut, Menu, Moon, Sun, User, X, Zap } from 'lucide-react';
import { useEffect, useState } from 'react';
import { Link, NavLink, Outlet } from 'react-router-dom';
import { useAuth } from '../features/auth/AuthContext';

type ThemeMode = 'light' | 'dark';

function readInitialTheme(): ThemeMode {
  try {
    return localStorage.getItem('flowforge_theme') === 'dark' ? 'dark' : 'light';
  } catch {
    return 'light';
  }
}

function getDisplayName(email: string): string {
  const local = email.split('@')[0] || 'User';
  return local
    .split(/[._-]+/)
    .filter(Boolean)
    .map((part) => part.charAt(0).toUpperCase() + part.slice(1))
    .join(' ');
}

export function Layout() {
  const { user, logout } = useAuth();
  const [sidebarOpen, setSidebarOpen] = useState(false);
  const [theme, setTheme] = useState<ThemeMode>(readInitialTheme);

  useEffect(() => {
    document.documentElement.dataset.theme = theme;
    try {
      localStorage.setItem('flowforge_theme', theme);
    } catch {
      // Ignore storage errors in restricted browsing contexts.
    }
  }, [theme]);

  const closeSidebar = () => setSidebarOpen(false);
  const toggleTheme = () => setTheme((prev) => (prev === 'light' ? 'dark' : 'light'));

  const displayName = user ? getDisplayName(user.email) : '';
  const initial = displayName ? displayName.charAt(0).toUpperCase() : 'U';

  return (
    <div className="app-shell">
      <div
        className={`sidebar-overlay ${sidebarOpen ? 'open' : ''}`}
        onClick={closeSidebar}
        aria-hidden="true"
      />
      <aside className={`sidebar ${sidebarOpen ? 'open' : ''}`}>
        <div className="sidebar-brand">
          <span className="brand-icon">
            <Zap size={18} fill="currentColor" />
          </span>
          <span>FlowForge</span>
          <button
            type="button"
            className="btn btn-ghost btn-icon mobile-menu-btn"
            style={{ marginLeft: 'auto' }}
            onClick={closeSidebar}
            aria-label="Close navigation"
          >
            <X size={16} />
          </button>
        </div>

        <nav className="sidebar-nav" aria-label="Main navigation">
          <NavLink to="/" end className={({ isActive }) => `nav-link ${isActive ? 'active' : ''}`} onClick={closeSidebar}>
            <LayoutDashboard size={17} />
            <span>Dashboard</span>
          </NavLink>
          <NavLink to="/workflows" className={({ isActive }) => `nav-link ${isActive ? 'active' : ''}`} onClick={closeSidebar}>
            <GitBranch size={17} />
            <span>Workflows</span>
          </NavLink>
          <NavLink to="/executions" className={({ isActive }) => `nav-link ${isActive ? 'active' : ''}`} onClick={closeSidebar}>
            <Activity size={17} />
            <span>Executions</span>
          </NavLink>
          <NavLink to="/account" className={({ isActive }) => `nav-link ${isActive ? 'active' : ''}`} onClick={closeSidebar}>
            <User size={17} />
            <span>Account</span>
          </NavLink>
        </nav>

        {user && (
          <div className="sidebar-user-card">
            <Link
              to="/account"
              onClick={closeSidebar}
              style={{ display: 'flex', alignItems: 'center', gap: 10, flex: 1, minWidth: 0, textDecoration: 'none' }}
              title="Account settings"
            >
              <span className="avatar-circle" aria-hidden="true">
                {initial}
              </span>
              <div className="sidebar-user-meta">
                <div className="sidebar-user-name">
                  <span>{displayName}</span>
                  {user.isAdmin && <span className="badge badge-primary" style={{ padding: '1px 6px', fontSize: 10 }}>Admin</span>}
                </div>
                <div className="sidebar-user-email" title={user.email}>
                  {user.email}
                </div>
              </div>
            </Link>
            <button
              type="button"
              className="btn btn-ghost btn-icon"
              onClick={() => void logout()}
              title="Sign out"
              aria-label="Sign out"
            >
              <LogOut size={16} />
            </button>
          </div>
        )}
      </aside>

      <div className="app-main">
        <header className="app-topbar">
          <div className="topbar-left">
            <button
              type="button"
              className="mobile-menu-btn"
              onClick={() => setSidebarOpen(true)}
              aria-label="Open navigation"
            >
              <Menu size={18} />
            </button>
            <span className="topbar-brand-mobile">
              <span className="brand-icon" style={{ width: 26, height: 26, borderRadius: 7 }}>
                <Zap size={14} fill="currentColor" />
              </span>
              <span>FlowForge</span>
            </span>
          </div>

          <div className="topbar-right">
            <button
              type="button"
              className="btn btn-ghost btn-icon"
              onClick={toggleTheme}
              title={theme === 'light' ? 'Switch to dark mode' : 'Switch to light mode'}
              aria-label={theme === 'light' ? 'Switch to dark mode' : 'Switch to light mode'}
            >
              {theme === 'light' ? <Moon size={18} /> : <Sun size={18} />}
            </button>
            {user && (
              <Link
                to="/account"
                className="avatar-circle avatar-circle-sm"
                title={`${user.email}${user.isAdmin ? ' (Admin)' : ''}`}
                aria-label="Open account page"
                style={{ textDecoration: 'none' }}
              >
                {initial}
              </Link>
            )}
          </div>
        </header>

        <main className="page-content">
          <Outlet />
        </main>
      </div>
    </div>
  );
}
