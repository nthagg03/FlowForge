import { Eye, EyeOff, Lock, Mail, Zap } from 'lucide-react';
import { useState, type FormEvent } from 'react';
import { Link, Navigate, useLocation, useNavigate } from 'react-router-dom';
import { useAuth } from '../features/auth/AuthContext';
import { ApiError } from '../services/apiClient';

interface LocationState {
  from?: { pathname?: string };
}

export function AuthHeroPanel() {
  return (
    <section className="auth-hero-panel" aria-hidden="true">
      <div className="auth-hero-brand">
        <span className="auth-hero-icon">
          <Zap size={22} fill="currentColor" />
        </span>
        <span>FlowForge</span>
      </div>
      <p className="auth-hero-tagline">Automate your workflows, boost your productivity</p>

      <svg className="auth-hero-graphic" viewBox="0 0 320 220" fill="none" xmlns="http://www.w3.org/2000/svg">
        {/* Soft platform plane */}
        <path d="M160 198L28 128L160 58L292 128L160 198Z" fill="rgba(255,255,255,0.08)" stroke="rgba(255,255,255,0.16)" />
        {/* Connector lines */}
        <path d="M98 112L160 80L222 112" stroke="rgba(255,255,255,0.55)" strokeWidth="2" strokeDasharray="5 5" />
        <path d="M98 112L160 146L222 112" stroke="rgba(165,243,252,0.75)" strokeWidth="2" />
        {/* Schedule node */}
        <g transform="translate(52,82)">
          <rect width="60" height="54" rx="14" fill="rgba(255,255,255,0.18)" stroke="rgba(255,255,255,0.4)" />
          <rect x="17" y="16" width="26" height="22" rx="4" stroke="#ffffff" strokeWidth="2" />
          <path d="M17 23H43M24 13V18M36 13V18" stroke="#ffffff" strokeWidth="2" strokeLinecap="round" />
        </g>
        {/* Central lightning node */}
        <g transform="translate(128,44)">
          <rect width="64" height="60" rx="16" fill="#ffffff" fillOpacity="0.96" />
          <path d="M35 16L22 33H31L29 44L42 27H33L35 16Z" fill="#5b52f0" />
        </g>
        {/* API node */}
        <g transform="translate(208,82)">
          <rect width="60" height="54" rx="14" fill="rgba(255,255,255,0.18)" stroke="rgba(255,255,255,0.4)" />
          <circle cx="30" cy="27" r="11" stroke="#a5f3fc" strokeWidth="2" />
          <path d="M19 27H41M30 16C34 21 34 33 30 38M30 16C26 21 26 33 30 38" stroke="#a5f3fc" strokeWidth="1.6" />
        </g>
        {/* Email node */}
        <g transform="translate(130,126)">
          <rect width="60" height="50" rx="14" fill="rgba(16,185,129,0.28)" stroke="rgba(167,243,208,0.65)" />
          <rect x="16" y="14" width="28" height="20" rx="3" stroke="#ecfdf5" strokeWidth="2" />
          <path d="M17 16L30 26L43 16" stroke="#ecfdf5" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round" />
        </g>
        {/* Ambient dots */}
        <circle cx="72" cy="54" r="4" fill="rgba(255,255,255,0.35)" />
        <circle cx="252" cy="52" r="3" fill="rgba(165,243,252,0.55)" />
        <circle cx="244" cy="172" r="4" fill="rgba(255,255,255,0.25)" />
      </svg>
    </section>
  );
}

export function LoginPage() {
  const { user, login, sessionExpiredMessage, clearSessionExpiredMessage } = useAuth();
  const navigate = useNavigate();
  const location = useLocation();
  const fromPath = (location.state as LocationState | null)?.from?.pathname || '/';

  const [email, setEmail] = useState('');
  const [password, setPassword] = useState('');
  const [showPassword, setShowPassword] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [submitting, setSubmitting] = useState(false);

  if (user) {
    return <Navigate to={fromPath} replace />;
  }

  const handleSubmit = async (event: FormEvent) => {
    event.preventDefault();
    setError(null);
    clearSessionExpiredMessage();

    const trimmedEmail = email.trim();
    if (!trimmedEmail || !/^[^\s@]+@[^\s@]+\.[^\s@]+$/.test(trimmedEmail)) {
      setError('Please enter a valid email address.');
      return;
    }
    if (!password) {
      setError('Please enter your password.');
      return;
    }

    setSubmitting(true);
    try {
      await login(trimmedEmail, password);
      navigate(fromPath, { replace: true });
    } catch (err) {
      setError(err instanceof ApiError ? err.message : 'Unable to sign in. Please try again.');
    } finally {
      setSubmitting(false);
    }
  };

  return (
    <div className="auth-page">
      <div className="auth-split-shell">
        <AuthHeroPanel />

        <section className="auth-form-panel">
          <h1>Welcome back</h1>
          <p className="page-subtitle">Sign in to your FlowForge account</p>

          <form className="form-stack" onSubmit={(e) => void handleSubmit(e)} noValidate>
            {sessionExpiredMessage && (
              <div className="alert alert-warning" role="status">
                {sessionExpiredMessage}
              </div>
            )}
            {error && (
              <div className="alert alert-danger" role="alert">
                {error}
              </div>
            )}

            <div className="form-field">
              <label htmlFor="login-email">Email address</label>
              <div className="input-icon-wrap">
                <span className="input-icon-left">
                  <Mail size={16} />
                </span>
                <input
                  id="login-email"
                  type="email"
                  className="input input-with-icon"
                  autoComplete="email"
                  placeholder="you@example.com"
                  value={email}
                  onChange={(e) => setEmail(e.target.value)}
                  disabled={submitting}
                  required
                />
              </div>
            </div>

            <div className="form-field">
              <label htmlFor="login-password">Password</label>
              <div className="input-icon-wrap">
                <span className="input-icon-left">
                  <Lock size={16} />
                </span>
                <input
                  id="login-password"
                  type={showPassword ? 'text' : 'password'}
                  className="input input-with-icon input-with-right"
                  autoComplete="current-password"
                  placeholder="Enter your password"
                  value={password}
                  onChange={(e) => setPassword(e.target.value)}
                  disabled={submitting}
                  required
                />
                <button
                  type="button"
                  className="input-icon-right-btn"
                  onClick={() => setShowPassword((prev) => !prev)}
                  aria-label={showPassword ? 'Hide password' : 'Show password'}
                >
                  {showPassword ? <EyeOff size={16} /> : <Eye size={16} />}
                </button>
              </div>
            </div>

            <button type="submit" className="btn btn-primary btn-full" disabled={submitting} style={{ marginTop: 6 }}>
              {submitting ? 'Signing in...' : 'Sign in'}
            </button>
          </form>

          <div className="auth-footer">
            Don&apos;t have an account? <Link to="/register">Sign up</Link>
          </div>
        </section>
      </div>
    </div>
  );
}
