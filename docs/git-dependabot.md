# Dependabot workflow

The repository uses [Dependabot version 2 configuration](../.github/dependabot.yml)
to maintain dependencies through reviewed pull requests. Routine version updates
target `develop`, which is currently also the repository's default branch.

## Update policy

Checks run weekly on Monday at 02:00 UTC, following the existing Poineer
dependency-maintenance schedule. GitHub may execute checks around the requested
time according to runner availability.

| Ecosystem | Directory scope | Open version PR limit | Minor/patch groups |
| --- | --- | ---: | --- |
| NuGet | All five solution project directories, including the test worker and benchmark tool | 5 | ASP.NET Core / Microsoft.Extensions, PostgreSQL and EF Core data storage, test tooling, code coverage |
| npm | `src/CandleForge.Admin` | 5 | React and its type declarations, frontend tooling |
| GitHub Actions | Repository root (`/.github/workflows` is discovered automatically) | 3 | Action updates |

Add new NuGet or npm project locations to the corresponding configuration when
the solution structure changes. Major version updates are eligible for separate
pull requests and require individual compatibility review. Dependencies outside
the configured groups, such as the explicitly pinned cryptography package,
are also proposed individually. The code coverage group is reserved for
Coverlet, Microsoft.CodeCoverage and ReportGenerator package references when
introduced. The .NET SDK, PostgreSQL image, Flyway CLI
and Node.js runtime pins remain deliberate infrastructure changes, reviewed through
the normal development workflow.

Keep `@types/node` on the same major version as the Node.js runtime declared in
`src/CandleForge.Admin/.nvmrc` and `package.json`. When upgrading to a new Node major,
update both together with the CI toolchain and developer prerequisites. The frontend
toolchain test checks this alignment.

## Security updates

Dependabot alerts and security updates are enabled for Candle Forge in the
repository settings. Security alerts identify reported vulnerabilities in the
dependency graph. Security update pull requests propose fixes when available and
target the repository's default branch, independently of the routine update
schedule and limits.

GitHub applies the configured `target-branch` and group rules to routine version
updates. Security update grouping is intentionally outside these rules. Keep
the repository's optional **Grouped security updates** setting disabled when
individual security pull requests are desired. See
[Dependabot options](https://docs.github.com/en/code-security/reference/supply-chain-security/dependabot-options-reference#target-branch)
and [security update configuration](https://docs.github.com/en/code-security/how-tos/secure-your-supply-chain/secure-your-dependencies/configure-security-updates).

To inspect these settings on GitHub, open **Settings → Advanced Security** and
check **Dependabot alerts** and **Dependabot security updates**. Review detected
vulnerabilities under the repository security tab.

Treat a security update as a prioritized change. Review the advisory, affected
version and proposed fix, including transitive dependencies. Preserve explicit
security-related dependency pins until the parent dependency no longer needs
them. For a production vulnerability, follow the normal reviewed release process
promptly. All relevant branches must receive the fix before the next release.

## Review and merge

1. Review the Dependabot PR description, release notes, dependency manifest and
   lockfile changes. Confirm the target branch and scope.
2. Examine major updates individually for breaking changes and .NET/Node runtime
   compatibility. Review any grouped update for interactions between packages.
3. Wait for the GitHub Actions `Backend` and `Frontend` checks and the applicable
   Jenkins checks to pass. Address failures before merging.
4. Merge approved routine dependency changes into `develop`, then verify staging.
5. Promote tested changes to `main` and publish a version tag through the regular
   release process when appropriate. For an urgent production fix, ensure it is
   also synchronized into `develop`.

Automated merging is not configured. Dependabot-created pull requests use the
existing [`CI` workflow](github-actions.md), which handles read-only GitHub
permissions and requires no deployment credentials. Jenkins retains deployment
responsibilities. See [Dependabot on GitHub Actions](https://docs.github.com/en/code-security/reference/supply-chain-security/dependabot-on-actions).

## Verify activation

After the configuration is merged into the repository's default branch, open
**Insights → Dependency graph → Dependabot** on GitHub. Confirm NuGet, npm and
GitHub Actions are listed and inspect their update-job logs. Use **Check for
updates** where available to initiate a check outside the weekly schedule.

When updates are available, verify the generated PRs target `develop` and that
both GitHub Actions jobs run. A successful check may produce no PRs when all
eligible dependencies are current. See [configuring version updates](https://docs.github.com/en/code-security/how-tos/secure-your-supply-chain/secure-your-dependencies/configure-version-updates).

## Direct merge or a maintainer branch

Routine Dependabot PRs can be merged directly after successful CI and compatibility review. Create a maintainer branch when source changes, regression tests, infrastructure updates or coordinated dependency upgrades are necessary. A local checkout for inspection or testing alone does not require a separate PR.

Start a coordinated upgrade from the latest `develop`. To reuse a Dependabot patch on a personal branch, fetch the remote and create the branch without tracking the bot's branch:

```bash
git fetch origin
git switch --no-track -c chore/upgrade-npgsql-to-11 origin/dependabot/nuget/src/CandleForge/develop/Npgsql-11.0.0
git branch -vv
```

After implementing and testing changes, publish the personal branch explicitly (`git push -u origin chore/upgrade-npgsql-to-11`) and open a PR targeting `develop` which references the original Dependabot PR. Close the original PR after confirming that the replacement has been merged and covers the intended dependency updates. For example, the Npgsql 11 upgrade required source compatibility changes, and the Node.js 26 upgrade coordinated runtime, types and CI changes.

## Troubleshooting updates

If Dependabot reports that it is rebasing a PR, wait for the update and inspect the update-job logs under **Insights → Dependency graph → Dependabot**. The `@dependabot rebase` PR comment requests a fresh rebase. Review the latest head and CI after it completes. If another Dependabot PR supersedes a stuck one, compare their package versions and changes before closing the redundant PR. Do not edit the bot branch casually, since maintainer commits can affect automatic rebasing.

Follow the [pull request guide](git-pr.md) for review and the [release guide](git-flow.md) for promoting dependency updates to production.
