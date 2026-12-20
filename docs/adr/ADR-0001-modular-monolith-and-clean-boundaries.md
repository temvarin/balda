# ADR-0001: Modular Monolith and Clean Architecture Boundaries

- **Status:** Accepted
- **Date:** 2026-12-20
- **References:** FOSA 2e ch06 (Fitness Functions), ch07 (Quanta), ch11 (Modular Monolith), ch19 (Choosing a Style); Clean Code 2e ch20 (CCP, CRP, SDP, SAP), ch27 (The Dependency Rule)

## Context

Балда is a Russian-only word game for two authenticated users built and maintained by a single developer on an Azure for Students budget. All features share one set of operational characteristics (availability, latency, security boundary, release cadence) and mutate game state inside a single strongly consistent aggregate boundary.

## Decision

1. Deploy a **single ASP.NET Core (.NET 10) Modular Monolith** hosting the Blazor WebAssembly PWA, REST BFF API, and SignalR hub in one process (one architectural quantum).
2. Enforce strict layered Clean Architecture boundaries:
   - `Balda.Domain`: pure, immutable game rules, value objects, aggregate root, and ports. Zero external NuGet dependencies.
   - `Balda.Application`: CQS command/query handlers depending only on `Balda.Domain` and logging abstractions.
   - `Balda.Contracts`: thin wire DTOs and typed SignalR client contract (`IGameClient`), shared by `Balda.Server` and `Balda.Client` with zero domain or Azure SDK dependencies (Common Reuse Principle).
   - `Balda.Infrastructure`: dictionary loader, Azure Blob Storage CAS repositories, local filesystem repositories, and VAPID Web Push adapter.
   - `Balda.Server`: composition root, Entra ID BFF authentication, authorization policy, SignalR hub, Minimal APIs, and OpenTelemetry.
   - `Balda.Client`: touch-first Russian-only Blazor WebAssembly PWA.

## Consequences

- **Positive:** Simple local debugging (`dotnet run` with zero Docker/Azure), zero inter-service network failure modes, clear cold-read navigation, and clean seams if a future component (e.g., managed SignalR backplane or push worker) ever warrants separation.
- **Negative:** UI and backend share one deployment unit; any server update redeploys the host process.

## Compliance

Automated **NetArchTest** fitness functions in `tests/Balda.Architecture.Tests` assert on every CI/test run that:
- `Balda.Domain` does not depend on `Application`, `Infrastructure`, `Server`, `Client`, `Contracts`, or `Azure.*`.
- `Balda.Application` does not depend on `Infrastructure`, `Server`, `Client`, or `Azure.*`.
- `Balda.Contracts` does not depend on `Domain`, `Application`, `Infrastructure`, or `Server`.
