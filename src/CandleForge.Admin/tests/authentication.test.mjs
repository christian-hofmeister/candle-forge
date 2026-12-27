import assert from 'node:assert/strict';
import { afterEach, mock, test } from 'node:test';
import { loadLogoutToken, loadSession, SessionExpiredError, submitLogout } from '../src/authentication.ts';

afterEach(() => mock.restoreAll());

function respond(body, status = 200) {
  mock.method(globalThis, 'fetch', async () => Response.json(body, { status }));
}

test('session requests use same-origin credentials, cancellation and no caching or redirects', async () => {
  respond({ isAuthenticated: false, isAdmin: false, displayName: null });
  const signal = new AbortController().signal;
  assert.deepEqual(await loadSession(signal), { isAuthenticated: false, isAdmin: false, displayName: null });
  const [path, options] = fetch.mock.calls[0].arguments;
  assert.equal(path, '/api/auth/session');
  assert.equal(options.credentials, 'same-origin');
  assert.equal(options.cache, 'no-store');
  assert.equal(options.redirect, 'error');
  assert.equal(options.signal, signal);
});

test('approved and unapproved accounts preserve the server access decision', async () => {
  for (const isAdmin of [false, true]) {
    respond({ isAuthenticated: true, isAdmin, displayName: 'Owner', subject: 'not-needed-in-ui' });
    assert.deepEqual(await loadSession(new AbortController().signal), { isAuthenticated: true, isAdmin, displayName: 'Owner' });
    mock.restoreAll();
  }
});

test('an expired session cannot retain an administrator status', async () => {
  respond({}, 401);
  assert.deepEqual(await loadSession(new AbortController().signal), { isAuthenticated: false, isAdmin: false, displayName: null });
});

test('malformed or inconsistent session responses are rejected', async () => {
  for (const body of [null, {}, { isAuthenticated: 'true', isAdmin: true, displayName: null },
    { isAuthenticated: false, isAdmin: true, displayName: null },
    { isAuthenticated: true, isAdmin: true, displayName: {} },
    { isAuthenticated: false, isAdmin: false, displayName: 'Stale identity' }]) {
    respond(body);
    await assert.rejects(loadSession(new AbortController().signal));
    mock.restoreAll();
  }
});

test('unavailable API and invalid JSON do not become an authenticated session', async () => {
  respond({}, 503);
  await assert.rejects(loadSession(new AbortController().signal));
  mock.restoreAll();
  mock.method(globalThis, 'fetch', async () => new Response('<html>proxy error</html>'));
  await assert.rejects(loadSession(new AbortController().signal));
});

test('logout obtains the current session CSRF token without fetching a cross-origin redirect', async () => {
  respond({ requestToken: 'session-token', formFieldName: '__RequestVerificationToken', headerName: 'X-CSRF-TOKEN' });
  const signal = new AbortController().signal;
  assert.deepEqual(await loadLogoutToken(signal), { requestToken: 'session-token', formFieldName: '__RequestVerificationToken' });
  const [path, options] = fetch.mock.calls[0].arguments;
  assert.equal(path, '/api/auth/csrf');
  assert.equal(options.credentials, 'same-origin');
  assert.equal(options.cache, 'no-store');
  assert.equal(options.redirect, 'error');
  assert.equal(options.signal, signal);
});

test('expired logout sessions report sign-in is required again', async () => {
  respond({}, 401);
  await assert.rejects(loadLogoutToken(new AbortController().signal), SessionExpiredError);
});

test('logout refuses missing or malformed CSRF tokens and server failures', async () => {
  for (const body of [null, {}, { requestToken: '', formFieldName: 'token' },
    { requestToken: 'token', formFieldName: '' }, { requestToken: {}, formFieldName: 'token' }]) {
    respond(body);
    await assert.rejects(loadLogoutToken(new AbortController().signal));
    mock.restoreAll();
  }
  respond({}, 403);
  await assert.rejects(loadLogoutToken(new AbortController().signal));
});

test('network failures and cancellation propagate so the UI can offer retry', async () => {
  const controller = new AbortController();
  controller.abort();
  mock.method(globalThis, 'fetch', async (_path, options) => { throw options.signal.reason; });
  await assert.rejects(loadSession(controller.signal), { name: 'AbortError' });
  await assert.rejects(loadLogoutToken(controller.signal), { name: 'AbortError' });
});

test('logout submits a hidden POST form to the fixed API route with the CSRF field', () => {
  const children = [];
  const form = {
    appendChild: element => children.push(element),
    remove: () => assert.fail('Do not remove the form before browser navigation completes'),
  };
  let submitted;
  const originalDocument = Object.getOwnPropertyDescriptor(globalThis, 'document');
  const originalForm = Object.getOwnPropertyDescriptor(globalThis, 'HTMLFormElement');
  try {
    Object.defineProperty(globalThis, 'document', { configurable: true, value: {
      createElement: tag => tag === 'form' ? form : {},
      body: { appendChild: element => assert.equal(element, form) },
    } });
    Object.defineProperty(globalThis, 'HTMLFormElement', { configurable: true, value: {
      prototype: { submit() { submitted = this; } },
    } });
    submitLogout({ requestToken: 'csrf-token', formFieldName: '__RequestVerificationToken' });
    assert.equal(submitted, form);
    assert.equal(form.method, 'POST');
    assert.equal(form.action, '/api/auth/logout');
    assert.equal(form.hidden, true);
    assert.deepEqual(children, [{ type: 'hidden', name: '__RequestVerificationToken', value: 'csrf-token' }]);
  } finally {
    if (originalDocument) Object.defineProperty(globalThis, 'document', originalDocument);
    else delete globalThis.document;
    if (originalForm) Object.defineProperty(globalThis, 'HTMLFormElement', originalForm);
    else delete globalThis.HTMLFormElement;
  }
});
