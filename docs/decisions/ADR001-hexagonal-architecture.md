# ADR001 – Hexagonal architecture

**Status** | Accepted  
**Date recorded** | 2027-01-01

## Context

Candle Forge combines market-data ingestion, historical quality checks and
strategy simulation. HTTP provider protocols and PostgreSQL persistence evolve
independently of trading and market-data rules. The CLI and web API also have
different hosting and configuration concerns. The project needs testable
boundaries without the overhead of many small assemblies.

## Decision

Use lightweight hexagonal architecture within the existing .NET projects.

- Domain owns market and trading concepts and remains independent of hosting,
  Application and Infrastructure.
- Application orchestrates use cases and defines outbound ports for capabilities
  such as candle persistence, archive retrieval, verification and simulation.
- Infrastructure implements ports through Binance, Coinbase and PostgreSQL
  adapters. It may depend on Application and Domain.
- The CLI and ASP.NET Core API own their composition roots, configuration,
  logging and entry points. Dependencies are supplied through constructor
  injection and the built-in .NET service container.
- React uses the API through HTTP. Future business endpoints can reuse application
  use cases when that host boundary is introduced.

## Alternatives

- Put orchestration and database calls directly in entry points. This requires
  fewer types at first but couples business behavior to providers and hosting.
- Split every architectural layer into separate assemblies immediately. This
  enforces references at compile time but introduces project and dependency
  management overhead before the boundaries require it.

## Consequences

- Use cases can be tested through deterministic port implementations and clocks.
- Provider and persistence changes remain concentrated in adapters.
- Directory and namespace boundaries depend on review discipline within the CLI
  assembly. Separate projects can be introduced when a real boundary warrants one.
- Existing CLI, simulation and persistence contracts must remain compatible as
  source organization evolves.

## References

- [Architecture and source layout](../architecture.md)
- [Application contracts](../application-contracts.md)
- [CLI composition root](../../src/CandleForge/Program.cs)
- [API host](../api.md)
