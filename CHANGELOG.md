# Changelog

Notable changes to Candle Forge are recorded here. Entries describe application
releases; strategy versions and API document versions are tracked separately.

## [Unreleased]

### Added

- Automatic Flyway migration and validation before staging/production API deployment,
  with environment-specific Jenkins secret-file credentials and deployment failure tests.
- Optional local HTTPS through Vite, Development API launch settings and User Secrets
  support for Microsoft login/logout testing directly in feature branches.
- Microsoft sign-in and CSRF-protected sign-out controls in the React frontend,
  with signed-out, approved administrator and unapproved account states.
- Session status refresh on browser focus/page restoration, retry actions for API
  failures and expired-session handling during sign-out.
- Deterministic frontend authentication tests using Node's built-in test runner,
  included in the Jenkins frontend stage.

## [0.1.1] - 2026-12-27

### Fixed

- Reuse Jenkins HTTPS checkout credentials for the production release's `main`
  ancestry check, preventing an unauthenticated `git fetch` from blocking deployment.
  Fetch full history when the workspace is shallow.

## [0.1.0] - 2026-12-27

Initial release. Its production deployment was blocked by the Jenkins credential
issue fixed in 0.1.1.

### Added

- Console commands for importing Coinbase historical candles, checking database
  connectivity, running strategy simulations and reporting on saved runs.
- PostgreSQL candle storage with idempotent imports, unique candle identities,
  paginated provider requests and atomic page/audit writes. Import validation handles
  duplicates, out-of-order responses and missing intervals using UTC `[start, end)` ranges.
- Versioned Flyway database migrations and Docker Compose database setup.
- Reproducible, long-only breakout and mean-reversion simulations with explicit
  capital allocation, fees and slippage. Supported strategy parameters include
  close-time exit rules, scale-in and stop-loss cooldown behavior.
- Saved simulation configurations, strategy versions, candle snapshots, decisions,
  simulated orders and fills, equity curves and results.
- Trade reports with closed trades, open positions, fees, net profit, win rate,
  drawdown, favorable/adverse excursions and buy-and-hold comparisons.
- Shared Application contracts for imports, simulation configuration and reports,
  including configuration schema validation and optional strategy-version pinning.
- A separate ASP.NET Core API host with public liveness and generated OpenAPI at
  `/api/health` and `/api/openapi/v1.json`.
- HTTP JSON rules for exact decimal strings and explicit UTC instants, with matching
  OpenAPI schemas. Existing console configuration formats remain unchanged.
- A React/TypeScript frontend foundation showing API connectivity, with documented
  local Vite proxy routing and production builds.
- Jenkins builds, frontend compilation, unit/adapter tests, isolated PostgreSQL
  integration tests and archived console release packages.
- Local VPS deployment of the API and frontend: `develop` deploys to staging;
  `vMAJOR.MINOR.PATCH` tags whose commits are on `main` deploy to production.
  Deployment starts and checks the API before publishing the frontend.

### Security

- Optional Microsoft personal-account authentication using OpenID Connect,
  authorization-code flow with PKCE, secure HttpOnly cookie sessions and logout.
- Explicit administrator approval based on validated issuer/subject identities.
  Protected endpoints deny access by default and return HTTP 401 or 403 as appropriate.
- CSRF protection for state-changing requests, HTTPS-aware reverse-proxy handling
  limited to trusted loopback proxies, and safe authentication error responses.
- Environment-specific credentials, cookie names and persistent Data Protection
  configuration to isolate staging and production and retain sessions across deployments.
- A patched transitive cryptography dependency for GHSA-jhxf-6qff-p2jg.

### Deployment notes and limitations

- Apply and validate database migrations separately before using console features.
  Web deployment does not run migrations or configure Nginx, certificates or systemd.
- Authentication requires environment-specific Entra registration, protected server
  configuration, persistent key storage and explicit administrator approval. See
  [authentication setup](docs/authentication.md). It is disabled until configured;
  protected endpoints remain denied, while health and OpenAPI remain public.
- The frontend currently shows connectivity only. Login/logout controls, simulation
  management screens and report screens are not included. Business workflows remain
  available through the console; the API currently exposes health, OpenAPI and authentication.
- Deployment uses in-place synchronization with brief API downtime and no automatic rollback.
- Simulations require complete historical ranges and use explicit execution assumptions;
  they do not place real-money orders.
