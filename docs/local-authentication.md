# Local Microsoft authentication

Run the complete browser login/logout workflow in a feature branch without deploying
to staging. Vite serves `https://localhost:5173` and proxies `/api/*` to the loopback
HTTP API at `127.0.0.1:5080`. Vite overwrites forwarded protocol/IP headers; the API
continues to trust loopback proxies only. Secure-cookie and CSRF requirements stay
the same as on the VPS. No additional npm dependency is required.

The commands below are for PowerShell on Windows and run from the repository root.
They create local files and development trust only when you execute them. The
repository contains no client credentials, certificate private keys or key-ring files.

## 1. Configure the Development app registration

In **Microsoft Entra ID > App registrations > CandleForge Development > Authentication**,
select the **Web** platform and register both redirect URIs:

```text
https://localhost:5173/api/signin-oidc
https://localhost:5173/api/signout-callback-oidc
```

The second URI is the return from Microsoft logout, not the front-channel logout URL.
Keep account support for personal Microsoft accounts, implicit grant disabled and
public-client flows disabled, as for staging. Note the application's **client ID**
and create a Development client secret. Use its **value**, not the secret ID.
Do not reuse the production or staging credentials.

## 2. Trust and export the localhost certificate

```powershell
$certificateDirectory = Join-Path $env:USERPROFILE '.aspnet/https'
New-Item -ItemType Directory -Force -Path $certificateDirectory | Out-Null
$certificateFile = Join-Path $certificateDirectory 'candleforge.pem'
$keyFile = Join-Path $certificateDirectory 'candleforge.key'

dotnet dev-certs https --trust
dotnet dev-certs https --export-path "$certificateFile" --format PEM --no-password
```

Accept the Windows certificate-trust prompt. The export writes the certificate and
private key as separate PEM files outside the repository. Keep both in your user
profile; do not copy them into the frontend or commit them. Do not clean existing
development certificates, which other projects may use. Restart the browser if it
does not yet recognize the trusted certificate.

Tell Vite where to find these files using the ignored frontend `.env.local`:

```powershell
@"
CANDLEFORGE_HTTPS_CERT_FILE="$certificateFile"
CANDLEFORGE_HTTPS_KEY_FILE="$keyFile"
"@ | Set-Content -Encoding utf8 src/CandleForge.Admin/.env.local
```

These are server-only file paths, not `VITE_` variables. Never put Microsoft client
secrets in this file. Both certificate variables must be present for HTTPS; missing
or invalid files fail startup rather than silently falling back to HTTP. Vite build
and preview do not load these certificates. With neither variable configured,
`npm run dev` retains the basic HTTP-only health-check workflow.

## 3. Configure API User Secrets

The API project has a stable `UserSecretsId`. Its launch profile selects Development,
so `dotnet run` loads this project's secrets from your user profile. The published
Staging/Production services continue to use their protected environment files.

Create the persistent local Data Protection directory:

```powershell
$keysDirectory = Join-Path $env:LOCALAPPDATA 'CandleForge/Development/keys'
New-Item -ItemType Directory -Force -Path $keysDirectory | Out-Null
```

Set non-secret configuration:

```powershell
dotnet user-secrets set 'AdminAuthentication:PublicOrigin' 'https://localhost:5173' --project src/CandleForge.Api
dotnet user-secrets set 'AdminAuthentication:DataProtectionKeysPath' "$keysDirectory" --project src/CandleForge.Api
```

Enter the credentials interactively so the secret is not included in shell history:

```powershell
$clientId = Read-Host 'Development application (client) ID'
$secureSecret = Read-Host 'Development client secret VALUE' -AsSecureString
$credential = [System.Net.NetworkCredential]::new('', $secureSecret)
@{
    AdminAuthentication = @{
        ClientId = $clientId
        ClientSecret = $credential.Password
        Enabled = $true
    }
} | ConvertTo-Json -Depth 3 | dotnet user-secrets set --project src/CandleForge.Api
Remove-Variable secureSecret, credential
```

User Secrets are outside the repository but are not an encrypted vault. Keep them
private to your local account; do not run `dotnet user-secrets list` in shared logs.
Environment variables take precedence, so remove stale `AdminAuthentication__*`
variables from the API terminal if they override these values. Start with no local
admin subject approval. Changes to credentials or approval require an API restart.

## 4. Start both hosts and approve your local identity

First terminal:

```powershell
dotnet run --project src/CandleForge.Api --launch-profile CandleForge.Api
```

Second terminal:

```powershell
npm.cmd --prefix src/CandleForge.Admin run dev
```

Open **https://localhost:5173**, not HTTP or the API port. Select **Sign in with
Microsoft**. After login, use `/api/auth/session` on that same HTTPS origin to read
your own `subject`. It differs from staging/production because the client ID differs.
Approve it locally, then stop/restart the API:

```powershell
dotnet user-secrets set 'AdminAuthentication:AdminSubjects:0' 'YOUR-DEVELOPMENT-SUBJECT' --project src/CandleForge.Api
```

Select **Refresh sign-in status**: expect administrator access. Select **Sign out**:
the UI obtains a CSRF token and submits a POST form through Microsoft logout. The
browser returns to localhost and shows the signed-out state. The API's HTTP loopback
listener is intentional; browser TLS terminates at Vite, like Nginx on the VPS.

## Troubleshooting

- **503, authentication not configured:** check the Development launch profile and
  `AdminAuthentication:Enabled`. `.env.local` configures Vite, not the API.
- **400, authentication requires HTTPS:** use the HTTPS Vite URL and restart Vite
  after editing `.env.local`. Do not bypass the proxy or weaken cookie security.
- **Certificate error:** trust the certificate using `dotnet dev-certs https --trust`
  and restart the browser. Do not disable browser TLS validation.
- **Redirect URI mismatch:** compare the exact `localhost:5173` Web callback URI and
  ensure the client ID belongs to CandleForge Development.
- **Authentication failed:** verify the client secret **value** and Development app
  registration. Do not post secrets, tokens or complete callback URLs in logs/chat.
- **Admin status remains false:** copy the Development subject and restart the API.

See Microsoft's [development certificate documentation](https://learn.microsoft.com/en-us/dotnet/core/tools/dotnet-dev-certs),
[User Secrets documentation](https://learn.microsoft.com/en-us/aspnet/core/security/app-secrets),
and [OIDC logout requirements](https://learn.microsoft.com/en-us/entra/identity-platform/v2-protocols-oidc#send-a-sign-out-request).
