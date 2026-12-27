# Administrator authentication

The API uses the first-party ASP.NET Core OpenID Connect handler with Microsoft's
`consumers` authority and the authorization-code flow with PKCE. The API is the
confidential Web client; React never receives client credentials or Microsoft tokens.
Only `openid` and `profile` are requested. Microsoft Graph is not used.

Authentication is disabled by default so an unconfigured local health check still
works. This does **not** disable authorization: protected requests return 401 and
login returns 503. Enabling authentication validates required configuration at startup.
Authentication configuration changes require a service restart.

## Access rules and endpoints

| Endpoint | Access | Behavior |
| --- | --- | --- |
| `GET /api/health` | Public | Liveness only; kept public for Jenkins deployment checks |
| `GET /api/openapi/v1.json` | Public | Public contract metadata; no credentials or user data |
| `GET /api/auth/session` | Public | Current caller's session, name, issuer, subject and admin status; anonymous callers receive null identity fields |
| `GET /api/auth/login` | Public | Redirects the browser to Microsoft; returns 503 when disabled |
| `GET /api/auth/csrf` | Signed in, including unapproved users | Issues a CSRF cookie and request token |
| `POST /api/auth/logout` | Signed in, with CSRF token | Deletes the local session and redirects through Microsoft logout |

OIDC protocol paths `/api/signin-oidc`, `/api/signout-callback-oidc` and
`/api/signout-oidc` are handled by authentication middleware, not business endpoints.
Microsoft callback validation uses state, correlation, nonce, issuer, audience,
signature and token lifetime validation. Only the fixed consumer issuer/tenant is accepted.

New endpoints require administrator authorization by default, even without an explicit
`RequireAuthorization()` call. `RequireAuthorization()` uses the same admin policy.
Only use `AllowAnonymous()` or the `SignedIn` policy deliberately. Unauthenticated
requests receive 401; authenticated users without permission receive 403, with no
automatic HTML login redirect. Do not mark business endpoints anonymous.
OpenAPI marks protected operations with the session-cookie security scheme and
documents the 401/403 responses; public operations have no security requirement.

The admin allowlist matches the validated issuer and `sub` claim, never email, display
name or an unverified claim sent by the frontend. Microsoft subjects are pairwise per
client ID: staging and production registrations need separate subject approvals.
An empty allowlist grants nobody administrator access. The allowlist is checked for
each request, so removed users do not retain authorization through an old session.
This initial configuration supports multiple approved administrators but has no user
management screen, role database or automatic registration.

Auth responses use `Cache-Control: no-store`. Cookies are host-only, Secure, HttpOnly
and use environment-specific `__Host-` names with path `/`. The session is SameSite=Lax,
lasts eight hours without sliding renewal, and contains identity claims rather than
access, refresh or ID tokens. Staging and production use different protection purposes
as well as separate credentials, cookie names and key directories. Replaying a captured
session ticket is not individually revocable; logout deletes the browser cookie and
admin removal revokes access. Server-side session storage can be added if individual
ticket revocation becomes a requirement.

## Microsoft Entra registration

Create separate `CandleForge Staging` and `CandleForge Production` registrations.
Choose the **Web** platform and supported accounts that include personal Microsoft
accounts. Keep implicit grant and public-client flows disabled. Configure these
exact redirect URIs:

| Environment | Redirect URI |
| --- | --- |
| Staging | `https://candleforge-staging.blackwidow.work/api/signin-oidc` |
| Production | `https://candleforge.blackwidow.work/api/signin-oidc` |

Create a separate client credential for each registration. Record the client ID,
secret **value** and expiry securely. Do not commit credentials, place them in
frontend environment variables, or send them in chat. No Graph API permissions are
required. The application's authority uses `consumers`, not your subscription's
directory ID. Callbacks and post-logout destinations use the configured origin;
there is no caller-supplied return URL.

## VPS configuration (staging first)

The existing service runs as `candleforge-staging`, independently of `jenkins-agent`.
Create protected configuration and persistent keys outside the rsync destinations:

```bash
sudo install -d -m 700 /etc/candleforge-staging
sudo install -d -m 700 -o candleforge-staging -g candleforge-staging \
    /var/lib/candleforge-staging /var/lib/candleforge-staging/keys
sudo touch /etc/candleforge-staging/api.env
sudo chmod 600 /etc/candleforge-staging/api.env
sudo chown root:root /etc/candleforge-staging/api.env
sudoedit /etc/candleforge-staging/api.env
```

Use this systemd environment-file format, replacing the credential placeholders:

```ini
AdminAuthentication__Enabled=true
AdminAuthentication__ClientId=YOUR-STAGING-CLIENT-ID
AdminAuthentication__ClientSecret='YOUR-STAGING-SECRET-VALUE'
AdminAuthentication__PublicOrigin=https://candleforge-staging.blackwidow.work
AdminAuthentication__DataProtectionKeysPath=/var/lib/candleforge-staging/keys
```

Leave `AdminSubjects` unset for the first login. Do not add a placeholder subject.
Add this drop-in using `sudo systemctl edit candleforge-staging-api.service`:

```ini
[Service]
EnvironmentFile=/etc/candleforge-staging/api.env
StateDirectory=candleforge-staging
StateDirectoryMode=0700
UMask=0077
```

