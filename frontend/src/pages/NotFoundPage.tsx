import { Link } from 'react-router-dom';

export function NotFoundPage() {
  return (
    <div className="center-state" style={{ minHeight: '60vh' }}>
      <h1 style={{ fontSize: 48, margin: 0, color: 'var(--text)' }}>404</h1>
      <p style={{ margin: 0 }}>The page you requested could not be found.</p>
      <Link to="/" className="btn btn-primary" style={{ marginTop: 12 }}>
        Back to Dashboard
      </Link>
    </div>
  );
}
