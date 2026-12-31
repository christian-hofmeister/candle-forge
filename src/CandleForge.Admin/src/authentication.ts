export type Session = {
  isAuthenticated: boolean;
  isAdmin: boolean;
  displayName: string | null;
};

export type LogoutToken = { requestToken: string; formFieldName: string };

export class SessionExpiredError extends Error {
  constructor() { super('Your session has expired. Please sign in again.'); }
}

function isObject(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null;
}

export async function loadSession(signal: AbortSignal): Promise<Session> {
  const response = await fetch('/api/auth/session', {
    signal, cache: 'no-store', credentials: 'same-origin', redirect: 'error',
  });
  if (response.status === 401) return { isAuthenticated: false, isAdmin: false, displayName: null };
  if (!response.ok) throw new Error('Session request failed.');
  const session: unknown = await response.json();
  if (!isObject(session) || typeof session.isAuthenticated !== 'boolean' ||
      typeof session.isAdmin !== 'boolean' ||
      (session.displayName !== null && typeof session.displayName !== 'string') ||
      (!session.isAuthenticated && (session.isAdmin || session.displayName !== null))) {
    throw new Error('Unexpected session response.');
  }
  return { isAuthenticated: session.isAuthenticated, isAdmin: session.isAdmin, displayName: session.displayName };
}

export async function loadLogoutToken(signal: AbortSignal): Promise<LogoutToken> {
  const response = await fetch('/api/auth/csrf', {
    signal, cache: 'no-store', credentials: 'same-origin', redirect: 'error',
  });
  if (response.status === 401) throw new SessionExpiredError();
  if (!response.ok) throw new Error('CSRF token request failed.');
  const token: unknown = await response.json();
  if (!isObject(token) || typeof token.requestToken !== 'string' || !token.requestToken.trim() ||
      typeof token.formFieldName !== 'string' || !token.formFieldName.trim()) {
    throw new Error('Unexpected CSRF response.');
  }
  return { requestToken: token.requestToken, formFieldName: token.formFieldName };
}

export function submitLogout(token: LogoutToken): void {
  // Navigate with a form POST: fetch would follow Microsoft's redirect across origins.
  const form = document.createElement('form');
  form.method = 'POST';
  form.action = '/api/auth/logout';
  form.hidden = true;
  const input = document.createElement('input');
  input.type = 'hidden';
  input.name = token.formFieldName;
  input.value = token.requestToken;
  form.appendChild(input);
  document.body.appendChild(form);
  try {
    HTMLFormElement.prototype.submit.call(form);
  } catch (error) {
    form.remove();
    throw error;
  }
}
