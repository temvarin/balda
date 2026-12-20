# ADR-0002: Blazor WebAssembly BFF, Entra ID Allowlist, and Persistent Data Protection Keys

- **Status:** Accepted
- **Date:** 2026-12-20
- **References:** FOSA 2e ch21 (ADRs); OWASP BFF Pattern for SPAs

## Context

The app is restricted strictly to two players (Artem and his wife) authenticated via an existing Microsoft Entra ID tenant (member and/or B2B guest account). Browser-side SPAs handling OAuth/OIDC tokens directly widen the XSS attack surface and complicate refresh-token lifecycle on mobile Safari/Chrome PWAs. Furthermore, Azure App Service Free `F1` recycles idle worker processes; ephemeral in-memory ASP.NET Core Data Protection keys would silently invalidate login cookies after every cold start.

## Decision

1. Use the **Backend-for-Frontend (BFF)** pattern: `Balda.Server` hosts `Balda.Client` same-origin, handles OpenID Connect sign-in via `Microsoft.Identity.Web`, and issues an encrypted `HttpOnly`, `Secure`, `SameSite=Lax` authentication cookie with 14-day sliding expiration.
2. Enforce a **fail-closed 2-user allowlist policy** (`AllowedPlayersOnly`) checking the Entra `oid` claim (`http://schemas.microsoft.com/identity/claims/objectidentifier` or `oid`) against exactly two configured player IDs in `Balda:AllowedPlayers`. Any other valid Entra identity receives `403 Forbidden`.
3. Protect mutating `/api/*` endpoints with a custom header check (`X-Balda-Client: 1`) in addition to `SameSite=Lax` same-origin cookies.
4. Persist ASP.NET Core Data Protection keys to **Azure Blob Storage** (`dataprotection/keys.xml`) via `DefaultAzureCredential` in production so login cookies survive App Service idle recycles.
5. Provide a strictly gated **Development-only** cookie switcher (`Balda:AuthMode=Development`) that throws at startup if ever enabled outside `ASPNETCORE_ENVIRONMENT=Development`.

## Consequences

- **Positive:** Zero access/refresh tokens stored in `localStorage`, seamless mobile PWA sessions across idle recycles, trivial local 2-player testing without Entra ID, and strict fail-closed access control.
- **Negative:** Requires Entra ID App Registration redirect URI configuration per environment and Azure Blob access for key persistence.

## Compliance

`tests/Balda.Server.Tests` verifies:
- Unauthenticated `/api/lobby` returns `401`.
- Valid Entra identity outside the 2-user allowlist returns `403`.
- Mutating endpoints missing `X-Balda-Client: 1` are rejected.
