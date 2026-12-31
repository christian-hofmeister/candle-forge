# API host

`src/CandleForge.Api` is a separate ASP.NET Core executable host targeting the SDK
and framework configured in `global.json` and `Directory.Build.props`. It currently
provides liveness, OpenAPI and Microsoft authentication/session endpoints. It has no
database or market-data provider dependencies and does not require database configuration.
The console remains a separate entry point. See [authentication setup](authentication.md)
for credentials, administrator approval, HTTPS, cookies and persistent keys.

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

## OpenAPI

The host generates an OpenAPI JSON document using `Microsoft.AspNetCore.OpenApi`:

```powershell
curl.exe --fail http://localhost:5080/api/openapi/v1.json
```

On Linux use `curl`. The document is available in Development, Staging and Production.
It describes `GET /api/health` and the authentication/session endpoints. The health
HTTP 200 JSON response includes the `status` string property; its behavior remains
unchanged. Protected operations include cookie authentication metadata.
The documentation endpoint itself is excluded from the generated operations.

The `/api` prefix preserves existing routing: Vite and Nginx forward the document
through the same proxy as other API requests. After deployment, staging exposes it
at `https://candleforge-staging.blackwidow.work/api/openapi/v1.json` and production
at `https://candleforge.blackwidow.work/api/openapi/v1.json`.
No interactive documentation UI or additional business endpoints are included.
Future HTTP endpoints should use typed responses and operation metadata so their
contracts appear in the generated document. Shared schema transformers document
the decimal and UTC rules below when those types appear in an endpoint contract.
Health currently returns neither type, so its schema does not contain them.

## HTTP JSON serialization rules

`AddApiContracts` configures the Minimal API JSON options and OpenAPI together.
These rules apply to JSON request and response bodies, including nullable values
and nested objects. They do not change console JSON configuration files, provider
payloads, persistence, route parameters or query-string binding. API DTOs should use
`decimal` for financial values and `DateTimeOffset` for instants.

### Decimal values

Serialize every `decimal` as a JSON **string**, avoiding JavaScript number precision
loss. Input must also be a string using invariant notation: optional minus sign,
integer part without leading zeros (except zero itself), and optional decimal point
followed by 1 to 28 fractional digits. No whitespace, plus sign, exponent, comma or
group separator is accepted. Values must fit the .NET decimal range and be exactly
representable; parsing must never silently round. The maximum absolute value is
`79228162514264337593543950335`; available fractional precision depends on magnitude.
Output uses a decimal point, omits trailing fractional zeros and never uses exponent
notation. Numeric value is preserved; original text formatting/scale is not retained.

Examples: `"1234.5"`, `"0.0000000000000000000000000001"`, `"-42.125"`.
Bare JSON numbers such as `1234.5` are rejected for decimal properties. Integers such
as candle counts and interval seconds remain JSON numbers. Nullable decimals use
JSON `null`, distinct from `"0"`.

OpenAPI describes decimals as `type: string` with a syntax pattern and precision/range
constraints in the description. Clients must retain them as strings or use decimal
arithmetic; converting them through JavaScript `Number`/`parseFloat` loses that guarantee.

### UTC instants

Input must use `yyyy-MM-ddTHH:mm:ss`, optional 1 to 7 fractional digits, and a UTC
suffix of `Z` or `+00:00`. Nonzero offsets, `-00:00`, missing offsets, impossible dates,
and more than seven fractional digits are rejected. This matches Application's
requirement for UTC inputs rather than silently accepting a different offset.

Output always uses `yyyy-MM-ddTHH:mm:ss.fffffffZ`, preserving all seven fractional
digits (100 ns ticks). A server-side `DateTimeOffset` with another offset is converted
to the equivalent UTC instant for output. If a DTO uses `DateTime`, output requires
`DateTimeKind.Utc`; local and unspecified values are rejected to avoid server-timezone
dependencies. Nullable instants use JSON `null`. JavaScript `Date` retains milliseconds
only, so clients must keep the original string when sub-millisecond precision matters.

OpenAPI describes instants as `type: string`, `format: date-time`, with a pattern
restricting inputs to the UTC subset. Example body for a future endpoint:

```json
{
  "initialCapital": "1000.25",
  "feeRate": "0.001",
  "start": "2025-01-01T00:00:00.0000000Z",
  "end": "2025-02-01T00:00:00.1234567Z"
}
```

Invalid JSON body values produce HTTP 400 during Minimal API binding. This is format
validation only: domain rules such as positive capital and aligned time boundaries
remain in Application/Domain. No new business endpoint is introduced for these rules.

## Boundaries and future work

Business endpoints are not included yet. The React frontend provides sign-in, sign-out
and session/admin status. The API denies
administrative access by default; health and OpenAPI are explicitly public. A React
stub now uses the health endpoint; see
[local admin frontend development](admin-development.md) for the development proxy
and commands to run both hosts.

Future endpoints should invoke shared Application use cases rather than duplicate
console orchestration or simulation rules. Extract reusable libraries when those
endpoints require them; the initial liveness endpoint does not justify that refactoring.
Production routing uses Nginx serving the frontend at `/` and forwarding
`/api/*` to this host without stripping `/api`. HTTPS, loopback-only trusted forwarded
headers, authentication configuration and persistent keys are covered in the
[authentication guide](authentication.md).
Jenkins web deployment and VPS prerequisites are documented in the [Jenkins guide](jenkins.md).
