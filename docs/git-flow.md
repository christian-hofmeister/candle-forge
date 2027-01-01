# Git Branch Flow and Release Management

Candle Forge uses a simplified GitFlow strategy, with `develop` as the
default integration branch and staging deployment source. Production releases
are explicitly tagged on `main`.

## Branch responsibilities

| Branch | Purpose | Usual base | Merge target |
| --- | --- | --- | --- |
| `main` | Production-ready history and release tags | | |
| `develop` | Integration and staging | | |
| `feature/*` | Features, refactoring or issue-based work | `develop` | `develop` |
| `docs/*` | Standalone documentation changes | `develop` | `develop` |
| `bugfix/*` | Fixes for development or staging | `develop` | `develop` |
| `chore/*` | Dependency updates, CI and maintenance | `develop` | `develop` |
| `hotfix/*` or `bugfix/*` | Urgent production fixes | `main` | `main`, then synchronize into `develop` |
| `release/*` | Optional isolated release preparation | `develop` | `main`, then synchronize release-only changes into `develop` |

The normal release path is a direct pull request from `develop` into `main`.
A release branch is useful when final adjustments must be isolated from ongoing
development.

```text
feature / docs / bugfix / chore -> develop (staging)
                                      |
                                      v
                                     main -> vX.Y.Z tag (production)
                                      |
                        production hotfix -> main -> patch tag
                                      |
                                      +--> develop (back-merge PR)
```

## Feature branch flow

Start with a clean working tree and the latest integration branch. Use an issue
number and descriptive title when the work has a corresponding GitHub issue.
For example:

```bash
git status --short --branch
git switch develop
git pull --ff-only origin develop
git switch -c feature/123-improve-historical-verification
```

Develop, test and commit focused changes. Stage the intended files and review
the staged diff before committing. Then publish the branch:

```bash
git push -u origin feature/123-improve-historical-verification
```

Create a pull request targeting `develop` and follow the
[pull request workflow](git-pr.md). Once the PR is merged, Jenkins validates
and deploys the updated `develop` commit to staging. Verify relevant behavior
there before including the changes in a production release.

## Merge conventions

| Source | Target | Preferred merge method |
| --- | --- | --- |
| Feature, documentation, development bugfix, chore or Dependabot | `develop` | Squash merge |
| `develop` or an optional release branch | `main` | Merge commit |
| Production hotfix or production bugfix | `main` | Merge commit |
| `main` after a hotfix or release-only changes | `develop` | Merge commit |

Squash merging keeps ordinary changes as focused commits. Release and back-merge
commits preserve the relationship between the integration and production branches,
including the source commits that were staged for release. Review all PRs and
wait for the applicable CI checks, including back-merges. The current repository
allows all three GitHub merge methods. These are the project's review conventions.

## Production hotfix flow

Start a production correction from the current `main` branch so it can be
released independently of unfinished development work.

```bash
git switch main
git pull --ff-only origin main
git switch -c bugfix/123-production-import-failure
```

Implement and test the fix, publish the branch and open a PR targeting `main`.
After the checks and review pass, merge with a merge commit and follow the release
procedure below using a new patch version. Open a PR from `main` into `develop`
and merge it once checks pass so future releases include the fix. Resolve any
conflicts against ongoing development deliberately.

An ordinary release from `develop` may introduce only a merge commit on `main`.
A back-merge is required when `main` contains production fixes or release-only
changes absent from `develop`. Compare the branch contents and history when in doubt.

## Release management

### Choose the release version

Use Semantic Versioning with an explicit `v` prefix for the Git tag.

- `MAJOR` for incompatible releases once the public contract is established.
- `MINOR` for backward-compatible features and substantial improvements.
- `PATCH` for backward-compatible fixes and maintenance releases.

While Candle Forge is in the `0.x` development phase, document incompatible
changes explicitly in the release description. Jenkins recognizes numeric
`vMAJOR.MINOR.PATCH` tags for production deployment.

### Prepare and merge the release

1. Confirm the intended feature and dependency PRs are merged into `develop`.
2. Verify the corresponding staging deployment, including relevant API, frontend,
   database and scheduled market-data behavior.
3. Review any new Flyway migrations, runtime or systemd changes and production
   prerequisites. Arrange a suitable database backup for schema changes.
4. Open a PR from `develop` into `main`, review the diff and wait for CI. Merge
   using a merge commit. If using a release branch, apply the same procedure
   to that branch and carry its release-only changes back into `develop`.
5. Record the source commit reviewed in the release PR and the resulting merge
   commit. These identify the contents intended for deployment.

### Verify and publish the annotated tag

Update local `main` and fetch tags before creating a release tag:

```powershell
git fetch origin --tags
git switch main
git pull --ff-only origin main
git log -1 --oneline
git tag --sort=-version:refname
```

