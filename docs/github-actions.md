# GitHub Actions CI

The [CI workflow](../.github/workflows/ci.yml) runs on GitHub-hosted Ubuntu 24.04
runners for pull requests targeting `develop` or `main`, pushes to those branches,
and manual dispatch. Superseded runs for the same ref are cancelled. Both jobs
must pass before merging.

| Job | Verification |
| --- | --- |
| Backend | .NET restore and Release solution build, unit/adapter tests, deployment, systemd unit and rollback tests, Flyway migration/validation and PostgreSQL integration tests |
| Frontend | Locked npm install, Node tests, TypeScript checking and Vite production build |

The backend uses the SDK declared in `global.json`, and the frontend uses Node
26.15.1 with bundled npm 11.21.3, selected from `src/CandleForge.Admin/.nvmrc`.
The package manifest enforces the supported Node and npm versions. NuGet packages are cached
by SDK and project dependency declarations. npm's download cache is keyed by
`src/CandleForge.Admin/package-lock.json`. Dependency restore runs on every CI
execution, including cache hits.

The backend downloads Flyway CLI 11.8.2 (the version previously validated with
this project's migrations) and reuses `ci/test-postgres.sh`, the same integration
test entry point as Jenkins. It creates a new `postgres:19.0` container with a
generated password and an automatically assigned loopback port. Flyway applies
and validates the migration history, and integration tests exercise separate
schemas and upgrade paths. The script removes the container and volumes on exit;
the hosted runner is disposable. Both backend test selections must contain
executed, passing tests; `ci/verify-test-results.py` rejects skipped and empty
selections. Available TRX reports are attached to the workflow run as
`backend-test-results` for 14 days, including on test failure.

The workflow requires only read access to repository contents and leaves no
checkout credentials in Git configuration. Integration tests and frontend
tests use local fixtures, so no staging/production secrets are needed. Jenkins
continues to build release artifacts and deploy `develop` to staging and version
tags on `main` to production using its separate credentials. GitHub Actions runs
verification only, including for pull requests from forks.

Dependabot pull requests follow the same checks. See the
[dependency review workflow](git-dependabot.md).

## Required status checks

1. Enable GitHub Actions in the repository settings if necessary.
2. Open or update a pull request targeting `develop` or `main` and verify the
   `CI` workflow executes both `Backend` and `Frontend` jobs successfully.
3. Configure a branch protection rule or ruleset for `develop` and `main` under
   repository **Settings → Rules** (or **Branches** for classic protection).
4. Require a pull request and successful status checks before merging. Select
   the checks corresponding to the `Backend` and `Frontend` jobs from the
   observed workflow runs. The job names are intentionally stable.
5. Where available, select GitHub Actions as the expected check source and
   require branches to be up to date before merging. Keep independent Jenkins
   checks if they are already required by the repository.

Repository settings are configured separately from the workflow. See
[GitHub's protected branches documentation](https://docs.github.com/en/repositories/configuring-branches-and-merges-in-your-repository/managing-protected-branches/about-protected-branches).

## Run the same checks locally

On a Linux development environment with the repository .NET SDK, Node.js 26.15.1
or compatible newer 26.x, npm 11.21.3 or compatible newer 11.x, Python 3, Flyway,
Docker, rsync, flock and systemd-analyze:

```bash
dotnet restore CandleForge.slnx
dotnet build CandleForge.slnx --configuration Release --no-restore
dotnet test CandleForge.slnx --configuration Release --no-build \
  --filter 'FullyQualifiedName!~CandleForge.Tests.PostgresTests' \
  --logger 'trx;LogFileName=unit.trx' --results-directory TestResults/unit
python3 ci/verify-test-results.py TestResults/unit/unit.trx
bash ci/test-deploy-web.sh
bash ci/test-deploy-market-data.sh
bash ci/test-market-data-systemd.sh
bash ci/test-postgres.sh

cd src/CandleForge.Admin
npm ci --no-audit --no-fund --engine-strict
npm test
npm run build
```

For deployment and agent requirements, see [Jenkins CI](jenkins.md).
