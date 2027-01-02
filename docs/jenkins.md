# Jenkins CI

GitHub Actions also validates changes using the shared integration and deployment
test scripts. See [GitHub Actions CI](github-actions.md) for workflow triggers,
test reports and required pull request checks.

The root `Jenkinsfile` builds and tests every discovered branch or pull request and
archives a framework-dependent console release package. After successful verification,
`develop` deploys the API, frontend and market-data CLI to staging. Release tags matching `vMAJOR.MINOR.PATCH`
(for example `v1.0.0`) deploy to production only if their commit is on `origin/main`.
Other branches and pull requests do not deploy. Both deployment targets run Flyway
`migrate` and `validate` before installing and starting the new API version.

## Agent prerequisites

Provision a dedicated Linux agent labelled `candle-forge-linux` with:

- Git, Bash, Python 3, tar, rsync, flock, systemd-analyze, and standard Unix utilities.
- Node.js 26.x (at least 26.15.1) and npm 11.x (at least 11.21.3) on the agent's
  PATH, with registry access. The exact baseline is in `src/CandleForge.Admin/.nvmrc`.
- The .NET SDK selected by `global.json`.
- Flyway CLI on `PATH`, including its Java runtime and PostgreSQL support.
- Docker CLI connected to a local Docker Engine, with permission to run containers.
- Network access to the Git host, NuGet, and the PostgreSQL container image registry.

