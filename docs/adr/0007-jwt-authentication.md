# 0007. JWT bearer authentication with Amazon Cognito as the token issuer

- Status: Accepted
- Date: 2026-12-23
- Updated 2026-12-23: hosting-specific references changed from Lambda to ECS Fargate (ADR 0008). The authentication decision itself is unchanged.
- Superseded in part by [0010](0010-demo-simplicity-front-end-first-and-local-deploy.md) (confirmed by the user): JWT is **kept** for the demo. The user-login client (authorization code + PKCE, managed login) is created **now** for the front end; the client-credentials client is **deferred** until scripts call the API; one user pool (one environment, ADR 0009); the protected `GET /health` readiness endpoint is removed, so `/health/live` (and CORS preflight) are the only unauthenticated requests.

## Context

The user requires JWT bearer tokens to access the API once it is deployed to AWS (ADR 0006; hosting now ECS Fargate per ADR 0008). Questions to settle: who issues tokens, how the API validates them, what a token must contain to be allowed to calculate, which endpoints stay anonymous, which login flows are supported, how local development and tests work without AWS, and whether validation also happens at the gateway.

Constraints: personal or small-team use; callers are likely scripts, spreadsheets or a future UI; the API is stateless and should hold no secrets; the same code must run locally, in tests, and in the deployed container on ECS Fargate (and on Lambda again, should hosting ever revert).

## Options considered

### Token issuer

| Option | Pros | Cons |
|---|---|---|
| **A. Amazon Cognito user pool (OAuth 2.0 / OIDC)** | Native to AWS and provisioned by the same CDK stack; supports client credentials (machine-to-machine) and authorization code with PKCE (users); publishes JWKS, so the API needs only public keys; free tier covers small user counts | Cognito quirks (access tokens carry `client_id` rather than `aud`; scope format `resource-server/scope`); machine-to-machine token requests are billed (small at this volume; cache tokens); vendor lock-in limited to configuration |
| B. Another external OIDC provider (Auth0, Entra ID, Okta, Keycloak) | Richer features; may already exist in the user's organisation | An extra vendor or a server to run; separate account and billing |
| C. The API mints its own JWTs (a `/token` endpoint with a signing key) | No external dependency | The API becomes an identity provider: password or client-secret storage, key rotation, revocation, brute-force protection. Wrong trade-off for a calculator; rejected |

### Where tokens are validated

| Option | Pros | Cons |
|---|---|---|
| **App only (ASP.NET Core `JwtBearer`)** | One place for rules; identical behaviour locally, in tests and in the container on ECS; scope policies live beside endpoints and are unit-tested | Unauthenticated requests still reach the Fargate task (bounded by HTTP API stage throttling, ADR 0006/0008) |
| API Gateway HTTP API JWT authorizer as well (defence in depth) | Rejects bad tokens before they reach the task | Issuer, audience and scope rules configured twice and can drift; per-route config needed for anonymous routes; behaviour not reproducible locally |
| API Gateway authorizer only | No auth code in the app | App trusts whatever reaches it; local runs and a future ECS host are unprotected; rejected |

## Decision

**Issuer: Option A, an Amazon Cognito user pool per environment** (dev and prod, ADR 0006), provisioned by CDK. The API never issues tokens.

- A **resource server** with identifier `bond-calc` defines the scope **`bond-calc/calculate`**. (Cognito custom scopes are always `<resource-server-id>/<scope>`, so this is the Cognito spelling of `bond-calc.calculate`.)
- **App clients:**
  - *Machine-to-machine* (scripts, spreadsheets, other services): confidential client, **client credentials** grant, allowed scope `bond-calc/calculate`. One app client per caller so access can be revoked individually. Client secrets are stored by the caller, never by the API.
  - *Interactive users* (a future UI, or a human using an HTTP tool): public client, **authorization code with PKCE** through Cognito managed login, scopes `openid bond-calc/calculate`. Self sign-up disabled; users are created by an administrator. Create this client only when a human-facing caller exists.
- Access token lifetime 60 minutes; callers cache and reuse tokens until shortly before expiry (this also keeps the billed machine-to-machine token requests low).

**Validation: in the app only**, with `Microsoft.AspNetCore.Authentication.JwtBearer`. API Gateway passes the `Authorization` header through unchanged.