Confirm the commit against the merged release PR on GitHub. Inspect its content,
including any intended migration files or dependency versions. The following
PowerShell example assumes `HEAD` is the intended release merge commit. If main
has advanced, use the actual merge commit SHA from the release PR instead.
Replace the example version and the release source SHA before running it.

```powershell
$tag = 'v0.2.6'
$releaseCommit = (git rev-parse HEAD).Trim()
$sourceCommit = 'REPLACE_WITH_REVIEWED_RELEASE_SOURCE_SHA'

git merge-base --is-ancestor $sourceCommit $releaseCommit
if ($LASTEXITCODE -ne 0) { throw 'The intended changes are missing from the release commit.' }

git merge-base --is-ancestor $releaseCommit origin/main
if ($LASTEXITCODE -ne 0) { throw 'The release commit is outside main history.' }

git show --stat $releaseCommit
git ls-tree -r --name-only $releaseCommit database/migrations/

if (git tag --list $tag) { throw 'This release tag already exists.' }
git tag -a $tag $releaseCommit -m "Release $tag"
if ($LASTEXITCODE -ne 0) { throw 'Tag creation failed.' }

git rev-parse "$tag^{}"
```

Confirm the printed tag commit equals the reviewed release commit. Then push
only the intended tag:

```powershell
git push origin "refs/tags/$tag"
```

Publishing the tag triggers the eligible Jenkins production pipeline. The
ancestry check in the Jenkinsfile also requires the tagged commit to be on
`origin/main`. The pipeline builds the tagged source, validates and applies
Flyway migrations, deploys the web application and publishes the market-data CLI.
See [Jenkins deployment](jenkins.md).

Published release tags are immutable. If a tag targets an unintended or earlier
commit, retain that tag and publish a new patch version targeting the correct
commit after verifying its contents. This preserves a traceable release history.

### Post-deployment verification

Inspect the Jenkins job for the specific tag. Confirm its checkout SHA equals
the dereferenced tag and the deployment stage ran successfully. On the VPS,
the market-data package contains the published commit identity:

```bash
readlink -f /opt/candleforge-production/market-data
cat /opt/candleforge-production/market-data/COMMIT
curl -fsS http://127.0.0.1:5080/api/health
echo
systemctl list-timers 'candle-forge-*-production@*' --all --no-pager
```

Verify expected Flyway versions in the production database, API health through
the configured HTTPS origin, frontend rendering and login/logout if affected,
and the first relevant scheduled market-data runs. Compare their status reports
with the previous known data-quality baseline. Verification and status commands
can return exit code 2 for known unresolved findings, and sync can return 2
when its cursor is already at the cutoff. Inspect the reported outcome.

For staging, use its environment-specific paths, API port 5081 and staging
timer names. See [market-data operations](linux-market-data.md#operations-and-recovery),
[status reporting](market-data-status.md) and [frontend verification](admin-development.md#verification-and-build).

### Corrective releases and rollback

If a production deployment fails, inspect the Jenkins stage, active release,
services and migration history. Prefer a reviewed corrective patch release when
the application or schema needs a forward fix. Keep the existing tag unchanged.

For an operational rollback, coordinate with any running deployment and market-data
jobs. Confirm the previous executable is compatible with the database schema and
configuration currently on the VPS. The market-data CLI retains versioned release
directories, so an administrator can restore a verified previous symlink after
quiescing affected timers and services. The web deployment uses in-place file
synchronization and requires explicit restoration or redeployment of a compatible
artifact. Flyway migrations remain committed and require a separately planned
corrective migration or backup recovery when necessary. Avoid overwriting new
committed data through an unreviewed database restore.

See [deployment order and failure handling](jenkins.md#deployment-order-and-failure-handling),
[market-data deployment](jenkins.md#market-data-deployment) and
[systemd recovery](linux-market-data.md#operations-and-recovery) for the current
operational details.

## Commit messages

Use concise English Conventional Commit prefixes for commit messages and PR
titles where practical. The format is `<type>(<optional scope>): <summary>`.

| Type | Example |
| --- | --- |
| `feat` | `feat(ingestion): add candle aggregation` |
| `fix` | `fix(binance): handle invalid archive timestamps` |
| `perf` | `perf(verification): reuse verified monthly facts` |
| `refactor` | `refactor(application): simplify import orchestration` |
| `test` | `test(postgres): verify writer lock recovery` |
| `docs` | `docs: document release verification` |
| `ci` | `ci: update GitHub Actions workflow` |
| `chore` | `chore(deps): upgrade Npgsql to 11` |
| `style` | `style: align source formatting` |
| `build` | `build: update SDK baseline` |

Suitable scopes include `domain`, `application`, `binance`, `coinbase`,
`postgres`, `verification`, `simulation`, `api`, `frontend`, `deps`, `ci`,
`tests` and `docs`. Use a scope when it clarifies the change.

See the [pull request guide](git-pr.md) and [Dependabot workflow](git-dependabot.md)
for review, local testing and branch maintenance.
