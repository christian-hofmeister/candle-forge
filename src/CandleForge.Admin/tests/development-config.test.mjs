import assert from 'node:assert/strict';
import { afterEach, test } from 'node:test';
import configure from '../vite.config.ts';

const originalCertificate = process.env.CANDLEFORGE_HTTPS_CERT_FILE;
const originalKey = process.env.CANDLEFORGE_HTTPS_KEY_FILE;
afterEach(() => {
  if (originalCertificate === undefined) delete process.env.CANDLEFORGE_HTTPS_CERT_FILE;
  else process.env.CANDLEFORGE_HTTPS_CERT_FILE = originalCertificate;
  if (originalKey === undefined) delete process.env.CANDLEFORGE_HTTPS_KEY_FILE;
  else process.env.CANDLEFORGE_HTTPS_KEY_FILE = originalKey;
});

test('default development stays HTTP and binds only to localhost', () => {
  process.env.CANDLEFORGE_HTTPS_CERT_FILE = '';
  process.env.CANDLEFORGE_HTTPS_KEY_FILE = '';
  const config = configure({ command: 'serve', mode: 'development', isPreview: false });
  assert.equal(config.server.https, undefined);
  assert.equal(config.server.host, 'localhost');
  assert.equal(config.server.port, 5173);
  assert.equal(config.server.strictPort, true);
  assert.equal(config.server.proxy['/api'].target, 'http://127.0.0.1:5080');
});

test('partial HTTPS configuration fails instead of silently serving HTTP', () => {
  process.env.CANDLEFORGE_HTTPS_CERT_FILE = 'missing.pem';
  process.env.CANDLEFORGE_HTTPS_KEY_FILE = '';
  assert.throws(() => configure({ command: 'serve', mode: 'development', isPreview: false }), /Set both/);
});

test('build and preview do not read local development certificates', () => {
  process.env.CANDLEFORGE_HTTPS_CERT_FILE = 'missing.pem';
  process.env.CANDLEFORGE_HTTPS_KEY_FILE = 'missing.key';
  for (const context of [{ command: 'build', mode: 'production' },
    { command: 'serve', mode: 'production', isPreview: true }]) {
    const config = configure(context);
    assert.equal(config.server.https, undefined);
  }
});

test('the local proxy overwrites spoofed forwarding headers', () => {
  process.env.CANDLEFORGE_HTTPS_CERT_FILE = '';
  process.env.CANDLEFORGE_HTTPS_KEY_FILE = '';
  const config = configure({ command: 'serve', mode: 'development', isPreview: false });
  const headers = { 'X-Forwarded-Proto': 'https', 'X-Forwarded-For': 'forged' };
  config.server.proxy['/api'].configure({
    on(event, handler) {
      assert.equal(event, 'proxyReq');
      handler({ setHeader: (name, value) => { headers[name] = value; } }, { socket: { remoteAddress: '::1' } });
    },
  });
  assert.deepEqual(headers, { 'X-Forwarded-Proto': 'http', 'X-Forwarded-For': '::1' });
});
