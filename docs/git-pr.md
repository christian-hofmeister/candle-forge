# Pull Request Workflow

All changes are reviewed through GitHub pull requests. Follow the [branch and release workflow](git-flow.md) to choose the appropriate base and merge method.

## Prepare a pull request

1. Start from the appropriate updated base (`develop` for ordinary work, `main` for urgent production fixes).
2. Link the work to its GitHub issue when applicable. Keep the scope focused and update `docs/STATUS.md` and relevant documentation for development tasks.
3. Review the working tree and staged diff. Include only intended files, and keep credentials and generated build output out of source control.
4. Run relevant local verification and commit the changes with an English descriptive message.
5. Push your own branch explicitly, for example `git push -u origin feature/123-improve-historical-verification`. Check `git branch -vv` if the upstream is unexpected.
6. Open a PR into the intended base branch. Use a concise title and the [PR template](../.github/pull_request_template.md).

Describe the motivation, significant changes, tests performed, deployment or migration effects and any remaining limitations. Include screenshots for relevant UI changes. Use `Closes #123` when merging into the default branch (`develop`) completes the issue, or reference the issue without a closing keyword if it remains open. Production hotfixes also require a back-merge into `develop`.

## Checks and review

Wait for the GitHub Actions **Backend** and **Frontend** checks and applicable Jenkins builds to pass for the final PR revision. Review the diff, test results, dependency changes and operational impact. A solo maintainer can self-review under the current repository settings. Obtain an independent review when required by applicable repository rules or appropriate for high-impact changes.

The repository currently permits squash, merge and rebase merging. As of 2027-01-01, `develop` and `main` have no configured branch protection or rulesets enforcing these conventions. See the [CI guide](github-actions.md) for recommended protection and required-check settings.

Local backend verification from the repository root:

```powershell
dotnet restore CandleForge.slnx
dotnet build CandleForge.slnx --configuration Release --no-restore
dotnet test CandleForge.slnx --configuration Release --no-build --filter 'FullyQualifiedName!~CandleForge.Tests.PostgresTests'
```

For persistence, migration or deployment changes, run the relevant Linux scripts with their documented prerequisites:

```bash
bash ci/test-postgres.sh
bash ci/test-deploy-web.sh
```

For frontend or Node toolchain changes:

```powershell
npm --prefix src/CandleForge.Admin ci --no-audit --no-fund --engine-strict
npm --prefix src/CandleForge.Admin test
npm --prefix src/CandleForge.Admin run build
```

See the [CI guide](github-actions.md), [Jenkins guide](jenkins.md) and [admin development guide](admin-development.md) for further prerequisites. Report checks that could not be run locally and review the corresponding hosted results before merging.

## Merge and branch maintenance

Ordinary feature, documentation, development bugfix, chore and Dependabot PRs target `develop` and use squash merge. Release PRs from `develop` into `main`, production hotfixes into `main`, and back-merges from `main` into `develop` use merge commits to preserve ancestry. See the [release checklist](git-flow.md) for production tags and deployment verification.

If the base branch advances, fetch and inspect the new changes before updating the PR branch. Merge `origin/develop` into a shared development branch when needed, or rebase a private branch. If intentionally rewriting your own published branch, inspect its upstream and use `--force-with-lease` with the explicit branch name. Preserve shared branch history and Dependabot branches. For dependency-specific review and replacement PRs, see the [Dependabot workflow](git-dependabot.md).

After confirming a PR has been merged, return to its base branch, update it, and remove the completed local branch if desired:

```bash
git switch develop
git pull --ff-only origin develop
git branch -d feature/123-improve-historical-verification
git fetch --prune
```

Git may refuse `-d` after a squash merge because the original commits are absent from the base branch ancestry. Verify that the PR contains all intended changes and that the branch has no outstanding work before deliberately using `git branch -D`. The remote branch can be deleted through GitHub after the merged PR has been verified.

## After merging

Check the resulting branch build and staging deployment following an ordinary development merge. For releases and production fixes, complete the [release and production verification workflow](git-flow.md). Keep the issue and the [project status](STATUS.md) aligned with the actual verification results.
