# Candle Forge – Implementation Roadmap

Last reviewed: 2027-01-02. This is the current delivery order for open GitHub
issues. The [project roadmap](ROADMAP.md) defines the long-term product direction,
and [project status](STATUS.md) records implemented and verified functionality.
GitHub remains the authoritative source for issue state, acceptance criteria and
pull requests. Review the roadmap when priorities or dependencies change.

## Development phases and priorities

| Priority | Meaning |
| --- | --- |
| P1 | Current phase, reliability and operational foundations |
| P2 | Administrative platform and user interface |
| P3 | Market data and simulation correctness |
| P4 | Browser-based strategy research and reporting |

The order within each phase is the recommended delivery sequence. Independent
work can be scheduled separately when useful. Each phase should end with a
verified staging deployment and a reviewed production release when appropriate.
Release tags are selected once the relevant changes are merged and verified.

## Phase 1 – Data infrastructure (P1)

The objective is to scale beyond BTCUSDT while maintaining reliable ingestion, bounded
resource usage and safe deployments.

| Order | Issue | Delivery focus |
| ---: | --- | --- |
| 1 | [#63 – Centralize market data series management and scheduled maintenance](https://github.com/christian-hofmeister/candle-forge/issues/63) | EF Core registry, onboarding, four timers per environment, persisted outcomes and fair execution |
| 2 | [#48 – Automate Market Data Release Retention and Cleanup](https://github.com/christian-hofmeister/candle-forge/issues/48) | Bound deployment artifact retention on the VPS and preserve active releases and rollback candidates |
| 3 | [#82 – Clean Up Test Infrastructure Warnings and Logging](https://github.com/christian-hofmeister/candle-forge/issues/82) | Improve test isolation, Data Protection settings and diagnostic signal before larger API/worker work |

Issue #63 steps 1–4 and the step 5 unit/deployment tooling are locally verified.
The remaining work is the [staging cutover/rollback verification](linux-market-data.md#staging-acceptance-checklist),
production rollout and final ADR/documentation review. See the
[implementation plan](architecture/market-data-series-management-plan.md) and
[proposed ADR010](decisions/ADR010-hybrid-persistence-and-centralized-maintenance.md).
Its first rollout should validate at least two series on staging and adopt existing
production BTCUSDT without changing its checkpoints or reimporting history.
Issue #48 can also be completed earlier if deployment storage becomes a constraint.
Complete retention verification before expanding the production instrument set.

**Release checkpoint** – Stable registry and centralized maintenance, verified
migration, legacy timer rollback procedure and controlled deployment storage.
Include the staging-verified Node.js 26 and Npgsql 11 upgrades in the next suitable
production release if they have not already been promoted.

## Phase 2 – Admin platform (P2)

The objective is to provide an independent, modern administration experience for market data
operations, with durable jobs and live progress.

| Order | Issue | Delivery focus |
| ---: | --- | --- |
| 4 | [#41 – Introduce Tailwind CSS and clsx in CandleForge.Admin](https://github.com/christian-hofmeister/candle-forge/issues/41) | Styling baseline and migration of current authentication components |
| 5 | [#92 – Establish Candle Forge Design System and Custom Admin Dashboard Layout](https://github.com/christian-hofmeister/candle-forge/issues/92) | Custom layout, design tokens, dark/light themes, accessible reusable components and a proposed/accepted ADR |
| 6 | [#91 – Introduce Market Data Job Management API, Background Worker and Admin Dashboard](https://github.com/christian-hofmeister/candle-forge/issues/91) | Durable job queue, REST API, worker, SignalR progress, market data and job administration screens |

Issue #41 establishes the styling foundation for #92. Complete it independently
or incorporate its acceptance criteria into #92 through an explicitly linked PR.
Issue #91 depends on #63 and uses the dashboard layout from #92. Deliver #91 in
reviewable slices: job persistence and worker execution, API and authorization,
SignalR progress, then UI and deployment integration. Reuse existing Application
use cases and avoid duplicate scheduled execution during the transition.

**Release checkpoint** – An authenticated administrator can inspect and manage
registered series, start and monitor actual maintenance jobs, and see reliable
live progress and persisted outcomes. Verify worker recovery and the UI on staging.

## Phase 3 – Data quality and simulation foundation (P3)

The objective is to support meaningful simulations across actual market interruptions and
validated higher-timeframe historical data.

| Order | Issue | Delivery focus |
| ---: | --- | --- |
| 7 | [#56 – Support Trading Interruptions and Historical Data Gaps in Simulations](https://github.com/christian-hofmeister/candle-forge/issues/56) | Explicit interruption and gap policies, correct simulated execution semantics, reproducibility |
| 8 | [#59 – Implement Historical Candle Aggregation](https://github.com/christian-hofmeister/candle-forge/issues/59) | UTC-aligned decimal OHLCV aggregation, complete validated source intervals, incremental updates and provenance |

Plan #56 before #59 to establish consistent interpretations of documented
interruptions and unresolved gaps. Aggregation still requires its own decisions
for partially interrupted intervals. Both features operate on authoritative
provider-specific data and preserve existing persisted simulation snapshots.

**Release checkpoint** – Gap-aware simulation behavior and validated aggregation
are tested against representative complete, interrupted and unresolved source ranges.
Measure database growth before enabling broad persisted aggregation on the VPS.

## Phase 4 – Strategy research in the browser (P4)

The objective is to complete the first useful strategy research workflow in the React admin
application while preserving existing CLI capabilities.

| Order | Issue | Delivery focus |
| ---: | --- | --- |
| 9 | [#11 – List saved simulation runs in the admin frontend](https://github.com/christian-hofmeister/candle-forge/issues/11) | Protected paginated run list with accurate status and provenance |
| 10 | [#12 – Display saved simulation reports in the admin frontend](https://github.com/christian-hofmeister/candle-forge/issues/12) | Persisted reports, financial metrics and visualizations |
| 11 | [#14 – Run simulations in the background and expose execution status](https://github.com/christian-hofmeister/candle-forge/issues/14) | Extend the durable job and worker foundation from #91 to simulations |
| 12 | [#13 – Start simulations from the admin frontend](https://github.com/christian-hofmeister/candle-forge/issues/13) | Protected editable strategy configuration, submission, cancellation and status |

Read-only simulation listing and report work can move earlier once the design
foundation and relevant API query contracts are available. Background execution
and job submission reuse the job architecture from #91. #14 is a prerequisite
for #13. Keep simulated execution, decimal precision and run-owned snapshots
within the existing backend boundaries.

**Release checkpoint** – An authorized administrator can list and inspect saved
runs, configure and launch a simulation, follow its execution, and read its
persisted result. Validate end-to-end authorization, recovery and reproducibility.

## Deferred work and milestone alignment

The four phases above cover the currently planned GitHub issues. The numbered
long-term milestones are scope identifiers (see the [development roadmap](ROADMAP.md#12-development-roadmap));
phase numbers describe delivery order. The [deferred development backlog](ROADMAP.md#deferred-development-backlog-by-milestone)
owns requirements for later work packages. Schedule them explicitly when their
prerequisites are satisfied; the following mapping does not reserve issue numbers.

| Milestone | Work package | Dependencies / integration |
| --- | --- | --- |
| 9 | Validated candle aggregation | #56 before #59 (phase 3) |
| 10 | Exchange WebSocket / additional provider evaluation | #63 stable; REST remains recovery path |
| 11 | Indicators, execution realism, immutable execution ledger and EUR valuation | #56 and validated data; preserve current runs |
| 12 | Parallel simulations and analytical storage evaluation | Resource limits, stable data and simulation contracts; reuse #91/#14 job foundation where applicable |
| 13 | Portfolio comparisons, tax lots, reports, monthly archives, GoBD assessment and backup recovery | Milestone 11 ledger; existing reporting and scheduling/job foundations |
| 14 | Statistical research, feature foundations | Milestones 9, 11, 13; milestone 12 analytics if justified |
| 15 | Admin platform and report workflows | Phases 2 and 4; later reports/model UI use their respective backend contracts |
| 17 | Predictive modeling and lifecycle | Milestones 9, 11, 13, 14; milestone 12 where needed |

Milestone 16 (LLM integration) remains deferred under the long-term roadmap. Live
browser progress is already part of #91 and does not depend on exchange WebSockets.

## Issue dependencies

Solid arrows show required or planned technical prerequisites. Dashed arrows show
recommended sequencing or integration considerations. Standalone nodes can be
implemented independently. The phase tables above define the delivery order.

```mermaid
flowchart TB
    subgraph P1["Phase 1 · Data infrastructure"]
        I63["#63 Series registry and maintenance"]
        I48["#48 Release retention"]
        I82["#82 Test infrastructure"]
    end
    subgraph P2["Phase 2 · Admin platform"]
        I41["#41 Tailwind and clsx"]
        I92["#92 Custom design system"]
        I91["#91 Jobs, API, worker and SignalR"]
        I41 --> I92
        I92 --> I91
    end
    subgraph P3["Phase 3 · Data and simulation quality"]
        I56["#56 Trading interruptions and gaps"]
        I59["#59 Candle aggregation"]
        I56 -.-> I59
    end
    subgraph P4["Phase 4 · Browser strategy research"]
        I11["#11 Saved simulation list"]
        I12["#12 Simulation reports"]
        I14["#14 Background simulations"]
        I13["#13 Start simulations"]
        I11 --> I12
        I14 --> I13
    end
    I63 --> I91
    I82 -.-> I91
    I92 --> I11
    I91 --> I14
    I56 -.-> I13
    I59 -.-> I13
    classDef current fill:#dbeafe,stroke:#2563eb,color:#172554,stroke-width:2px
    class I63 current
```

## Epic and issue hygiene

- [#8 – Epic: Admin frontend for Candle Forge](https://github.com/christian-hofmeister/candle-forge/issues/8)
  remains the umbrella for administration and browser-based simulation workflows.
  Track its related deliverables through #41, #92, #91 and #11–#14.
- At the roadmap review, #53 was no longer open. The archive anomaly recovery
  implementation was deployed and verified in v0.2.2. Remaining unresolved gaps
  are retained as data-quality findings and are addressed by appropriate recovery
  or simulation gap policy work, including #56.

## GitHub Projects organization

Use the existing project board as the operational tracker. Suggested optional
fields are `Phase` (the four phases above) and `Priority` (P1–P4). Keep the
current issue status in GitHub and use this versioned roadmap for explaining
cross-issue dependencies and release checkpoints. Link pull requests to their
issues and update [STATUS.md](STATUS.md) after each verified implementation.

Review priority changes against the [long-term roadmap](ROADMAP.md),
[architecture decisions](decisions/README.md), available VPS capacity and
production verification results. Features beyond the currently agreed roadmap
phase remain future work until explicitly scheduled.
