# 0008. Container hosting on ECS Fargate behind the HTTP API (VPC link + Cloud Map)

- Status: Accepted. **Confirmed by the user** on 2026-12-23. **Superseded in part by [0009](0009-prototype-scope-and-operations.md)** (operations for the prototype)
- Date: 2026-12-23
- Also superseded in part by [0010](0010-demo-simplicity-front-end-first-and-local-deploy.md): no container health check or `BondCalc.HealthProbe`; image built by `cdk deploy` as a CDK asset (no shared ECR stack, SHA tags, lifecycle policy or CI push); base image pinned by tag, not digest; no `BondCalc.Benchmarks` or load test; no `CalendarCoverageDaysRemaining` metric. Fargate arm64, VPC link + Cloud Map, no ALB/NAT, chiselled-extra image and rolling deploys with circuit breaker stay.

> **Superseded by ADR 0009 (prototype scope, confirmed by the user):** the per-environment desired counts and the always-on assumption (now one `BondCalc-Demo` environment, switched on/off manually by setting desired count 1/0, with a CDK `apiRunning` context flag); the dev scheduled-scaling option; the "ECS running task count < 1" alarm and the other prod alarms (none for the demo); log retention (now 7 days); the automated weekly-build/dependency-bot patching cadence (deferred; rebuild before a demo if the image is over about a month old). Inspector enhanced scanning is decided against (basic scan on push only). Everything else below (Fargate arm64, VPC link + Cloud Map, no ALB/NAT, chiselled-extra image, health probe, rolling deploys with circuit breaker, ECR settings) stays in force. The text below is kept unchanged as the historical record.
- Supersedes: the **hosting (compute) decision** of [ADR 0006](0006-aws-deployment.md) (Lambda). All other 0006 decisions stay in force: CDK in C#, separate `dev`/`prod` stacks, SSM Parameter Store for configuration, CloudWatch for logs/metrics/alarms, calendars embedded in the deployable, HTTP API as the front door.

## Context

ADR 0006 chose Lambda because usage is **occasional calculations with long quiet gaps** (still true). The user has since decided that the API must be hosted as a **.NET container** and has confirmed this choice, **accepting the higher idle cost** of an always-on task compared with Lambda's near-zero idle cost. Reasons that make this reasonable even at low volume: no cold starts, a plain long-running ASP.NET Core process (no Lambda adapter), a portable artefact (an OCI image) that runs the same locally, in CI and in AWS, and no Lambda-specific limits or behaviour to design around.

The workload is unchanged: a small stateless .NET 10 minimal API, CPU-bound decimal math (ADR 0003) completing in milliseconds, reference data embedded (ADR 0005), JWT validation in the app (ADR 0007), "today" computed in `America/New_York` via `TimeProvider` (ADR 0004).

Prices below are approximate AWS list prices (us-east-1, late 2026) from general knowledge, **not verified live**. Check the AWS Pricing Calculator before relying on them.

## Options considered

The options are the two container rows already evaluated in ADR 0006.

| Option | Approx. monthly cost (1 task, 24x7) | Pros | Cons |
|---|---|---|---|
| **B. Fargate task behind the existing API Gateway HTTP API, via a VPC link to Cloud Map service discovery; no ALB** | About USD 11-15 | Cheapest always-on container setup; keeps the HTTP API front door already designed (throttling, access logs, custom domain, default TLS endpoint); no load balancer to pay for | More moving parts than an ALB (VPC link, Cloud Map SRV records, ECS-managed health); no load-balancer health checks; 30 s HTTP API integration timeout still applies; less common, so fewer examples |
| C. Fargate task behind an Application Load Balancer (HTTP API -> VPC link -> ALB listener, or ALB directly / ECS Express Mode) | About USD 30-40 | The standard, best-documented setup; ALB health checks and connection draining; no 30 s limit if the ALB is used directly | Roughly 2-3x the cost, mostly an idle ALB at this usage |

