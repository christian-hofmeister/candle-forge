# Jenkins CI

The root `Jenkinsfile` builds and tests every discovered branch or pull request and
archives a framework-dependent release package. It does not deploy the application
or access a development or production database.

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
   credentials using Jenkins credentials storage. No production credentials are needed.
3. Enable branch and pull-request discovery as supported by the branch-source plugin.
   Configure its strategy to avoid duplicate builds for branches with pull requests.
4. Set the script path to `Jenkinsfile`.
5. Configure the Git-host webhook for the chosen branch-source plugin and run an initial
   repository scan. Enable periodic indexing if webhooks are unavailable.
6. Verify that a push to a discovered branch and a pull-request update trigger builds.

The Jenkinsfile alone does not install plugins or configure webhooks. Those settings
must be applied on the Jenkins controller. Consult the official
[Pipeline syntax](https://www.jenkins.io/doc/book/pipeline/syntax/) and
[MSTest step reference](https://www.jenkins.io/doc/pipeline/steps/mstest/).

## Build behavior

The pipeline checks out a clean workspace, checks tools, restores dependencies, and
builds the solution in Release mode, including the API host. A separate Frontend build
stage installs locked npm dependencies and runs TypeScript checks and the Vite build.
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

## Verification

Before considering the Jenkins integration complete, run it on the configured agent
and check that all stages pass, both test suites appear, and the release package is
downloadable. Confirm that a failing test or migration produces a failed build and
that the disposable database is removed after failure or cancellation. Controller
configuration and these live checks cannot be verified from the repository alone.
