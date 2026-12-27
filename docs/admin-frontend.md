# Planned admin frontend

Status: a local React/TypeScript stub and a separate ASP.NET Core API host are
implemented. The stub checks API connectivity; simulation and report screens are
planned. See [local development](admin-development.md) for setup and verification.

## Purpose and initial scope

Provide a browser interface for the simulation and reporting workflow currently
performed through console commands. The first version should allow an administrator to:

- Enter and validate simulation parameters.
- Start a simulation and inspect its status and failures.
- List saved runs and open an existing run.
- View report metrics, trades, and open positions.

The console remains available for scripts, Jenkins, and automated operations.
Import management can be added later; real-money trading remains outside this scope.

## Repository and architecture

Keep the admin frontend in the same repository and solution as the backend, with a
separate web host project. Extract reusable code from the executable into libraries
where needed when implementing the web host; do not restructure the application
in advance of that work.

Both hosts call the same Application use cases. Domain owns market concepts and
simulation rules; Application owns orchestration and external ports; Infrastructure
implements PostgreSQL and market-data access. Each host configures dependency
injection, logging, configuration, and its entry points. UI components must not
duplicate simulation rules or access the database directly.

The frontend uses React with TypeScript and calls an ASP.NET Core HTTP API. Keep both
in this repository with separate build tooling. API endpoints will call Application
use cases; the frontend consumes API contracts rather than C# persistence models.
OpenAPI-generated TypeScript contracts can be introduced when API contracts are defined.

## Shared types

The initial implemented [Application contracts](application-contracts.md) cover import
results, simulation configuration validation/version pinning, execution and reports.

Reuse Application request and result types where their meaning fits both hosts.
Introduce DTOs for presentation or API contracts when necessary, such as a simulation
summary for a run list. Keep persistence models internal to Infrastructure and avoid
exposing mutable domain state to the browser. Add a separate Contracts project only
when an actual API boundary justifies it.

## Execution and operations

Long-running simulations must continue independently of browser requests and
connections. Define background execution, concurrency limits, cancellation, and
restart handling during implementation, with persisted run status and visible errors.

Require authentication and authorization before exposing the admin interface beyond
a trusted local environment. Keep database credentials on the server. Jenkins should
build and test both hosts and their shared code; deployment automation can follow
as a separate task.
