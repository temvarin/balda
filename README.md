# Балда — Russian-Only Touch-First PWA

A Russian-only, mobile-first Progressive Web App for two players authenticated via Microsoft Entra ID, built with **.NET 10**, **Blazor WebAssembly (BFF)**, **SignalR**, **Azure Blob Storage CAS**, and **VAPID Web Push**.

Designed as a clean, cold-read-ready portfolio project applying principles from *Designing Data-Intensive Applications (2e)*, *Fundamentals of Software Architecture (2e)*, and *Clean Code (2e)*.

## Highlights

- **Warm Paper & Ink — Clean Track («Чистая трасса»):** Light & Dark themes (`light-dark()` + FOUC prevention), flat gap-only orthogonal bridge connectors with directional micro-chevrons (zero letter overlap, zero blur/glow), custom 32-key Russian **ЙЦУКЕН** touch keyboard (`Ё = Е`), drag-to-trace & tap-to-chain word selection, `5×5` and `7×7` boards.
- **50,851-word Russian Noun Dictionary:** Reproducibly built from [`Harrix/Russian-Nouns`](https://github.com/Harrix/Russian-Nouns) (MIT License) into a 192 KB embedded `ru-nouns.txt.gz` loaded once into a server-side `FrozenSet<string>`. Includes **Spouse Override («Предложить слово»)** and a shared persistent **«Наш словарь»**.
- **Strict 2-User Entra ID BFF Security:** Same-origin ASP.NET Core BFF cookie auth, fail-closed 2-user `oid` allowlist (`403` for everyone else), CSRF header guard (`X-Balda-Client: 1`), and Data Protection keys persisted to Azure Blob Storage so App Service idle recycles never log players out.
- **Concurrency & Idempotency:** Whole-game JSON blobs protected by `If-Match: <ETag>` compare-and-set, monotonic `Version` fencing (`409 Conflict` with latest snapshot), and client-generated `CommandId` deduplication for flaky mobile connections.
- **Azure for Students Cost Target:** Effectively **\$0.00–\$0.05/month** using **Azure App Service Free `F1` (Linux)** + **Azure Blob Storage (`Standard_LRS`)** with Managed Identity RBAC (does **not** consume a Container Apps Environment slot).

## Architecture

```mermaid
flowchart TD
    Client["Balda.Client (Blazor WASM PWA)"]
    Server["Balda.Server (ASP.NET Core BFF + SignalR + Entra ID)"]
    Infra["Balda.Infrastructure (Blob/FS CAS, FrozenSet Dictionary, Web Push)"]
    App["Balda.Application (Use Cases & Handlers)"]
    Domain["Balda.Domain (Pure Rules & State Machine)"]
    Contracts["Balda.Contracts (Wire DTOs & Hub Contract)"]

    Client --> Contracts
    Server --> Contracts
    Server --> App
    Server --> Infra
    Infra --> App
    Infra --> Domain
    App --> Domain
```

Dependency boundaries are enforced automatically by **NetArchTest** fitness functions in `tests/Balda.Architecture.Tests`. See [docs/adr/](docs/adr/) for all 5 ADRs and [docs/dictionary-provenance.md](docs/dictionary-provenance.md) for dictionary licensing and SHA-256 verification.

## Local Development (Zero Azure Required)

In `Development` mode, `Balda.Server` uses local JSON files (`App_Data/`) mirroring ETag CAS semantics and a strictly Development-only cookie switcher (`Артём` / `Жена`):

```bash
dotnet run --project src/Balda.Server
```

Open `http://localhost:5188` in two browser panes (or an incognito window) to play live 2-player Russian Balda with real SignalR sync.

## Running Tests

```bash
dotnet build Balda.slnx --configuration Release
dotnet test Balda.slnx --configuration Release
```

## Azure Deployment

See [infra/README.md](infra/README.md) for Entra ID setup, VAPID key generation, Bicep provisioning (`infra/main.bicep`), and Zip Deploy instructions. An optional multi-stage chiseled `Dockerfile` is included for Container Apps portability.
