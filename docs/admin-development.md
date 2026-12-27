# Local admin frontend development

The initial React and TypeScript frontend displays API connectivity only. It has no
login controls, simulation management, or reports yet. The API implements optional
Microsoft authentication and denies admin access by default. Keep both development
servers local; see [authentication setup](authentication.md) for the separate HTTPS
configuration needed to test login. The health workflow below needs no credentials.

## Prerequisites

- The .NET SDK selected in `global.json`.
- Node.js 24.15.0 or a newer 24.x release, with npm 11.x. The frontend's `.nvmrc`
  records the baseline; `.npmrc` enforces the engines declared in `package.json`.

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

The development proxy is not a production server. Future Nginx hosting will serve
built frontend files at `/` and proxy `/api/*` to ASP.NET Core on the same public
origin. Production Nginx setup and deployment remain separate work.

## Verification and build

- With both servers running, the page shows `API is responding.`
- Stop the API and select **Check again**: the page shows an error. Requests time out
  after ten seconds, and malformed/non-successful API responses also produce an error.
- Restart the API and select **Check again** to recover without reloading the page.
- `http://localhost:5173/api/health` returns the API JSON through the proxy.

```powershell
npm --prefix src/CandleForge.Admin run build
```

This checks TypeScript and produces static files in `src/CandleForge.Admin/dist`.
The lockfile is committed; use `npm ci` for repeatable installation. `npm run preview`
can inspect the built files locally on port 4173, but does not provide the API proxy.
Use `npm run dev` to verify the full local API workflow.

Jenkins requires Node.js 24.x (at least 24.15.0) and npm 11.x on the build agent's PATH.
Its Frontend build stage runs `npm ci` and the TypeScript/production build. This does
not run browser tests. After successful verification, Jenkins deploys `develop` to
staging and version tags on `main` to production; see the [Jenkins guide](jenkins.md).
The existing release archive still
contains only the console application. The API serves its OpenAPI document at
`/api/openapi/v1.json` through the same development proxy. The [HTTP JSON contract](api.md#http-json-serialization-rules)
defines decimal strings and UTC timestamps for future business screens. React login
controls remain a separate task; [API authentication](authentication.md) is implemented
and requires environment-specific configuration.
