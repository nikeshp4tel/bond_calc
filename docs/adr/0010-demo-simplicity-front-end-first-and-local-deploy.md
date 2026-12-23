# 0010. Demo simplicity: nightly auto-off, front end as first caller, deploy from a workstation

- Status: Accepted. **Confirmed by the user** on 2026-12-23. Updated 2026-12-23: auto-off time changed by the user from 22:00 to 19:00 Europe/London; front end (React or Vue) deferred, API is the current focus.
- Date: 2026-12-23
- Supersedes in part:
  - [ADR 0006](0006-aws-deployment.md): CI deployment via OIDC (`cdk diff` on PRs, deploy on merge); SSM Parameter Store as a config source (CDK-set environment variables only for now); EMF metrics.
  - [ADR 0007](0007-jwt-authentication.md): the app-client plan (the user-login client is created **now**; the machine-to-machine client is **deferred**); per-environment pools (one pool, ADR 0009); the protected `GET /health` readiness endpoint (removed). The JWT decision itself **stands**.
  - [ADR 0008](0008-container-hosting-on-fargate.md): the container health check and `BondCalc.HealthProbe`; the shared ECR repository, CI push with commit-SHA tags and lifecycle policy (replaced by a CDK image asset); digest pinning of the base image; `BondCalc.Benchmarks` and the pre-production load test; the daily `CalendarCoverageDaysRemaining` metric.
  - [ADR 0009](0009-prototype-scope-and-operations.md): the "optional" nightly auto-off becomes **decided**; the CI pipeline outline is replaced by a local deploy; the open question on JWT is closed (JWT kept); HTTP API access logs deferred.

## Context

The user has answered the open questions from ADR 0009:

1. **Keep JWT** (ADR 0007 stands, including for the demo).
2. The app should **switch itself off every night**. Switching on stays manual.
3. The **first caller is a front-end app** the user will build. Scripts and other code will call the API later.
4. Deployment runs **from the user's own computer**. No CI pipeline for now.
5. Overriding principle: **"keep things simple for now: it is not an enterprise solution yet, but may be in future."**

Point 5 calls for a simplification pass over the whole design. The test applied to every item: is it needed for **correct results** or for an **agreed decision**? If not, defer it, but keep the seam so it can be added later without rework.

## Options considered

### Nightly auto-off

| Option | Extra code | Notes |
|---|---|---|
| **A. EventBridge Scheduler, universal target `ecs:UpdateService` (desiredCount 0), defined in CDK** | None (CDK only) | A cron schedule with a native IANA time zone (handles BST/GMT). Calls the ECS API directly. Effectively free at one call a day |
| B. Application Auto Scaling scheduled action (max capacity 0 at night) | None | Clamps capacity: switching on by hand next morning would need the clamp lifted as well. Fights manual on/off (rejected in 0009) |
| C. Scheduled Lambda function calling `UpdateService` | A function to write, package and patch | More moving parts than A for the same effect |

### CORS (needed because a browser app calls the API from another origin)

| Option | Pros | Cons |
|---|---|---|
| **A. ASP.NET Core CORS middleware in the app** | Behaves the same locally (container or `dotnet run`), in tests and in AWS; covered by `WebApplicationFactory` tests; follows the ADR 0007 principle "rules live in the app" | Responses produced by API Gateway itself (503 while switched off, 429 throttled) carry no CORS headers, so the browser reports a network/CORS error rather than the status |
| B. HTTP API built-in CORS configuration | One CDK property; API Gateway answers preflight and adds headers even to its own 503/429 | Not present when running locally, so local front-end development against a local API needs a second mechanism; config lives away from the code it protects |

### Container CPU architecture when building on the user's machine

| Option | Pros | Cons |
|---|---|---|
| **A. arm64 (Graviton), cross-published** | About 20 % cheaper Fargate; native on Apple Silicon; on an x86 machine **no QEMU is needed** because the SDK stage runs on the build platform (`FROM --platform=$BUILDPLATFORM`, `dotnet publish -r linux-arm64`) and the runtime stage has no `RUN` steps (it only copies files) | Requires Docker with buildx (default in Docker Desktop and current Docker Engine); the "no `RUN` in the runtime stage" rule must be kept |
| B. x86_64 (amd64) | Native on x86 machines, no cross-build concepts at all | Slightly dearer; emulation needed instead if the machine is Apple Silicon |

The cost difference is cents for a demo that is mostly off; the deciding factor is that A needs no emulation on either kind of machine.

## Decision

### 1. JWT stays

ADR 0007 validation rules, scope `bond-calc/calculate` and the fallback policy are unchanged. `GET /health/live` remains the only anonymous endpoint (plus the CORS preflight, below).

### 2. Nightly auto-off: EventBridge Scheduler (Option A), no application code

- **Schedule:** `cron(0 19 * * ? *)` in time zone **`Europe/London`** (19:00 UK time all year), flexible time window off.
- **Target:** universal target `arn:aws:scheduler:::aws-sdk:ecs:updateService` with input
  `{"Cluster": "bond-calc-demo", "Service": "bond-calc-api", "DesiredCount": 0}`.
