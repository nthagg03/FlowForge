import { Activity, GitBranch, LayoutDashboard, LogOut, Menu, X, Zap } from 'lucide-react';
import { useState } from 'react';
import { NavLink, Outlet, useLocation } from 'react-router-dom';
import { useAuth } from '../features/auth/AuthContext';

function getPageTitle(pathname: string): string {
  if (pathname === '/') return 'Dashboard';
  if (pathname.startsWith('/workflows/') && pathname.endsWith('/builder')) return 'Workflow Builder';
  if (pathname.startsWith('/workflows')) return 'Workflows';
  if (pathname.startsWith('/executions/')) return 'Execution Detail';
  if (pathname.startsWith('/executions')) return 'Executions';
  return 'FlowForge';
}

export function Layout() {
  const { user, logout } = useAuth();
  const location = useLocation();
  const [sidebarOpen, setSidebarOpen] = useState(false);

  const closeSidebar = () => setSidebarOpen(false);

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
            <Zap size={18} />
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
        </nav>

        <div className="sidebar-footer">
          <div>FlowForge Automation</div>
          <div>Sequential Builder v1</div>
        </div>
      </aside>

      <div className="app-main">
        <header className="app-header">
          <div className="header-left">
            <button
              type="button"
              className="mobile-menu-btn"
              onClick={() => setSidebarOpen(true)}
              aria-label="Open navigation"
            >
              <Menu size={18} />
            </button>
            <span className="header-title">{getPageTitle(location.pathname)}</span>
          </div>

          {user && (
            <div className="header-user">
              <span className="user-email" title={user.email}>
                {user.email}
              </span>
              <span className={`badge ${user.isAdmin ? 'badge-primary' : 'badge-neutral'}`}>
                {user.isAdmin ? 'Admin' : 'User'}
              </span>
              <button type="button" className="btn btn-secondary btn-sm" onClick={() => void logout()}>
                <LogOut size={14} />
                <span>Sign out</span>
              </button>
            </div>
          )}
        </header>

        <main className="page-content">
          <Outlet />
        </main>
      </div>
    </div>
  );
}
