import { useEffect, useState } from 'react';
import { AuthenticationPanel } from './AuthenticationPanel';

type ApiStatus = 'loading' | 'healthy' | 'error';

export function App() {
  const [status, setStatus] = useState<ApiStatus>('loading');
  const [attempt, setAttempt] = useState(0);

  useEffect(() => {
    const controller = new AbortController();
    const timeout = window.setTimeout(() => controller.abort(), 10_000);
    let active = true;
    setStatus('loading');

    async function checkHealth() {
      try {
        const response = await fetch('/api/health', {
          signal: controller.signal,
          cache: 'no-store',
        });
        if (!response.ok) throw new Error('Health request failed.');
        const result: unknown = await response.json();
        if (typeof result !== 'object' || result === null ||
            !('status' in result) || result.status !== 'healthy') {
          throw new Error('Unexpected health response.');
        }
        if (active) setStatus('healthy');
      } catch {
        if (active) setStatus('error');
      } finally {
        window.clearTimeout(timeout);
      }
    }

    void checkHealth();
    return () => {
      active = false;
      window.clearTimeout(timeout);
      controller.abort();
    };
  }, [attempt]);

  return (
    <main>
      <header>
        <p className="eyebrow">Admin workspace</p>
        <h1>Candle Forge</h1>
        <p className="intro">Admin workspace for simulations and reports.</p>
      </header>
      <AuthenticationPanel />
      <section aria-labelledby="api-heading">
        <h2 id="api-heading">API connection</h2>
        <p role="status" aria-live="polite" className={`status ${status}`}>
          <span className="indicator" aria-hidden="true" />
          {status === 'loading' && 'Checking API connection…'}
          {status === 'healthy' && 'API is responding.'}
          {status === 'error' && 'Could not reach the API or received an unexpected response.'}
        </p>
        <p>This check confirms the API host responds. It does not check the database or market data provider.</p>
        {status === 'error' && <p>Check that the API is available and try again.</p>}
        <button disabled={status === 'loading'} onClick={() => setAttempt(value => value + 1)}>
          {status === 'loading' ? 'Checking…' : 'Check again'}
        </button>
      </section>
      <footer>Simulation management and reports will be added in later steps.</footer>
    </main>
  );
}