`StateDirectory` permits writes under `/var/lib/candleforge-staging` even when the
existing unit uses `ProtectSystem=strict`. Keep the key directory writable only by
the API service account; Jenkins must not synchronize or delete it. Keys persisted
to this Linux directory are not automatically encrypted at rest. Protect their
permissions and store any backups encrypted. Retain old keys so existing cookies
remain readable; losing the key ring signs everyone out. The application name is
stable across publish paths and changes by environment.

After deploying the API implementation and creating the configuration:

```bash
sudo systemctl daemon-reload
sudo systemctl restart candleforge-staging-api.service
sudo systemctl status candleforge-staging-api.service
curl --fail https://candleforge-staging.blackwidow.work/api/health
```

For production, repeat with service/user `candleforge`, service unit
`candleforge-api.service`, `/etc/candleforge/api.env`, `/var/lib/candleforge/keys`,
`StateDirectory=candleforge`, the production registration and production origin.
Never reuse the staging secret or key ring in production.

## Nginx and HTTPS

Keep the API bound to loopback (`127.0.0.1:5081` for staging and port 5080 for production).
The `/api/` proxy must preserve the prefix and overwrite forwarded headers:

```nginx
location /api/ {
    proxy_pass http://127.0.0.1:5081;
    proxy_set_header Host $host;
    proxy_set_header X-Forwarded-Proto $scheme;
    proxy_set_header X-Forwarded-For $remote_addr;
}
```

Use port 5080 in the production site. Nginx terminates HTTPS with the corresponding
certificate and redirects public HTTP to HTTPS. The API trusts one proxy hop from
IPv4/IPv6 loopback only, and does not trust `X-Forwarded-Host`. Auth endpoints require
HTTPS after forwarded-header processing. Do not enable broad forwarded-header trust.
No CORS configuration is needed because frontend and API share an origin.

## First identity approval and staging verification

1. Visit `/api/auth/session`: expect `isAuthenticated: false`.
2. Select **Sign in with Microsoft** in the frontend and sign in with your personal
   Microsoft account. The browser returns to the frontend root. Direct navigation to
   `/api/auth/login` also starts the same flow.
3. Open `/api/auth/session`. It should show `isAuthenticated: true`, `isAdmin: false`
   and your validated `issuer` and `subject`. Confirm you signed in with the intended
   account. This only displays the current caller's identity and grants no admin access.
4. Add `AdminAuthentication__AdminSubjects__0=THE-EXACT-SUBJECT` to the protected
   environment file. Restart the service and revisit session: expect `isAdmin: true`.
   The existing session should survive the restart.
5. Test another Microsoft account: it may sign in but must show `isAdmin: false`.
6. Select **Sign out** in the frontend. The frontend obtains a fresh CSRF token and
   submits a normal POST form to navigate through Microsoft logout. The following
   browser-console alternative on the **same origin** remains useful for diagnostics:

```javascript
const response = await fetch('/api/auth/csrf');
if (!response.ok) throw new Error('CSRF token request failed');
const csrf = await response.json();
const form = document.createElement('form');
form.method = 'POST';
form.action = '/api/auth/logout';
const token = document.createElement('input');
token.type = 'hidden';
token.name = csrf.formFieldName;
token.value = csrf.requestToken;
form.appendChild(token);
document.body.appendChild(form);
form.submit();
```

After Microsoft logout returns to the frontend, session should be anonymous. Logout
is a form navigation because following a Microsoft redirect with `fetch` would cross
origins. For future JSON mutations, obtain the CSRF token and send it as the
`X-CSRF-TOKEN` header along with the same-origin session cookie. Missing, invalid or
another user's CSRF token returns 400. Fetch a new token after changing identity.
GET requests must not mutate application state. OIDC protocol callbacks use their own
state/nonce protections and run before the application CSRF middleware.

Public health and OpenAPI remain accessible after sign-out. Repeat the workflow after
a deployment to verify persistent keys and the reverse proxy. Automated tests use a
local simulated issuer and make no Microsoft requests; real consent, registration,
provider logout and production cookies still require this live staging check.

## Local development and credential rotation

Health and OpenAPI work over the existing local HTTP development setup with
authentication disabled. The [local Microsoft authentication guide](local-authentication.md)
configures Vite HTTPS at `https://localhost:5173`, a separate Development registration,
API User Secrets and a persistent external key directory. This allows complete
feature-branch login/logout testing without a staging deployment. Secure cookies
are not weakened for HTTP development; never put credentials in Vite configuration.

Before a client secret expires, create a replacement in the same registration,
update only the protected environment file, restart the service and verify login.
Remove the old credential in Entra after verification. Existing cookie sessions
remain independent of the client secret. Do not enable token/PII logging or dump the
environment when diagnosing login failures. The API returns a generic authentication
error rather than provider exception details.

The OIDC dependency currently pins `Microsoft.Bcl.Cryptography` 10.0.16 to avoid the
vulnerable transitive 10.0.2 version ([GHSA-jhxf-6qff-p2jg](https://github.com/advisories/GHSA-jhxf-6qff-p2jg)). Keep the VPS .NET/ASP.NET
runtime patched separately; a package pin does not update the installed runtime.
