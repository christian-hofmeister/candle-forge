# ADR002 – PostgreSQL and Flyway database migrations

**Status** | Accepted  
**Date recorded** | 2027-01-01

## Context

Historical candle ingestion requires durable storage, unique identities,
range queries, atomic checkpoints and auditable repairs. Simulations retain
their results and input snapshots. Staging and production need reproducible
schema upgrades with a controlled deployment process.

## Decision

Use PostgreSQL as the authoritative relational store, Npgsql for parameterized
SQL and binary COPY, and Flyway for versioned SQL migrations. Use PostgreSQL
`numeric` and .NET `decimal` for financial values and `timestamptz` for UTC
instants. Declare candle uniqueness with a database primary key.

Keep migrations in `database/migrations` and apply them in ascending version
order. Preserve already-deployed migrations and add new versioned files for schema
evolution. Jenkins validates and applies migrations to the selected environment
before deploying its application. Integration tests exercise fresh databases and
upgrades in disposable PostgreSQL instances. Application and migration
credentials are supplied externally.

## Alternatives

- SQLite or local files would simplify initial setup but complicate coordinated
  writes and queries from multiple processes and environments.
- An ORM with generated migrations would simplify routine entity operations but
  add an abstraction over the explicit COPY, conflict checks, advisory locks
  and transaction boundaries central to this workload.
- Recreating the schema during deployment would simplify migration bookkeeping
  while losing historical data and provenance.

## Consequences

- PostgreSQL transactions, constraints and indexes establish a shared foundation
  for ingestion, verification and simulations.
- SQL migrations and adapter queries require PostgreSQL-specific integration
  testing and operational maintenance.
- Schema changes require migration validation, backups where appropriate and
  coordination with the deployed binary. Credentials and data remain environment scoped.
- Storage and index growth must be measured before tuning the database.

## References

- [Database migrations](../../database/migrations/)
- [Flyway configuration](../../flyway.conf)
- [Local PostgreSQL Compose configuration](../../compose.yaml)
- [Bulk import persistence](../bulk-import-persistence.md)
- [Database audit timestamps](../database-audit-timestamps.md)
- [ADR003 – Market data identity](ADR003-provider-specific-market-data-identity.md)