| Check | Setting |
|---|---|
| Issuer | `Authority` = `https://cognito-idp.{region}.amazonaws.com/{userPoolId}`; `ValidIssuer` equal to it |
| Signature | Keys discovered from the issuer's `/.well-known/openid-configuration` and its JWKS, fetched once per task and cached in memory for the life of the process, refreshed automatically by the handler's configuration manager (periodically, default 12 h, and on an unknown `kid`, rate-limited to every 5 min by default), so new keys after rotation are picked up; `ValidAlgorithms = ["RS256"]`; `RequireHttpsMetadata = true`. The task reaches the Cognito endpoint over HTTPS through its public IP (no NAT, ADR 0008) |
| Lifetime | `ValidateLifetime = true`, `RequireExpirationTime = true`; `ClockSkew` = 1 minute (default is 5) |
| Token type | Only **access tokens**: require claim `token_use` = `access` (reject ID tokens) |
| Audience | Cognito access tokens have **no `aud` claim**; set `ValidateAudience = false` and instead require `client_id` to be in the configured allow-list (`Auth:AllowedClientIds`). This is the audience check, done the Cognito way; it must not be skipped |
| Claims mapping | `MapInboundClaims = false`, so claims keep their JWT names (`sub`, `scope`, `client_id`) |

The `token_use` and `client_id` checks run in a small `CognitoAccessTokenValidator` called from `JwtBearerEvents.OnTokenValidated` (fails the request with 401). If the issuer is later replaced by one that sets `aud`, switch to `ValidAudience` and drop the `client_id` check: a configuration change.

**Authorization: scope-based policies.**

- Policy `Calculate` requires an authenticated user whose space-separated `scope` claim contains `bond-calc/calculate` (a small requirement handler splits the claim).
- The **fallback policy** is `Calculate`, so every endpoint is protected unless explicitly marked otherwise. Reference-data GET endpoints use the same policy for now; a separate read scope can be added later if read-only callers appear.
- Room to grow: an admin scope (for example `bond-calc/admin`) for future management endpoints, defined only when such endpoints exist.

**Anonymous endpoints (explicit `AllowAnonymous`):**

- `GET /health/live`: liveness only, returns `200 Healthy` with no detail.
- Everything else requires a token, including `GET /health` (readiness with calendar-coverage detail) and the OpenAPI document. The OpenAPI document and any API explorer UI are anonymous in the `Development` environment only.

**Responses:**

- **401 Unauthorized** with `WWW-Authenticate: Bearer` (and `error="invalid_token"` when a token was present): token missing, malformed, bad signature, wrong issuer, expired, not an access token, or `client_id` not allowed.
- **403 Forbidden**: valid token without the required scope.
- Bodies are RFC 9457 ProblemDetails (`unauthorized`, `forbidden`), consistent with the other errors; they never echo the token or say which check failed beyond the standard `error` code. Failure details go to logs at Debug level, without the token.

**Local development and tests (no AWS needed):**

- **Automated tests** (`BondCalc.Api.Tests`, `WebApplicationFactory`): the test host replaces the authority with a test issuer and an in-memory RSA signing key, and a `TestTokens` helper mints Cognito-shaped access tokens (`iss`, `client_id`, `token_use`, `scope`, `exp`). The real `JwtBearer` validation and policies run, so tests cover: no token (401), expired (401), wrong issuer (401), ID token instead of access token (401), unknown `client_id` (401), missing scope (403), valid (200), and `/health/live` anonymous. Authentication is never switched off in tests.
- **Manual local runs:** `dotnet user-jwts create --scope bond-calc/calculate --claim token_use=access --claim client_id=local-dev`, which also writes a matching local issuer and signing key into the Development configuration; `local-dev` is in the Development allow-list. Alternatively, point Development at the dev Cognito pool.
- The production configuration contains only the Cognito authority and allowed client ids; the local issuer settings exist only in Development configuration and user secrets.

## Consequences

- The API holds no secrets and needs no outbound calls except fetching the JWKS (cached per task), so no Secrets Manager is needed; the only outbound path required is HTTPS from the task (ADR 0008 provides it via a public IP with an inbound-closed security group, no NAT gateway).
- Adding a caller means adding a Cognito app client (in CDK) and its id to `Auth:AllowedClientIds`; removing one revokes it at the next token expiry. Tokens are not individually revocable before expiry; with a 60-minute lifetime that is acceptable.
- Unauthenticated traffic still reaches the Fargate task and is rejected there; HTTP API stage throttling bounds the load, and the fixed-size task means it does not raise the compute bill. If that ever matters, adding the HTTP API JWT authorizer as a pre-filter is a CDK change, with the app remaining the source of truth.
- Cognito-specific behaviour is isolated in configuration and `CognitoAccessTokenValidator`; switching to another OIDC provider is a configuration change plus removing that class.
- `GET /health/live` must stay anonymous: the ECS container health check calls it from inside the task (ADR 0008).
- Callers must handle 401 by fetching a new token and retrying once.
- To verify against current AWS documentation when implementing: Cognito access-token claims (`token_use`, `client_id`, `scope`), managed login setup, and machine-to-machine pricing.
