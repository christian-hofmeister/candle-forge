# AGENTS.md

## Project

Candle Forge is a .NET application for importing historical market data and evaluating simulated trading strategies.

The initial scope is a console application that imports and persists historical candle data. Strategy simulations, result analysis, and an admin web interface are future extensions. Implement the current task before adding future capabilities.

Use the .NET SDK and target framework configured in the repository. PostgreSQL is the intended database. Follow existing repository decisions and keep dependencies minimal.

## Language and Documentation

- Write code, identifiers, comments, documentation, log messages, and user-facing application text in English.
- Use descriptive domain terminology consistently.
- Explain intent, constraints, and non-obvious decisions in comments. Avoid comments that repeat the code.
- Keep README instructions accurate for setup, configuration, execution, and verification when affected by a change.
- Keep durable project decisions in repository documentation so later sessions can recover the context.

## Architecture

Use a lightweight hexagonal architecture with clear dependency direction.

- Domain contains market concepts, value objects, and strategy rules. Keep it independent of hosting, persistence, and provider SDKs.
- Application contains use cases, orchestration, and ports for external dependencies.
- Infrastructure implements persistence, market data clients, and other external integrations.
- The executable host handles configuration, dependency injection, logging, process lifetime, and application entry points.
- Future API or UI entry points call application use cases.

Application depends on Domain. Infrastructure implements Application ports and may depend on Domain. The host composes these components.

Start with the simplest useful project structure. Introduce separate projects and abstractions when they establish a real boundary.

## Clean Code

- Prefer readable, explicit code and small, cohesive methods.
- Apply SOLID principles where they improve the actual design.
- Use meaningful names and straightforward control flow.
- Reuse existing behavior and remove duplication when the underlying responsibility is genuinely shared.
- Avoid speculative abstractions, generic repository wrappers, and unnecessary service layers.
- Keep business rules out of entry points, HTTP clients, and persistence adapters.
- Enable nullable reference types and handle optional values deliberately.
- Follow existing formatting and naming conventions. Keep changes focused on the requested task.

## Inversion of Control and Dependency Injection

- Use constructor injection and the built-in Microsoft dependency injection container.
- Register dependencies in the host composition root. Keep registrations grouped by responsibility when useful.
- Introduce interfaces at external boundaries or where interchangeable behavior is needed.
- Avoid service locators, global mutable state, and direct container access inside business logic.
- Choose lifetimes deliberately. Keep scoped persistence dependencies within their scope, including in background jobs.
- Bind settings to typed options and validate required configuration at startup.
- Use TimeProvider when business behavior depends on the current time.

## Async, Errors, and Logging

- Use asynchronous APIs for I/O and pass CancellationToken through supported calls.
- Avoid blocking on tasks and unnecessary Task.Run calls for I/O.
- Preserve exception context and handle failures at the boundary that can recover or report them meaningfully.
- Retry transient failures with bounded delays and respect provider rate limits.
- Use structured logging with useful context such as provider, instrument, interval, time range, and run identifier.
- Keep credentials and connection strings in configuration outside source control. Exclude secrets from logs.

## Market Data and Persistence

- Use decimal for prices, quantities, fees, and monetary calculations.
- Use UTC instants consistently. Convert provider timestamps explicitly and preserve their precision.
- Define candle identity using provider or venue, instrument, interval, and opening timestamp.
- Document time-range boundaries and whether candles are complete or still forming.
- Make repeated imports idempotent and enforce uniqueness in the database.
- Keep writes and import checkpoints consistent so interrupted imports can resume without skipping data.
- Validate provider responses and handle pagination, missing intervals, duplicates, and out-of-order data explicitly.
- Distinguish missing data from valid zero values.
- Keep provider response models separate from domain concepts where their meanings differ.
- Use versioned database migrations and parameterized database access.

## Strategy Simulation and Evaluation

Apply these rules when simulation features are implemented.

- Keep strategy decisions separate from simulated order execution and persistence.
- Use only information available at the simulated decision time to avoid look-ahead bias.
- Make runs reproducible by retaining strategy version, configuration, data range, data provenance, and random seed when applicable.
- Persist decision timestamps, reasons, orders, fills, fees, and results with their run identity.
- Model execution assumptions explicitly, including fill timing, slippage, and order expiry when supported.
- Implement real-money trading only when explicitly requested as a separate feature.

## Verification

- Build the affected projects and run relevant existing tests after changes.
- Add focused tests for new business rules, data correctness, and specific regressions.
- Prioritize import idempotency, time boundaries, pagination, recovery, and simulation reproducibility where applicable.
- Keep unit tests deterministic and independent of live provider APIs.
- Use integration tests for behavior that depends on PostgreSQL or external adapter contracts when needed.
- Report what was verified and identify any checks that could not be run.
