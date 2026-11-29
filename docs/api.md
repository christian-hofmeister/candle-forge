# API host

`src/CandleForge.Api` is a separate ASP.NET Core executable host targeting the SDK
and framework configured in `global.json` and `Directory.Build.props`. It currently
provides only a liveness endpoint. It has no database or provider dependencies and
does not require database configuration. The console remains a separate entry point.

## Local execution

From the repository root:

```powershell
dotnet run --project src/CandleForge.Api
```

The default binding is `http://localhost:5080`, configured in the host's
`appsettings.json`. Verify it from another terminal:

```powershell
curl.exe --fail http://localhost:5080/api/health
```

On Linux use `curl` instead of `curl.exe`. The response is HTTP 200 with
`{"status":"healthy"}`. This reports that the HTTP host responds; it does not
indicate database availability, migration status, or provider connectivity.
Unknown routes return HTTP 404. Stop the host with Ctrl+C.

Override the binding explicitly when another local port is needed:

```powershell
dotnet run --project src/CandleForge.Api -- --urls http://localhost:5081
```

## Build and publish

```powershell
dotnet build CandleForge.slnx --configuration Release
dotnet publish src/CandleForge.Api --configuration Release --output artifacts/api
dotnet artifacts/api/CandleForge.Api.dll
```

Run the published application from the publish directory if its `appsettings.json`
should be loaded, or pass `--urls http://localhost:5080` explicitly when launching
from another working directory. The published host needs the matching ASP.NET Core
runtime. Jenkins already builds the API through the solution build; its existing
release archive continues to package only the console application.

## Boundaries and future work

Keep this unauthenticated host local until access protection is implemented. No
business endpoints, authentication, OpenAPI generation, or production deployment are
included yet. A React stub now uses the health endpoint; see
[local admin frontend development](admin-development.md) for the development proxy
and commands to run both hosts.

Future endpoints should invoke shared Application use cases rather than duplicate
console orchestration or simulation rules. Extract reusable libraries when those
endpoints require them; the initial liveness endpoint does not justify that refactoring.
Planned production routing is Nginx serving the frontend at `/` and forwarding
`/api/*` to this host without stripping `/api`. HTTPS, trusted forwarded headers,
authentication, and service configuration must be addressed before public deployment.
