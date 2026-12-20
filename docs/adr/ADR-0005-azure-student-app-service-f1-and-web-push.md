# ADR-0005: Azure App Service Free F1 (Linux) Hosting and Direct VAPID Web Push

- **Status:** Accepted
- **Date:** 2026-12-20
- **References:** FOSA 2e ch11 (Modular Monolith), ch19 (Choosing a Style, Cost Trade-offs)

## Context

The app runs on an **Azure for Students** subscription where Container Apps Environments are often constrained (e.g., 1 environment limit per subscription) and consume the \$100 annual credit. The app has exactly two users (up to 4 devices total), supports both live play and asynchronous play across hours/days, and requires push notifications («Ваш ход в Балде!») on Android Chrome and iOS Home Screen PWAs.

## Decision

1. Host the single .NET 10 Modular Monolith on **Azure App Service Free `F1` (Linux)** (`\$0.00/mo` compute, 10 free web apps allowed, native WebSockets enabled up to **5 concurrent connections**, 60 CPU minutes/day) with **Zip Deploy** — no Docker registry (ACR) cost required.
2. Persist all game state, house dictionary, Web Push subscriptions, and Data Protection keys in a single **Azure Storage Account (`Standard_LRS`, Blob Versioning)** accessed via **System-Assigned Managed Identity** (`Storage Blob Data Contributor`, zero storage keys in config) at `< \$0.05/mo`.
3. Use **in-process SignalR** by default (zero Azure SignalR Service cost). Keep `Azure:SignalR:ConnectionString` optionally supported via configuration if concurrent connections ever exceed F1's 5-WebSocket ceiling (Azure SignalR Free provides 20 connections / 20k msgs/day).
4. Send notifications via **direct VAPID Web Push** (`Lib.Net.Http.WebPush`), automatically pruning `404`/`410` expired endpoints. Do not provision Azure Notification Hubs.
5. Keep an optional multi-stage chiseled `Dockerfile` in the repository root for zero-friction portability to an existing Container Apps Environment if desired later.

## Rejected Alternatives

- **New Azure Container Apps Environment:** Risks hitting the student subscription's 1-environment limit and draws from the \$100 credit without benefit for a 2-user monolith.
- **Static Web Apps Free + Azure Functions + Serverless SignalR:** Eliminates F1's 5-WebSocket limit but forces distributed deployment, CORS/auth choreography, and harder local debugging for a single-quantum app (FOSA ch11/ch19).

## Consequences

- **Positive:** Effectively \$0.00–\$0.05/month on Azure for Students, preserves the Container Apps Environment slot, single-process BFF simplicity, and real Web Push on Android and iOS Home Screen PWAs.
- **Negative:** Idle App Service `F1` cold starts take ~3–5 seconds and WebSockets are capped at 5 concurrent connections (more than enough for 2 players). If both players simultaneously keep >2 tabs each open, a client falls back gracefully via SignalR reconnect/long polling and `visibilitychange` resync.

## Compliance

`infra/main.bicep` defines the `F1` Linux App Service Plan, `DOTNETCORE|10.0` Web App with Managed Identity, Storage Account with Blob Versioning, and RBAC assignment (no storage connection string or keys).
