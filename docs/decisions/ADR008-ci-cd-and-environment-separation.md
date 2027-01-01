# ADR008 – Jenkins CI/CD and environment separation

**Status** | Accepted  
**Date recorded** | 2027-01-01

## Context

Candle Forge runs on a Linux VPS with scheduled market-data ingestion, a web API,
static frontend and PostgreSQL. Features and dependency updates need automated
validation and a safe staging path before production releases. Both environments
share one physical host, creating resource and configuration isolation needs.

## Decision

Use GitHub Actions for backend and frontend verification of pull requests and
pushes to `develop` and `main`. Jenkins builds and tests discovered branches and
pull requests, packages the CLI, and owns deployment through its multibranch
pipeline. Both pipelines reuse the PostgreSQL and deployment-test scripts with
disposable test databases. Production deployment credentials are bound only
within eligible Jenkins deployment steps.

Deploy `develop` to staging. Promote reviewed changes to `main` and use version
tags (`vMAJOR.MINOR.PATCH`) on main history to deploy production. Jenkins validates
tag ancestry and applies environment-specific Flyway migrations before web
deployment. Maintain separate API and market-data paths, databases, database
roles, market-data service accounts and environment files. Use environment-specific
systemd timers for synchronization, verification, repair and reporting.
Switch the active market-data CLI through a versioned release directory and symlink.

## Alternatives

- Deploy every branch directly into a shared environment. This reduces setup
  effort but risks unstable changes and configuration interference.
- Rely solely on manual publishing, migrations and service restarts. This is
  difficult to reproduce and validate consistently.
- Move the entire deployment to cloud-hosted CI or distinct infrastructure.
  This may provide stronger operational isolation but has additional cost and
  provisioning requirements for the current VPS workflow.

## Consequences

- Staging validates the integration of code, migrations and server configuration
  before version-tagged production releases.
- GitHub Actions can validate changes without deployment secrets. Jenkins remains
  responsible for the VPS and environment-specific credentials.
- Deployments and scheduled ingestion share VPS resources. Operator provisioning
  and verification remain necessary, including runtime versions, timer state and
  database backups.
- Web deployment uses in-place synchronization with controlled migration downtime.
  The market-data CLI uses versioned releases. A database migration rollback or
  old-release rebuild requires explicit operational handling.

## References

- [GitHub Actions CI](../github-actions.md)
- [Jenkins setup and deployments](../jenkins.md)
- [Jenkinsfile](../../Jenkinsfile)
- [Linux market data scheduling](../linux-market-data.md)
- [ADR002 – PostgreSQL and Flyway](ADR002-postgresql-and-flyway.md)