- **Role:** a scheduler execution role trusted by `scheduler.amazonaws.com`, allowed `ecs:UpdateService` on that one service ARN.
- **Configurable** through CDK context in `cdk.json`: `autoOffCron` (default `cron(0 19 * * ? *)`; empty string disables the schedule) and `autoOffTimeZone` (default `Europe/London`).
- Defined in the `BondCalc-Demo` stack with the CDK Scheduler L2 constructs (`Schedule` plus a `Universal` target) or the L1 `CfnSchedule`; either is a few lines. Verify the construct names in the CDK version used.
- It only ever switches **off**, so it never conflicts with manual use. Switching on stays manual (`aws ecs update-service ... --desired-count 1`). A `cdk deploy` late in the evening switches the service on (the `apiRunning` flag, ADR 0009) and it is switched off again at the next 19:00.

### 3. Front end as the first caller

**Cognito: one user-login client now, machine client later.**

- Create **one public app client** (no secret) for the front end: **authorization code grant with PKCE**, scopes `openid bond-calc/calculate`, through Cognito **managed login** (the hosted sign-in pages) on a Cognito prefix domain (`https://<prefix>.auth.eu-west-2.amazoncognito.com`; the prefix comes from CDK context `cognitoDomainPrefix`).
- **Callback and sign-out URLs** are derived from the same configured front-end origins as CORS (`{origin}/`); the path can change when the front end is designed. Cognito accepts `http://` only for `localhost`.
- Self sign-up stays **disabled**; demo users are created by the operator (`aws cognito-idp admin-create-user`).
- The new client's id goes into `Auth:AllowedClientIds` (set by CDK).
- The front end must send the **access token**, not the ID token, as the bearer token: the API rejects ID tokens (`token_use` check, ADR 0007).
- **Deferred until scripts arrive:** the confidential **client-credentials** client (one per caller, ADR 0007). Adding it later is a CDK change plus one id in the allow-list; no API code changes.
- Verify when implementing: which Cognito feature plan managed login needs, and that the free tier covers demo use.

**CORS: in the ASP.NET Core app (Option A).**

- One default CORS policy, registered with `AddCors` and applied with `app.UseCors()` **before** authentication and authorization, so preflight `OPTIONS` requests (which never carry a token) are answered without auth, and 401/403 responses still carry CORS headers so the front end can read them.
- Allowed origins from configuration `Cors:AllowedOrigins` (an array). CDK sets it from context `frontEndOrigins`, default `["http://localhost:5173"]` (a typical local dev-server origin; change to match the front-end tooling), plus the deployed front end's origin when it exists. No wildcard.
- Methods `GET, POST`; headers `Authorization, Content-Type`; **no credentials** (bearer tokens, not cookies); preflight max age 10 minutes.
- Tests: preflight from an allowed origin returns 204 with the CORS headers and no token; a disallowed origin gets no CORS headers.
- Known behaviour: while the demo is **switched off** (or throttled), API Gateway's own 503/429 have no CORS headers, so the browser shows a network/CORS error. The front end should treat a failed `fetch` as "API unavailable, it may be switched off". If that becomes annoying, add HTTP API CORS as well (Option B) later.

**Front-end hosting is out of scope for this decision** (open question). The contract for the front end is the **OpenAPI document**: generate it at build time (`Microsoft.Extensions.ApiDescription.Server`) and commit it with the API so the front-end project can read it or generate a typed client from it.

### 4. Deploy from the user's own computer

- **Prerequisites:** .NET 10 SDK, Node.js LTS with the AWS CDK CLI, Docker with buildx, AWS CLI v2 with a named profile (an IAM Identity Center/SSO profile is preferred; an access key is acceptable for the demo).
- **Image build: a CDK Docker image asset.** The stack uses `ContainerImage.FromAsset` with the repository root as build context, `src/BondCalc.Api/Dockerfile`, and platform `linux/arm64`. `cdk deploy` builds the image locally and pushes it to the CDK bootstrap asset repository. This **replaces** the separate ECR stack, commit-SHA tags and lifecycle policy. `.dockerignore` must exclude `infra/cdk.out`, `bin`, `obj`, `.git` and `tests`.
- **Architecture: arm64 (Option A)**, cross-published so no QEMU emulation is needed on an x86 machine. If the user's Docker setup cannot build arm64, switch to x86_64 by changing the task's runtime platform and the publish RID (`linux-x64`); nothing else changes.
- **One-time:** `cdk bootstrap aws://<account-id>/eu-west-2 --profile <profile>`.
- **Each deploy:** `dotnet test`, then `cdk deploy BondCalc-Demo --profile <profile>` (add `-c apiRunning=false` to leave it off). An optional `scripts/deploy.sh` that runs the tests before `cdk deploy` gives a test gate without CI.
- **Smoke check after a deploy** (manual, a few commands): `GET /health/live` returns 200; sign in through the front end or a token tool and run one golden calculation.
- **No CI pipeline for now.** Optional later: a CI job that runs `dotnet test` and builds the Dockerfile on each push, with no AWS access.

