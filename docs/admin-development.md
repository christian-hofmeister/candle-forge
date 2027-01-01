# Local admin frontend development

The React and TypeScript frontend displays API connectivity, sign-in status and
administrator approval, with Microsoft sign-in and sign-out controls. Simulation
management and report screens are not implemented yet. The API implements optional
Microsoft authentication and denies admin access by default. Keep both development
servers local; see [authentication setup](authentication.md) for the separate HTTPS
configuration needed to test login. To develop login/logout directly in a feature
branch, follow [local Microsoft authentication](local-authentication.md). The basic
HTTP health workflow below needs no credentials and assumes HTTPS is not configured.

## Prerequisites

- The .NET SDK selected in `global.json`.
- Node.js 26.15.1 LTS or a newer 26.x release, with npm 11.21.3 or a newer 11.x release. The frontend's `.nvmrc`
  records the baseline; `.npmrc` enforces the engines declared in `package.json`.

With nvm-windows, install and select the pinned release before restoring packages:

```powershell
nvm install 26.15.1
nvm use 26.15.1
node --version
npm --version
```

On Linux with nvm, run `nvm install` and `nvm use` from `src/CandleForge.Admin`
to select the version declared in `.nvmrc`. The bundled npm for Node 26.15.1 is
11.21.3. See the [Node.js LTS release schedule](https://nodejs.org/en/about/previous-releases).

No database configuration is needed for this workflow. From the repository root,
install the locked frontend dependencies:

```powershell
npm --prefix src/CandleForge.Admin ci
```

Start the API in one terminal:

```powershell
dotnet run --project src/CandleForge.Api
```

Start the frontend in a second terminal:

linux:

```bash
npm --prefix src/CandleForge.Admin run dev
```

powershell (execution policy)

```powershell
npm.cmd --prefix src/CandleForge.Admin run dev
```

Open `http://localhost:5173`. Both servers bind to localhost. The frontend port is
fixed: Vite fails rather than silently choosing another port if 5173 is occupied.
Stop each server with Ctrl+C.

## Routing and configuration

The browser requests relative `/api/*` URLs from the frontend origin. Vite proxies
these requests to `http://localhost:5080`, preserving the `/api` prefix. This avoids
cross-origin browser requests and does not require enabling CORS on the API.
The proxy configuration is typed in `src/CandleForge.Admin/vite.config.ts`.
If the API port changes, update its proxy target to match the API binding.
Never put credentials in frontend configuration or client code.

Vite can terminate local HTTPS using a trusted development certificate; it overwrites
forwarded protocol/IP headers before proxying to the API's loopback listener. See the
[local HTTPS setup](local-authentication.md). The development proxy is not a production
server. Nginx serves built frontend files at `/` and proxies `/api/*` to ASP.NET Core
on the same public origin; its setup and deployment remain separate from Vite.

## Verification and build

- With both servers running, the page shows `API is responding.`
- Stop the API and select **Check again**: the page shows an error. Requests time out
  after ten seconds, and malformed/non-successful API responses also produce an error.
- Restart the API and select **Check again** to recover without reloading the page.
- `http://localhost:5173/api/health` returns the API JSON through the proxy.
- The administrator panel loads `/api/auth/session` independently of the health check.
  With authentication disabled it shows `You are not signed in.`. Selecting sign-in
  requires configured authentication and HTTPS; the unconfigured API returns 503.
- Session/CSRF requests time out after ten seconds. An unavailable or malformed session
  response shows a retry action rather than treating the caller as an administrator.
- Session status is checked again on browser focus or page restoration. The **Refresh
  sign-in status** button also checks for changed administrator approval or session expiry.

On configured HTTPS staging, verify the complete browser workflow:

1. Select **Sign in with Microsoft** and complete login. The browser navigates through
   `/api/auth/login` and returns to the frontend.
2. Verify the signed-in name and `Administrator access granted` for an approved account.
   An unapproved account must show `Administrator access not granted` and retain sign-out.
3. Select **Sign out**. The frontend fetches a fresh session-bound CSRF token and submits
   a hidden POST form to `/api/auth/logout`. Microsoft logout returns to the frontend,
   which should show the anonymous state. No browser-console commands are required.
4. Verify expired sessions and API failures. If the CSRF request returns 401, the UI
   returns to the signed-out state; other logout failures allow retry. Controls prevent
   duplicate logout submissions while a request or browser navigation is in progress.

The frontend displays the API's access decision; authorization remains enforced by
the server. Microsoft credentials and tokens are never stored in frontend storage.

Run the deterministic frontend tests and build:

```powershell
npm --prefix src/CandleForge.Admin test
npm --prefix src/CandleForge.Admin run build
```

This checks TypeScript and produces static files in `src/CandleForge.Admin/dist`.
The lockfile is committed; use `npm ci` for repeatable installation. `npm run preview`
can inspect the built files locally on port 4173, but does not provide the API proxy.
Use `npm run dev` to verify the full local API workflow.

Jenkins requires Node.js 26.x (at least 26.15.1) and npm 11.x (at least 11.21.3)
on the build agent's PATH.
Its Frontend build stage runs `npm ci`, the Node test suite and the TypeScript/production
build. The Node test runner uses its built-in stable TypeScript type stripping;
the test suite also checks the runtime, engine and Node type-definition major versions.
Tests use mocked API responses, not live Microsoft
services or a browser. After successful verification, Jenkins deploys `develop` to
staging and version tags on `main` to production; see the [Jenkins guide](jenkins.md).
The existing release archive still
contains only the console application. The API serves its OpenAPI document at
`/api/openapi/v1.json` through the same development proxy. The [HTTP JSON contract](api.md#http-json-serialization-rules)
defines decimal strings and UTC timestamps for future business screens.
[API authentication](authentication.md) requires environment-specific configuration.
