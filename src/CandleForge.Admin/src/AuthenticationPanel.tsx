import { useEffect, useRef, useState } from 'react';
import { loadLogoutToken, loadSession, SessionExpiredError, submitLogout } from './authentication';
import type { Session } from './authentication';

type SessionState = { status: 'loading' | 'error' } | { status: 'ready'; session: Session };

export function AuthenticationPanel() {
  const [state, setState] = useState<SessionState>({ status: 'loading' });
  const [attempt, setAttempt] = useState(0);
  const [loggingOut, setLoggingOut] = useState(false);
  const [logoutError, setLogoutError] = useState<string | null>(null);
  const logoutRequest = useRef<AbortController | null>(null);

  useEffect(() => {
    const controller = new AbortController();
    const timeout = window.setTimeout(() => controller.abort(), 10_000);
    let active = true;
    setState({ status: 'loading' });
    void loadSession(controller.signal).then(session => {
      if (active) setState({ status: 'ready', session });
    }).catch(() => {
      if (active) setState({ status: 'error' });
    }).finally(() => window.clearTimeout(timeout));
    return () => {
      active = false;
      controller.abort();
      window.clearTimeout(timeout);
    };
  }, [attempt]);

  useEffect(() => {
    // Recheck after returning from another tab or restoring a cached page after logout.
    const refresh = () => {
      if (!logoutRequest.current) setAttempt(value => value + 1);
    };
    const restore = () => {
      logoutRequest.current?.abort();
      logoutRequest.current = null;
      setLoggingOut(false);
      setLogoutError(null);
      refresh();
    };
    window.addEventListener('focus', refresh);
    window.addEventListener('pageshow', restore);
    return () => {
      window.removeEventListener('focus', refresh);
      window.removeEventListener('pageshow', restore);
      logoutRequest.current?.abort();
      logoutRequest.current = null;
    };
  }, []);

  async function logout() {
    if (logoutRequest.current) return;
    const controller = new AbortController();
    logoutRequest.current = controller;
    setLoggingOut(true);
    setLogoutError(null);
    const timeout = window.setTimeout(() => controller.abort(), 10_000);
    let submitted = false;
    try {
      const token = await loadLogoutToken(controller.signal);
      controller.signal.throwIfAborted();
      submitLogout(token);
      submitted = true;
    } catch (error) {
      if (logoutRequest.current !== controller) return;
      if (error instanceof SessionExpiredError) {
        setState({ status: 'ready', session: { isAuthenticated: false, isAdmin: false, displayName: null } });
        setLogoutError(error.message);
      } else {
        setLogoutError('Could not sign out. Please try again.');
      }
    } finally {
      window.clearTimeout(timeout);
      if (!submitted && logoutRequest.current === controller) {
        logoutRequest.current = null;
        setLoggingOut(false);
      }
    }
  }

  const session = state.status === 'ready' ? state.session : null;
  return (
    <section aria-labelledby="account-heading" aria-busy={state.status === 'loading' || loggingOut}>
      <h2 id="account-heading">Administrator access</h2>
      <div role="status" aria-live="polite">
        {state.status === 'loading' && <p>Checking sign-in status…</p>}
        {state.status === 'error' && <p>Could not check your sign-in status. Please try again.</p>}
        {session && !session.isAuthenticated && <p>You are not signed in.</p>}
        {session?.isAuthenticated && <>
          <p>Signed in as <strong>{session.displayName?.trim() || 'Microsoft account'}</strong>.</p>
          <p className={`access-badge ${session.isAdmin ? 'approved' : 'pending'}`}>
            {session.isAdmin ? 'Administrator access granted' : 'Administrator access not granted'}
          </p>
          {!session.isAdmin && <p>This account has not been approved for administrator access. Contact the administrator or sign out to use another account.</p>}
        </>}
      </div>
      {logoutError && <p role="alert" className="error-message">{logoutError}</p>}
      <div className="actions">
        {session && !session.isAuthenticated && <a className="button" href="/api/auth/login">Sign in with Microsoft</a>}
        {session?.isAuthenticated && <button disabled={loggingOut} onClick={() => void logout()}>
          {loggingOut ? 'Signing out…' : 'Sign out'}
        </button>}
        <button className="secondary" disabled={state.status === 'loading' || loggingOut}
          onClick={() => { setLogoutError(null); setAttempt(value => value + 1); }}>
          {state.status === 'loading' ? 'Checking…' : 'Refresh sign-in status'}
        </button>
      </div>
    </section>
  );
}
