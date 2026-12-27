# Jenkins CI

The root `Jenkinsfile` builds and tests every discovered branch or pull request and
archives a framework-dependent console release package. After successful verification,
`develop` deploys the API and frontend to staging. Release tags matching `vMAJOR.MINOR.PATCH`
(for example `v1.0.0`) deploy to production only if their commit is on `origin/main`.
Other branches and pull requests do not deploy. Deployment does not run database migrations.

## Agent prerequisites

Provision a dedicated Linux agent labelled `candle-forge-linux` with:

- Git, Bash, Python 3, tar, and standard Unix utilities.
- Node.js 24.x (at least 24.15.0) and npm 11.x on the agent's PATH, with registry access.
- The .NET SDK selected by `global.json`.
- Flyway CLI on `PATH`, including its Java runtime and PostgreSQL support.
- Docker CLI connected to a local Docker Engine, with permission to run containers.
- Network access to the Git host, NuGet, and the PostgreSQL container image registry.

The agent must run directly on the Docker host with access to its loopback published
ports; a remote Docker daemon or an agent inside an isolated container is not supported
by this initial pipeline. Docker access grants broad control of the host. Run only
trusted repository changes on this agent; do not automatically execute untrusted fork
pull requests with repository credentials or Docker access.

## Jenkins configuration

1. Install Pipeline, Git, MSTest (for TRX test results), and the branch-source plugin
   matching the repository host.
2. Create a Multibranch Pipeline and configure the repository and its checkout
   credentials using Jenkins credentials storage. Use a Username/Password credential
   for this HTTPS repository (GitHub username or `x-access-token`, with the PAT as
   password). The production ancestry check reuses that credential through the Git
   plugin's `gitUsernamePassword` binding; `checkout scm` does not expose credentials
   to later shell commands. Keep the Git and Credentials Binding plugins installed.
3. Enable branch and pull-request discovery as supported by the branch-source plugin.
   Configure its strategy to avoid duplicate builds for branches with pull requests.
4. Set the script path to `Jenkinsfile`.
5. Configure the Git-host webhook for the chosen branch-source plugin and run an initial
   repository scan. Enable periodic indexing if webhooks are unavailable.
6. Verify that a push to a discovered branch and a pull-request update trigger builds.
7. Enable tag discovery and a build strategy that builds release tags; branch discovery
   alone does not ensure Jenkins builds tags. Protect release tags and `main` in GitHub.

For production, Jenkins fetches `main` with the checkout credentials and verifies
that the tag's commit is in its history. Shallow workspaces are unshallowed for this
check. Credentials are scoped to this fetch and never embedded in the remote URL.
An existing tag uses the Jenkinsfile at its tagged commit: changing `develop` or
`main` does not update that tag's pipeline. Release pipeline fixes in a new patch
tag rather than moving an existing release tag.

