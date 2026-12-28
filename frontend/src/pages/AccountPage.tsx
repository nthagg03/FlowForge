import { Hash, LogOut, Mail, ShieldCheck } from 'lucide-react';
import { useNavigate } from 'react-router-dom';
import { useAuth } from '../features/auth/AuthContext';

function getDisplayName(email: string): string {
  const local = email.split('@')[0] || 'User';
  return local
    .split(/[._-]+/)
    .filter(Boolean)
    .map((part) => part.charAt(0).toUpperCase() + part.slice(1))
    .join(' ');
}

export function AccountPage() {
  const { user, logout } = useAuth();
  const navigate = useNavigate();

  if (!user) return null;

  const displayName = getDisplayName(user.email);
  const initial = displayName.charAt(0).toUpperCase();

  const handleLogout = async () => {
    await logout();
    navigate('/login', { replace: true });
  };

  return (
    <div>
      <div className="page-header">
        <div>
          <h1>Account</h1>
          <p className="page-subtitle">Your profile, role permissions, and session</p>
        </div>
      </div>

      <section className="card" style={{ maxWidth: 640 }}>
        <div
          style={{
            display: 'flex',
            alignItems: 'center',
            gap: 16,
            paddingBottom: 20,
            marginBottom: 20,
            borderBottom: '1px solid var(--border-soft)',
            flexWrap: 'wrap',
          }}
        >
          <span className="avatar-circle" style={{ width: 52, height: 52, fontSize: 20 }} aria-hidden="true">
            {initial}
          </span>
          <div style={{ flex: 1, minWidth: 180 }}>
            <div style={{ display: 'flex', alignItems: 'center', gap: 8, flexWrap: 'wrap' }}>
              <strong style={{ fontSize: 17 }}>{displayName}</strong>
              <span className={`badge ${user.isAdmin ? 'badge-primary' : 'badge-neutral'}`}>
                {user.isAdmin ? 'Admin' : 'User'}
              </span>
            </div>
            <div className="field-hint" style={{ fontSize: 13 }}>
              {user.email}
            </div>
          </div>
        </div>

        <div className="meta-list" style={{ borderRight: 'none', paddingRight: 0 }}>
          <div className="meta-item">
            <span className="meta-icon">
              <Mail size={15} />
            </span>
            <div>
              <div className="meta-label">Email</div>
              <div className="meta-value">{user.email}</div>
            </div>
          </div>

          <div className="meta-item">
            <span className="meta-icon">
              <Hash size={15} />
            </span>
            <div>
              <div className="meta-label">User ID</div>
              <div className="meta-value">#{user.userId}</div>
            </div>
          </div>

          <div className="meta-item">
            <span className="meta-icon">
              <ShieldCheck size={15} />
            </span>
            <div>
              <div className="meta-label">Role &amp; Access Scope</div>
              <div className="meta-value">{user.isAdmin ? 'Admin' : 'User'}</div>
              <div className="field-hint" style={{ marginTop: 2 }}>
                {user.isAdmin
                  ? 'Can view, edit, run, and monitor workflows and executions across all users.'
                  : 'Can create, edit, run, and monitor only your own workflows and executions.'}
              </div>
            </div>
          </div>
        </div>

        <div className="inspector-footer" style={{ justifyContent: 'flex-end' }}>
          <button type="button" className="btn btn-danger-outline btn-sm" onClick={() => void handleLogout()}>
            <LogOut size={15} />
            <span>Sign out</span>
          </button>
        </div>
      </section>
    </div>
  );
}