### 5. Simplification pass

**Kept (correctness and agreed decisions):** `BondCalc.Core` / `ReferenceData` / `Api` split; `decimal` policy and `DecimalMath` (0003); market profiles and calendars as data (0005); unit, property, golden, edge-case, reference-data, API and auth tests; banned-symbols analyzer (no clock or I/O in the core); settlement defaulting with `TimeProvider` (0004); fail-fast time-zone startup check; JWT/Cognito (0007); Fargate arm64 behind the HTTP API via VPC link and Cloud Map (0008); one `BondCalc-Demo` stack in eu-west-2, manual on, nightly auto-off (0009 and above); HTTP API throttling; non-root chiselled-extra image; rolling deploy with circuit-breaker rollback; app logs to CloudWatch with 7-day retention.

**Simplified now:**

| Item | Before | Now |
|---|---|---|
| Container health check | Native-AOT `BondCalc.HealthProbe` in the image | **None.** ECS replaces the task if the process exits; the startup checks make a bad image exit, so the circuit breaker still rolls back. Accepted risk: a hung but running process is not replaced automatically (switch off and on). Brief 503s while a new task starts during a deploy |
| Health endpoints | `/health/live` (anonymous) plus protected `/health` readiness | `/health/live` only. Calendar coverage is visible via `GET /api/bond-calculation-service/calendars/{id}` and enforced by the 422 `calendar-coverage-exceeded` error (0005) |
| Image registry | Shared ECR stack, CI push, SHA tags, lifecycle policy | CDK image asset built by `cdk deploy` |
| Base image | Pinned by digest | Pinned by tag (`10.0-noble-chiseled-extra`, verify it exists) |
| Configuration | Env vars and SSM Parameter Store | Env vars set by CDK only |
| Metrics | EMF metrics, daily coverage metric `BackgroundService` | Structured logs only |
| Deployment | CI with OIDC, image checks, automated smoke test | Local `cdk deploy`, manual smoke check |
| Performance | `BondCalc.Benchmarks` plus a load test before the first demo | Neither. Step up from 0.25 vCPU / 0.5 GB only if calculations feel slow |

### Deferred until enterprise use

One list so nothing is lost; each item is additive and fits an existing seam.

| Area | Deferred item | Seam that keeps it cheap |
|---|---|---|
| Callers | Client-credentials app client per script/service | Cognito app client in CDK plus `Auth:AllowedClientIds` |
| Delivery | CI pipeline (tests, image build, OIDC deploy role, `cdk diff` on PRs); dedicated ECR repository with immutable SHA tags and lifecycle; automated smoke test | Image and stack already self-contained; swap the CDK asset for an ECR image reference |
| Environments | `dev` / `prod` (separate account for prod) | Stack class is already parameterised; instantiate it again |
| Operations | Container health check (probe binary, or ALB health checks); 2 tasks across AZs; CloudWatch alarms to SNS; EMF metrics including calendar coverage; Container Insights; HTTP API access logs; protected readiness endpoint | `ApiCompute` construct; ALB upgrade path (0008) |
| Patching | Digest pinning, dependency bot, scheduled rebuilds (rebuild before a demo if the image is over a month old) | Dockerfile and `global.json` |
| Config | SSM Parameter Store | Options classes read from configuration; source is a deploy concern |
| Performance | `BondCalc.Benchmarks`, load test, a `double` pricer for batch work | `IBondPricer` |
| Security | Everything in ADR 0009's deferred-hardening list (Inspector, private subnets/NAT or endpoints, least-privilege review, WAF, HTTP API JWT authorizer pre-filter, custom domain, CloudTrail/GuardDuty/Security Hub) | Unchanged |
| Front door | HTTP API CORS for gateway-generated errors; custom domain | CDK properties on the HTTP API |
| Product | UST 32nds price notation; spreads and curves; callables/OAS | DTO mapping; `ICurveProvider`; `IBondPricer` |

## Consequences

- Fewer projects (no `BondCalc.HealthProbe`, no `BondCalc.Benchmarks`) and fewer AWS resources (no ECR stack, no SSM parameters, no access-log group).
- A forgotten demo costs at most one evening: the service is off by 19:00 UK time every night.
- The front end can be built against the committed OpenAPI document and a localhost origin before its hosting is decided; adding the deployed origin is a `cdk.json` change and a deploy.
- Deploys depend on the user's machine (tools installed, Docker running, AWS profile valid) and on the user running tests first; there is no independent record of what was deployed beyond CloudFormation history.
- Without a container health check, a hung process stays in service until switched off and on again; acceptable for a demo.
- Growing into an enterprise solution means working through the deferred table; none of it requires changing the core, the API contract or the authentication model.
