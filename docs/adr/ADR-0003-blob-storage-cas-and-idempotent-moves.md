# ADR-0003: Azure Blob Storage Compare-and-Set Persistence and Idempotent Moves

- **Status:** Accepted
- **Date:** 2026-12-20
- **References:** DDIA 2e ch05 (Retries, Idempotence, Schema Evolution), ch08 (Preventing Lost Updates, Compare-and-Set), ch09 (Fencing Tokens)

## Context

For two players playing turn-based games, a provisioned relational database (e.g., Azure SQL) incurs unnecessary cost or pause/resume operational friction. Storing each game as a whole JSON document in Azure Blob Storage keeps monthly cost below \$0.05, but introduces the classic whole-document lost-update hazard if two writes overlap, and mobile networks frequently retry POST requests after a dropped response.

## Decision

1. Store each game as a single versioned JSON envelope (`SchemaVersion = 1`) at `games/game-{id}.json` in Azure Blob Storage (`Standard_LRS`, Blob Versioning enabled), accompanied by a compact summary index `games/index.json` so lobby loads are O(1).
2. Enforce **optimistic concurrency / compare-and-set** using `If-Match: <ETag>` on updates and `If-None-Match: *` on creates. HTTP `412 Precondition Failed` maps to a typed `ConcurrencyConflictException` — never a silent overwrite.
3. Fence stale mobile clients using a **monotonic `Game.Version`** integer checked against `ExpectedVersion` on every mutating command. On mismatch, return `409 Conflict` with the latest `GameSnapshotDto` so the phone resyncs immediately.
4. Make every mutating command **idempotent** via a client-generated `Guid CommandId` stored on the game aggregate (`LastProcessedCommandId`). Retrying the exact same logical move after a lost response returns `200 OK` without double-scoring.
5. Mirror exact ETag CAS semantics in local `FileSystem*` repositories (per-file `SemaphoreSlim` + revision tag check) so `dotnet run` and integration tests exercise the same concurrency contract without Azure or Docker.

## Consequences

- **Positive:** Negligible storage cost (< \$0.05/mo), built-in blob version history for recovery, strong single-blob linearizability, safe mobile retries, and zero database migrations.
- **Negative:** Complex ad-hoc analytics queries across games are not supported natively (acceptable for a 2-player household game); `index.json` requires a short bounded CAS retry loop (max 3 attempts) on game creation/completion.

## Compliance

- `tests/Balda.Domain.Tests` covers `CommandId` idempotency and monotonic `Version` increments.
- `tests/Balda.Application.Tests` and `tests/Balda.Server.Tests` cover `412` conflict propagation and stale `ExpectedVersion` → `409 Conflict` with latest snapshot.