For the Node.js 26 upgrade, provision the new runtime on the agent before building
the upgrade branch. Node 26.15.1 includes npm 11.21.3. The official Linux Node 26
binary requires libatomic (on Ubuntu, `libatomic1`). Retain the previous Node 24
installation if older release tags need to be rebuilt, and select the runtime
compatible with the version in the checked-out branch. See the
[Node.js 26 LTS release notes](https://nodejs.org/en/blog/release/v26.13.0).

Verify the version available to the Jenkins service account (using the same PATH
as the agent) before running the pipeline:

```bash
sudo -u jenkins-agent node --version
sudo -u jenkins-agent npm --version
```

The Prerequisites stage prints the pinned baseline and detected tool versions.
The frontend dependency installation enforces the package's engine constraints.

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
8. Configure the two deployment Flyway **Secret file** credentials described below.
   Their bindings are scoped to the deployment stage, after branch/tag eligibility and
   production ancestry verification. Ordinary branch and PR builds do not bind them.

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

The deployment-script test stage runs `ci/test-deploy-web.sh`,
`ci/test-deploy-market-data.sh` and `ci/test-market-data-systemd.sh`. Temporary
fixtures, mocked tools and offline `systemd-analyze verify` check staging/production
ordering, migration and validation failures, credentials, complete release artifacts,
timer contracts, drain/resume guards and atomic release rollback. The live services
and database configuration are not used by these tests.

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
| `v1.0.0` and other version tags on main | `/opt/candleforge-production/api` | `/var/www/candleforge` | `candleforge-api.service` | `127.0.0.1:5080` |

Provision these directories once, owned by the agent account (`jenkins-agent` on this VPS):

```bash
sudo mkdir -p /opt/candleforge-production/api /opt/candleforge-staging/api \
    /var/www/candleforge /var/www/candleforge-staging
sudo chown jenkins-agent:jenkins-agent /opt/candleforge-production /opt/candleforge-staging
sudo chown -R jenkins-agent:www-data /opt/candleforge-production/api /opt/candleforge-staging/api \
    /var/www/candleforge /var/www/candleforge-staging
sudo setfacl -m u:jenkins-agent:--x /var/www
sudo chmod 755 /opt/candleforge-production /opt/candleforge-staging \
    /opt/candleforge-production/api /opt/candleforge-staging/api \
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
`candleforge-api.service`, user `candleforge`, `/opt/candleforge-production/api`, port 5080 and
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

### Deployment database credentials

In Jenkins credentials storage, add these **Secret file** credentials, accessible to
the deployment job:

| Environment | Credential ID | File contents |
| --- | --- | --- |
| Staging | `candleforge-staging-flyway` | Flyway `.conf` for the staging database |
| Production | `candleforge-production-flyway` | Flyway `.conf` for the production database |

For example, upload a UTF-8 file named `flyway-staging.conf` containing:

```properties
flyway.url=jdbc:postgresql://127.0.0.1:5434/candleforge_staging
flyway.user=candleforge
flyway.password=REPLACE_WITH_STAGING_DATABASE_PASSWORD
flyway.schemas=public
flyway.defaultSchema=public
```

Use the actual VPS database address, port, user and password. Production must use its
own database configuration, for example `candleforge` instead of `candleforge_staging`.
The databases and roles must already exist, and the migration role needs DDL privileges
for the target schema. Match `schemas` and `defaultSchema` to the existing
`flyway_schema_history`; do not create a second migration history for an existing database.

Keep the connection keys in the shown `flyway.key=value` format. Jenkins binds the
uploaded file as `FLYWAY_DEPLOY_CONFIG`; no secret configuration is committed,
copied into the API directory or archived. Do not reuse the API's systemd authentication
environment file or its Npgsql connection string as a Flyway configuration file.
The Credentials Binding plugin's [file binding](https://www.jenkins.io/doc/pipeline/steps/credentials-binding/)
is used at workspace scope without changing into a browsable subdirectory.

Preflight checks require the bound file and explicit URL/user/password keys before
stopping the service. Inherited `FLYWAY_*` environment settings are cleared only in the
migration subprocess: stale test-database settings must not override deployment credentials.
Flyway normally gives environment variables precedence over configuration files;
see [configuration precedence](https://documentation.red-gate.com/flyway/reference/configuration-precedence).

### Deployment order and failure handling

The API publish output includes `flyway.conf` and `database/migrations` from the same
checkout as the API binaries. With the environment's deployment lock held, deployment:

1. Stops the target API service.
2. Runs Flyway `migrate` and then `validate` against the bound database configuration
   using the published artifact's migration directory.
3. Synchronizes the new API files and starts its service only if both commands succeed.
4. Waits for local API health before synchronizing the UI.

Flyway is pinned to the latest version in that artifact; automatic baselining remains
disabled. Missing migration files fail preflight; missing migration locations fail Flyway.
Migration and validation output is suppressed because driver diagnostics can contain
connection details. Jenkins reports the failed action and target without credentials.
For diagnosis, run Flyway with the same artifact/configuration in a protected operator
session; do not print the credential file in Jenkins logs.

Deployment then verifies health and
the frontend through the public HTTPS origin. Files use 644 and directories 755.
`rsync --delete` removes obsolete build files: keep secrets, logs and manual
configuration outside both destination directories. Microsoft authentication requires a protected
environment file and a persistent writable key directory for each service. Provision
these and the systemd drop-in before enabling login; see the
[authentication guide](authentication.md). Jenkins must not sync or remove these files.

An environment-specific filesystem lock serializes deployment across release-tag
jobs. In-place deployment causes brief downtime and has no automatic rollback.
If migration or validation fails, the build fails, the API remains stopped, and neither
API nor frontend files are synchronized. Do not automatically restart the previous
version: earlier migrations may already have committed. Inspect the database state and
resolve the failure before retrying. Migrations should be rehearsed on staging, with
an appropriate database backup available before production changes.
If synchronization or startup fails, inspect the service and database compatibility
before redeploying a known-good revision. Database migrations are not automatically undone.
A failed API health check prevents the frontend deployment. A failed public
check fails the build but does not undo files already deployed. No Nginx reload is needed.

## Market-data deployment

After web deployment (including Flyway), the same eligible build deploys the
published CLI, verification and repair scripts, central/legacy service and timer
templates, environment examples and maintenance timer helper. The framework-dependent
package is portable; the VPS needs the matching .NET runtime. The agent runs
locally on the VPS and needs no SSH or SCP credentials.

| Trigger | Active directory | Release directory |
| --- | --- | --- |
| `develop` | `/opt/candleforge-staging/market-data` | `/opt/candleforge-staging/market-data-releases` |
| Eligible release tag | `/opt/candleforge-production/market-data` | `/opt/candleforge-production/market-data-releases` |

The package stage copies reviewed unit files under `systemd/staging` and
`systemd/production` and the helper under `systemd/maintenance-timers.sh`.
The deploy script checks the complete portable unit and wrapper set, copies into
a new release directory, verifies all four batch commands in CLI help and atomically
switches the active symlink. Previous releases are retained for manual rollback.
Failed copies or checks leave the active link unchanged. Remove unused releases
manually only after checking that no jobs use them. A running job may span a
deployment, so avoid switching versions during long imports. Web and CLI deployment
are separate operations. If CLI deployment fails, the web deployment and any
committed migrations remain in place.

### One-time VPS preparation

Install the systemd units from the reviewed `deploy/systemd/staging` and
`deploy/systemd/production` templates as described in [Linux scheduling](linux-market-data.md).
Install from the active release after checking its COMMIT and matching environment.
Unit files and environment secrets remain administrator-managed. Jenkins does not
enable timers, run imports, or modify the environment files. Reinstall reviewed
unit templates and run `systemctl daemon-reload` when units change.

The web deployment already requires the agent to own
`/opt/candleforge-staging` and `/opt/candleforge-production` and their deployment
locks. Ensure `rsync`, `flock`
and the matching `dotnet` are on the agent's PATH. Convert an existing manual
CLI directory to a symlink once, in a maintenance window. Pause the environment's
timers and wait for its market-data services to finish before moving files.
The following example assumes the existing staging directory is a real directory
and no `manual-initial` release exists.

```bash
base=/opt/candleforge-staging
sudo test -d "$base/market-data" && sudo test ! -L "$base/market-data" &&
sudo test ! -e "$base/market-data-releases/manual-initial" &&
sudo install -d -o jenkins-agent -g jenkins-agent -m 755 "$base/market-data-releases" &&
sudo mv "$base/market-data" "$base/market-data-releases/manual-initial" &&
sudo ln -s "$base/market-data-releases/manual-initial" "$base/market-data"
```

Repeat with `base=/opt/candleforge-production` for production if its manual directory
exists. If there is no existing directory, install the release parent and place
an initial CLI release there before creating the link. Verify the service users
can traverse and read the initial release. Resume only the timers that were
previously enabled. The Jenkins account must own the base directory so it can
replace the symlink; service accounts need read access only.

### Migrating an existing production directory

Older installations may still use `/opt/candleforge`. Before deploying this
pipeline, inspect the production API unit with `systemctl cat candleforge-api.service`
and inventory the directory and any production market-data units. Plan a
maintenance window, stop affected timers and wait for running jobs to finish.
Stop the API before copying or relocating its files. Prepare
`/opt/candleforge-production` with the permissions above and transfer the
deployment files. Update the API unit's `WorkingDirectory` and `ExecStart` to
the new path, and install the matching production market-data templates if used.
Check any absolute symlink targets in `market-data` and
`market-data-releases` after copying. Run `systemctl daemon-reload`, start
the API, verify its health and the CLI, then restore previously enabled timers.
Keep the old directory until verification succeeds. The PostgreSQL directory
`/opt/candleforge-postgres`, database names, environment files and
`/var/www/candleforge` are unaffected by this path change.

Verify a successful `develop` deployment and the active link on staging before
creating a new production release tag. The pipeline does not perform a historical
import or bootstrap production synchronization.

## Verification

Before considering the Jenkins integration complete, run it on the configured agent
and check that all stages pass, both test suites appear, and the release package is
downloadable. Confirm that a failing test or migration produces a failed build and
that the disposable database is removed after failure or cancellation. Controller
configuration and these live checks cannot be verified from the repository alone.
Verify both deployment credential bindings and a successful V13 deployment on staging
before releasing a new production tag. Older release tags retain their original pipeline.