Not reconsidered: Lambda (superseded by the user's decision), App Runner (closed to new customers), EKS (far beyond the need), a public task with no front door (unstable IP, TLS in the app; rejected in 0006).

## Decision

**Option B: one ECS Fargate service behind the existing API Gateway HTTP API, reached through an HTTP API VPC link and AWS Cloud Map service discovery. No ALB, no NAT gateway.**

```
Client -> API Gateway HTTP API (JWT passed through, throttling, access logs)
       -> VPC link (own security group)
       -> Cloud Map service (SRV record: task IP + port 8080)
       -> Fargate task (arm64, .NET 10 ASP.NET Core on Kestrel)
```

### Compute and runtime

- **ECS Fargate, `ARM64` (Graviton)**, Linux, platform version `LATEST`.
- **Plain Kestrel.** The `AddAWSLambdaHosting(...)` call and the `Amazon.Lambda.AspNetCoreServer.Hosting` package are **removed** from the design. `Program.cs` is a standard ASP.NET Core host listening on port **8080** (the .NET container default, `ASPNETCORE_HTTP_PORTS=8080`), HTTP only: TLS terminates at API Gateway and the VPC link hop stays inside AWS.
- **Task size: start at 0.25 vCPU / 0.5 GB.** Decimal math is CPU-bound, so **measure** before production: run the `BondCalc.Benchmarks` suite and a short load test (for example 20 requests/s, the HTTP API throttle) against the dev task and watch CPU, memory and p95 latency. Step up to 0.5 vCPU / 1 GB if p95 latency or CPU is unsatisfactory. Set `DOTNET_GCHeapHardLimitPercent` only if memory pressure appears; the default container-aware GC is fine to start.

### Network (no NAT gateway)

- A dedicated VPC created by CDK with **public subnets only in two AZs, zero NAT gateways**.
- The task runs in a public subnet with **`assignPublicIp = true`**, solely so it can reach ECR, CloudWatch Logs, SSM and the Cognito JWKS endpoint without a NAT gateway (about USD 32/month plus data) or VPC interface endpoints (about USD 7/month each per AZ).
- **Task security group: inbound only TCP 8080 from the VPC link's security group**; no other inbound rule, so the public IP accepts nothing from the internet. Outbound: HTTPS (443) to anywhere.
- The public IPv4 address is billed (about USD 3.65/month) and is included in the estimate.
- The VPC link (HTTP API "VPC link v2") is attached to the same public subnets with its own security group (egress to the task security group on 8080). HTTP API VPC links carry no separate hourly charge (verify).

### Service discovery and integration

- ECS service registers tasks in a **Cloud Map** private DNS namespace (for example `bondcalc.internal`) with **SRV records** (the HTTP API Cloud Map integration needs the port, which SRV supplies).
- HTTP API **private integration** of type Cloud Map service, through the VPC link; route `ANY /{proxy+}` plus `/` (stage `$default`), `Authorization` header passed through unchanged (ADR 0007).
- Integration timeout is capped at **30 s** by HTTP API; requests complete in milliseconds, so this is not a constraint today (see upgrade path).

### Scaling and cost

- **dev: desired count 1. prod: desired count 1, minimum 1** (maximum 2 so rolling deploys can start a new task first; CPU target tracking is not configured until traffic justifies it).
- **Scale-to-zero is not supported** by a plain Fargate service: ECS will not start a task in response to an incoming request, so with 0 tasks the API returns 503 until something scales it back up. Production therefore always runs one task (this is the idle cost the user accepted).
- **Dev cost option:** Application Auto Scaling **scheduled actions** that set dev min/max capacity to 0 outside working hours (for example 20:00-07:00 local and weekends) and back to 1 in the morning. Cuts dev compute cost by roughly 60-70%; the API is simply unavailable in dev during those hours. Optional, decide when the dev bill matters.
- **Estimate, prod (approximate, unverified):** Fargate arm64 0.25 vCPU / 0.5 GB about USD 7, public IPv4 about USD 3.65, Cloud Map, ECR storage, CloudWatch logs, HTTP API requests together about USD 1-4: **about USD 11-15/month**. Dev is about the same, or less with scheduled scaling.
- Cost guard rails from 0006 that remain: HTTP API stage throttling (for example 20 requests/s, burst 50). Lambda reserved concurrency no longer applies; the task size and max task count bound the compute cost instead.

### Container image and build

- **Base image: `mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled-extra`** (multi-arch, use the arm64 manifest), pinned **by digest**.
  - Chiselled (distroless-style): no shell, no package manager, runs as the **non-root `app` user** (UID 1654) by default; keep it that way (`USER $APP_UID` stated explicitly in the Dockerfile).
  - The **`-extra` variant is required**: plain chiselled images omit **ICU and tzdata**, and the API needs IANA time-zone data to resolve `America/New_York` (ADR 0004). Do not enable `InvariantGlobalization` as a workaround; it does not supply time-zone data.
  - **Verify the exact tag exists** in the MCR tag list before pinning (the `-extra` variant is documented for chiselled images; confirm the 10.0 noble tag, or the `resolute` equivalent if moving to Ubuntu 26.04).
- **Keep the fail-fast startup check** (from 0006): at startup resolve `TimeZoneInfo.FindSystemTimeZoneById` for every market profile's `TimeZoneId` and exit non-zero if any is missing. The ECS deployment circuit breaker then rolls back a bad image automatically.
- **Multi-stage Dockerfile** for `BondCalc.Api`:
  1. `sdk:10.0` build stage running on the **build platform** (`FROM --platform=$BUILDPLATFORM`), `dotnet restore` then `dotnet publish -c Release -r linux-arm64 --self-contained false`. Cross-publishing for arm64 avoids slow QEMU emulation on x64 CI runners (or use an arm64 runner).
  2. Runtime stage from the chiselled-extra image, copy the publish output, `EXPOSE 8080`, `ENTRYPOINT ["dotnet", "BondCalc.Api.dll"]`.
  - **ReadyToRun is optional**: a long-running task starts rarely (deploys, task replacement), so startup time matters far less than on Lambda. Enable it only if first-request latency after a deploy is a problem.
  - Add a `.dockerignore` (bin, obj, tests, tools, .git).
- **CI builds and pushes the image** (it is now the deployable, not a smoke test): build, run it locally in CI and check `/health/live` returns 200, then push to ECR tagged with the **git commit SHA**. CDK deploys the task definition referencing that tag (or digest).

### Health checks (no ALB)

- **Container health check** in the task definition against `GET /health/live` (anonymous, ADR 0007), for example interval 30 s, timeout 5 s, retries 3, start period 30 s. ECS replaces unhealthy tasks and reports task health to **Cloud Map** (ECS-managed custom health), so API Gateway only discovers healthy instances.
- Chiselled images have **no shell, curl or wget**, so the health-check command must be a binary in the image. Recommended: a tiny probe executable (for example a small native-AOT `healthprobe` console app built in the same Dockerfile and copied to `/app/healthprobe`) invoked as `["CMD", "/app/healthprobe", "http://localhost:8080/health/live"]`. Avoid a check that starts a second .NET runtime every 30 s on a 0.5 GB task. Implementation detail, but it must be settled before the first deploy.
- `GET /health` (readiness with calendar-coverage detail) stays protected and is used by the post-deploy smoke test.

### Deployments

- ECS **rolling update** with `minimumHealthyPercent = 100`, `maximumPercent = 200`: the new task starts and becomes healthy before the old one stops (no downtime for a single-task service).
- **Deployment circuit breaker enabled with rollback**: a task that fails to start or fails its health check (for example the time-zone startup check) rolls the service back to the last good task definition.
- Post-deploy smoke test from 0006 stays: `/health/live` 200, then an authenticated golden calculation.
- Blue/green (CodeDeploy) is not used: it needs a load balancer.

### ECR

- One repository (`bond-calc-api`), shared by dev and prod while they share an account (prod promotes the exact image digest tested in dev; when prod moves to its own account, replicate or pull cross-account).
- **Tag immutability on**; tags are commit SHAs.
- **Image scanning:** basic scan on push (free). Amazon Inspector enhanced scanning (continuous re-scan for new CVEs, billed per image) is optional; consider it if the repository holds images for more than a few weeks.
- **Lifecycle policy:** expire untagged images after 1 day; keep the most recent 10-20 tagged images (enough to roll back).

### Base-image patching cadence

- Microsoft ships patched .NET images monthly (Patch Tuesday) and refreshes base images for OS CVEs in between.
- **Rebuild and redeploy at least monthly**, plus on any critical CVE reported by ECR scanning. Automate with a **scheduled CI build** (for example weekly) and a dependency bot (Renovate or Dependabot) that updates the pinned base-image digest and the `global.json` SDK patch, so a patch is a reviewed pull request followed by the normal pipeline.
- A long-running task never picks up a new base image by itself; patching is always a rebuild and deploy. Fargate patches the host platform itself (and may retire tasks for maintenance; the service replaces them).

### Logging, metrics and alarms

- **`awslogs` log driver** to a CDK-created CloudWatch log group per environment (retention dev 14 days, prod 90 days, as in 0006). The app keeps writing structured JSON to stdout (`AddJsonConsole`); the same no-body, no-`Authorization`-header logging rules apply. Use `mode=non-blocking` with a modest buffer so a CloudWatch hiccup cannot stall request threads.
- EMF custom metrics stay (solver iterations/failures). **`CalendarCoverageDaysRemaining` must now be emitted periodically** (for example once a day from a hosted `BackgroundService`), not only at startup, because a task may run for weeks between restarts.
- Alarms (prod, to the existing SNS topic): HTTP API 5xx rate and p95 latency (unchanged); **ECS running task count < 1**; task CPU and memory utilisation high; `CalendarCoverageDaysRemaining < 365`. Lambda error/throttle alarms are removed.
- Container Insights is not enabled initially (extra cost); turn it on if per-task diagnostics are needed.

### Configuration and secrets

- Unchanged principle from 0006: SSM Parameter Store standard parameters under `/bond-calc/{env}/...`, no Secrets Manager, the API holds no secrets.
- Values reach the container as **task-definition environment variables** (literal values set by CDK at deploy) or **task-definition `secrets` entries referencing SSM parameters** (`valueFrom` the parameter ARN; the task **execution role** needs `ssm:GetParameters` on that path). Either way they are read **once at task start**: changing a parameter takes effect only after a new deployment or `force-new-deployment`.
- The task **role** (the app's own IAM identity) needs no AWS permissions at present beyond what logging needs (none; `awslogs` uses the execution role).

### Reference data

- **Calendars and market profiles stay embedded** in the `BondCalc.ReferenceData` assembly, hence in the image (ADR 0005, 0006). A calendar change is a code change, tests, a new image and a deploy.

### Authentication runtime behaviour

- Unchanged validation rules (ADR 0007). On a long-running task the JWKS is fetched **once per task** (on first token validation, or eagerly at startup; either is fine now) and refreshed by `JwtBearer`'s configuration manager: automatically on its refresh interval (default 12 hours) and on encountering an unknown signing key `kid`, rate-limited (default 5 minutes). No snapshot-safety constraints apply any more.

### Infrastructure as code

- Still **CDK in C#** (`infra/BondCalc.Infra`), one stack per environment. The `ApiCompute` construct now contains: VPC, ECS cluster, Fargate task definition (with container health check, log configuration, env/secrets), Fargate service with Cloud Map registration and circuit breaker, security groups, and the VPC link. The ECR repository lives in a small shared stack (or is created once and imported) because it outlives individual environments. Cognito, SSM, HTTP API, alarms and SNS are unchanged.

### Upgrade path: ALB variant (Option C)

Switch to an ALB (HTTP API -> VPC link -> internal ALB listener, or an internet-facing ALB with HTTPS replacing the HTTP API) if any of these occur:

1. **Requests that need more than 30 s** synchronously (for example batch portfolio revaluation), which the HTTP API cannot carry; with the ALB as the front door the idle timeout is configurable. Consider an asynchronous job design first.
2. A need for **ALB health checks**, connection draining or weighted/blue-green deployments.
3. Traffic that warrants **more than one or two tasks** with load-aware routing.

Cost rises to about USD 30-40/month (approximate, unverified). The change is confined to the `ApiCompute` construct and the HTTP API integration (or front door); the image and code do not change.

### Reversibility to Lambda

**Low cost.** `Program.cs` stays host-neutral; going back means re-adding the `AddAWSLambdaHosting` call and package, and swapping the `ApiCompute` construct for a Lambda function (the 0006 design, which is preserved in that ADR). Cognito, SSM, the HTTP API and the app code are unaffected. Reconsider only if the user later decides idle cost matters more than an always-warm container.

## Consequences

- **Fixed cost of about USD 11-15/month per always-on environment** (approximate, unverified), accepted by the user, instead of near zero on Lambda. Dev can be reduced with scheduled scaling to 0.
- **No cold starts**: the cold-start assumption and mitigation plan from 0006 (ReadyToRun as a requirement, SnapStart, provisioned concurrency) no longer apply.
- **New operational work**: owning a VPC, an ECR repository, a container image and its **monthly base-image patching**; a health-probe binary in a shell-less image; VPC link and Cloud Map wiring, which is less commonly documented than an ALB.
- The Dockerfile changes from a CI smoke test to **the deployable artefact**; local runs, CI and AWS run the same image.
- A long-running process makes **request-time correctness** more important: "today" must always be derived per request from `TimeProvider` (already required by ADR 0004), never cached at startup; periodic metrics replace startup-only ones.
- Single task in one AZ: an AZ or task failure causes a short outage until ECS replaces the task (typically a minute or two). Acceptable for a personal/small-team tool; run 2 tasks across AZs if that changes (doubles compute cost).
- The 30 s integration timeout and 10 MB HTTP API payload limit remain (the 6 MB Lambda payload limit no longer applies).
- To verify when implementing: the exact chiselled-extra tag for .NET 10 on arm64; HTTP API VPC link and Cloud Map private integration pricing and SRV requirements; current Fargate arm64 and public IPv4 prices.