The Jenkinsfile alone does not install plugins or configure webhooks. Those settings
must be applied on the Jenkins controller. Consult the official
[Pipeline syntax](https://www.jenkins.io/doc/book/pipeline/syntax/) and
[MSTest step reference](https://www.jenkins.io/doc/pipeline/steps/mstest/).

## Build behavior

The pipeline checks out a clean workspace, checks tools, restores dependencies, and
builds the solution in Release mode, including the API host. A separate Frontend build
stage installs locked npm dependencies, runs the frontend's Node tests, and performs
TypeScript checks and the Vite build. Frontend tests use mocked responses and no live
identity provider. The full Microsoft browser workflow is verified separately on staging.
Frontend setup is described in [local admin frontend development](admin-development.md).
Unit and adapter tests run separately from
PostgreSQL integration tests. Both produce TRX reports; empty selections, skipped
tests, and failed tests fail CI.

Integration tests use a fresh `postgres:19.0` container with a random password, an
automatically assigned loopback port, and disposable storage. No `.env` file or Jenkins
database secret is needed. Flyway migrates and validates the fresh database, then the
existing tests exercise their own isolated schemas, including migration upgrades and
rollback behavior. Credentials are passed through environment variables and must never
be printed. The password is ephemeral, not a production credential.

Each build removes its database container and volumes on exit, with an additional
Jenkins cleanup step for interrupted shells. Concurrent builds of one branch are
queued; separate branches use independent containers and ports. If an agent or Docker
daemon becomes unreachable, inspect and remove abandoned test containers and volumes
on that host before reusing it. Cleanup requires the agent and daemon to be available.

Successful builds archive `candle-forge-<full-commit-id>.tar.gz`, containing the published
application, migration files, example configurations, and a `COMMIT` file. The target
host needs the matching .NET runtime and Flyway for migration execution. This is not a
self-contained or single-file executable.

Jenkins publishes test results and archives available TRX reports even when tests fail.
The pipeline timeout is 20 minutes. It retains 20 builds and artifacts from 10 builds.

## Local VPS web deployment

The `candle-forge-linux` agent must run on the web VPS. Install `rsync`, `curl`,
`flock` (util-linux), sudo and the matching ASP.NET Core runtime there. The one-time
directory setup below also uses `setfacl` from the `acl` package. No SSH transfer
is used. `ci/deploy-web.sh` uses these fixed destinations:

| Trigger | API directory | Frontend directory | systemd service | API binding |
| --- | --- | --- | --- | --- |
| `develop` | `/opt/candleforge-staging/api` | `/var/www/candleforge-staging` | `candleforge-staging-api.service` | `127.0.0.1:5081` |
| `v1.0.0` and other version tags on main | `/opt/candleforge/api` | `/var/www/candleforge` | `candleforge-api.service` | `127.0.0.1:5080` |

Provision these directories once, owned by the agent account (`jenkins-agent` on this VPS):

```bash
sudo mkdir -p /opt/candleforge/api /opt/candleforge-staging/api \
    /var/www/candleforge /var/www/candleforge-staging
sudo chown jenkins-agent:jenkins-agent /opt/candleforge /opt/candleforge-staging
sudo chown -R jenkins-agent:www-data /opt/candleforge/api /opt/candleforge-staging/api \
    /var/www/candleforge /var/www/candleforge-staging
sudo setfacl -m u:jenkins-agent:--x /var/www
sudo chmod 755 /opt/candleforge /opt/candleforge-staging \
    /opt/candleforge/api /opt/candleforge-staging/api \
    /var/www/candleforge /var/www/candleforge-staging
```

The API must run under a separate unprivileged service account with read access to
its publish directory, not as root or Jenkins. For example, create a system account
`candleforge-staging` and install this root-owned unit as
`/etc/systemd/system/candleforge-staging-api.service`:

```ini
[Unit]
Description=Candle Forge staging API
After=network.target

[Service]
User=candleforge-staging
WorkingDirectory=/opt/candleforge-staging/api
ExecStart=/usr/bin/dotnet /opt/candleforge-staging/api/CandleForge.Api.dll --urls http://127.0.0.1:5081
Environment=ASPNETCORE_ENVIRONMENT=Staging
Restart=on-failure
RestartSec=5
NoNewPrivileges=true
PrivateTmp=true
ProtectHome=true
ProtectSystem=strict

[Install]
WantedBy=multi-user.target
```

Verify the `dotnet` path on the VPS. Create the production unit similarly, using
`candleforge-api.service`, user `candleforge`, `/opt/candleforge/api`, port 5080 and
`ASPNETCORE_ENVIRONMENT=Production`. Run `sudo systemctl daemon-reload` and enable
both services. The first deployment supplies their executable files.

Using `visudo`, grant Jenkins passwordless permission only for `systemctl stop` and
`systemctl start` for these two units. Match the absolute systemctl path on the VPS;
for `/usr/bin/systemctl`, the sudoers entry is:

```sudoers
jenkins-agent ALL=(root) NOPASSWD: /usr/bin/systemctl stop candleforge-staging-api.service, /usr/bin/systemctl start candleforge-staging-api.service, /usr/bin/systemctl stop candleforge-api.service, /usr/bin/systemctl start candleforge-api.service
```

Configure Nginx and valid HTTPS certificates before deploying: production serves
`/var/www/candleforge` at `https://candleforge.blackwidow.work`, staging serves
`/var/www/candleforge-staging` at `https://candleforge-staging.blackwidow.work`.
Proxy `/api/*` to the corresponding loopback port without stripping `/api`.
This pipeline does not install Nginx configuration, certificates or systemd units.

Deployment publishes the API, stops its service, synchronizes its files, starts it
and waits for local health before synchronizing the UI. It then verifies health and
the frontend through the public HTTPS origin. Files use 644 and directories 755.
`rsync --delete` removes obsolete build files: keep secrets, logs and manual
configuration outside both destination directories. There is no migration step;
the API does not access PostgreSQL. Microsoft authentication requires a protected
environment file and a persistent writable key directory for each service. Provision
these and the systemd drop-in before enabling login; see the
[authentication guide](authentication.md). Jenkins must not sync or remove these files.

An environment-specific filesystem lock serializes deployment across release-tag
jobs. In-place deployment causes brief downtime and has no automatic rollback.
If synchronization or startup fails, inspect the service and redeploy a known-good
revision. A failed API health check prevents the frontend deployment. A failed public
check fails the build but does not undo files already deployed. No Nginx reload is needed.

## Verification

Before considering the Jenkins integration complete, run it on the configured agent
and check that all stages pass, both test suites appear, and the release package is
downloadable. Confirm that a failing test or migration produces a failed build and
that the disposable database is removed after failure or cancellation. Controller
configuration and these live checks cannot be verified from the repository alone.
