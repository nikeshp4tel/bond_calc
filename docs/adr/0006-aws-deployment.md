# 0006. AWS deployment: Lambda behind API Gateway HTTP API, provisioned with CDK in C#

- Status: **Superseded in part by [0008](0008-container-hosting-on-fargate.md) (hosting) and [0009](0009-prototype-scope-and-operations.md) (environments, log retention, alarms)**. Originally Accepted, with the Lambda hosting model confirmed by the user on 2026-12-23; the user later changed the hosting decision to a .NET container on ECS Fargate (ADR 0008, confirmed).
- Date: 2026-12-23
- Also superseded in part by [0010](0010-demo-simplicity-front-end-first-and-local-deploy.md): CI deployment via OIDC (now `cdk deploy` from the user's computer), SSM Parameter Store (now CDK-set environment variables only) and EMF metrics (deferred).

> **What is still in force from this ADR:** CDK in C# (`infra/BondCalc.Infra`); separate `dev` and `prod` stacks with separate Cognito user pools; CI deploys via OIDC with `cdk diff` / manual prod approval; SSM Parameter Store for non-secret configuration and no Secrets Manager; CloudWatch for logs (with retention), EMF metrics and alarms to SNS; calendars and market profiles embedded in the deployable; API Gateway HTTP API as the front door with stage throttling; the fail-fast time-zone startup check.
>
> **What is superseded by ADR 0008:** the compute choice (Lambda, `AddAWSLambdaHosting`, function settings, reserved concurrency), the cold-start mitigation plan (including SnapStart), "Dockerfile as CI smoke test only", "no container registry", and the Lambda-specific alarms. The text below is kept unchanged as the historical record.
>
> **What is superseded by [ADR 0009](0009-prototype-scope-and-operations.md) (prototype scope, confirmed by the user):** the separate `dev` and `prod` environments (replaced by one `BondCalc-Demo` stack and one Cognito user pool; no manual prod approval), the log retention values (now 7 days), and the prod alarms (none for the demo). The open region item is settled: default **eu-west-2**, overridable via CDK context. All other points listed above as still in force remain so.

## Context

The user has decided to deploy bond_calc to **AWS**, with JWT-protected access (ADR 0007). The workload, from ADRs 0001-0005 and the working assumptions:

- A small, **stateless** ASP.NET Core minimal API on .NET 10. Bond terms arrive in each request; no database.
- Reference data (market profiles, holiday calendars) is hand-maintained JSON, embedded in the assembly (ADR 0005).
- **Usage pattern (confirmed by the user): occasional calculations with long quiet gaps.** Single calculations on demand, not batch revaluation.
- CPU-bound requests (decimal math, ADR 0003), each completing in milliseconds; no long-running work.
- "Today" is computed in `America/New_York` from `TimeProvider` (ADR 0004), so the host's own time zone does not matter, but the host must have IANA time-zone data.

Assumptions made when confirming the hosting model (not explicitly answered by the user; revisit if wrong):

- A cold start of roughly a second on the first request after an idle period is **acceptable** for occasional use.
- Running **outside AWS** (another cloud, on-premises) is **not planned**.

The deployment should cost close to nothing when idle, need little operational work, and not lock the code into one hosting model.

## Options considered

### Compute

Prices are approximate AWS list prices (us-east-1, late 2026) from general knowledge, **not verified live**; check the AWS Pricing Calculator before relying on them.

| Option | Approx. idle cost | Pros | Cons |
|---|---|---|---|
| **A. Lambda (`dotnet10`, arm64) running the ASP.NET Core app via `Amazon.Lambda.AspNetCoreServer.Hosting`, behind an API Gateway HTTP API** | About USD 0 (pay per request) | Scales to zero; no VPC, load balancer, patching or capacity to manage; same `Program.cs` runs under Kestrel locally; HTTP API adds throttling, access logs, custom domains | Cold starts (around a second for ASP.NET Core; mitigations below); 30 s API Gateway integration timeout and 6 MB synchronous payload limit; per-instance caches are short-lived |
| B. ECS Fargate (one small arm64 task) behind the HTTP API via a **VPC link and Cloud Map** service discovery | About USD 11-15/month | Always warm, no cold starts; plain container, portable; no ALB cost | Fixed cost while idle; VPC, ECR, image builds, base-image patching; VPC link and Cloud Map add moving parts |
| C. ECS Fargate behind an **Application Load Balancer** (for example via ECS Express Mode) | About USD 30-40/month | The standard, best-documented container setup; health checks and rolling deploys built in; suits sustained traffic | Highest idle cost (ALB plus task), mostly paying for idle capacity at this usage; same VPC/ECR/patching work as B |

Rejected: **a public Fargate task with no load balancer** (public IP changes on every task restart, TLS must be terminated in the app, no stable endpoint or throttling). A **Lambda Function URL** instead of the HTTP API was also set aside: it saves little at this volume and loses stage throttling, custom domains and access-log configuration. Not considered: AWS App Runner (closed to new customers on 30 April 2026) and EKS (far beyond the need).

### Infrastructure as code

| Option | Pros | Cons |
|---|---|---|
| **CDK in C#** | Same language as the application; high-level constructs for Lambda, HTTP API, Cognito and alarms; deploys through CloudFormation, so AWS holds the state (no state bucket or locking to run); `cdk diff` shows changes before deploy | AWS-only; the CDK CLI needs Node.js installed alongside .NET; CloudFormation rollbacks can be slow |
| Terraform (or OpenTofu) | Cloud-neutral, widely known, explicit `plan` | A second language (HCL); you run state storage and locking yourself (S3 bucket plus lock); multi-cloud is not a stated need |
| AWS SAM | Lambda-focused, simple templates, local invoke | YAML/CloudFormation templates; weaker abstractions for Cognito, alarms and multi-environment setups |

## Decision

**Compute: Option A**, Lambda (`dotnet10` managed runtime, zip package, arm64) behind an **API Gateway HTTP API**, with a single Lambda function hosting the whole ASP.NET Core app (one "Lambdalith", not one function per endpoint).

**Deciding reason:** the confirmed usage pattern (occasional calculations with long quiet gaps). Lambda costs about nothing while idle, whereas both Fargate options pay USD 11-40/month for capacity that would mostly sit unused. The cost Lambda imposes, an occasional cold start, is assumed acceptable (see Context).

- `Program.cs` calls `builder.Services.AddAWSLambdaHosting(LambdaEventSource.HttpApi)`. Locally and in tests the app runs under Kestrel unchanged; the code has no other AWS-specific dependency.
- Function settings (starting points, tune with measurements): **arm64** (Graviton, cheaper per ms), **1024 MB** memory (CPU scales with memory and decimal math is CPU-bound), 10 s timeout, published with ReadyToRun. Native AOT is not pursued now.
- **Cost guard rails:** HTTP API stage throttling (for example 20 requests/s, burst 50) and Lambda reserved concurrency (for example 10). AWS WAF is not used: it does not attach to HTTP APIs, and JWT validation plus throttling is proportionate for this tool.
- **Default endpoint first**; a custom domain (Route 53 plus an ACM certificate on the HTTP API) is optional and can be added later without code changes.
- **Time-zone data check:** at startup the API resolves `TimeZoneInfo.FindSystemTimeZoneById` for every market profile's `TimeZoneId` and **fails fast** if one is missing. Verify in the dev environment that the Lambda runtime provides `America/New_York`; a wrong "today" would silently shift defaulted settlement dates (ADR 0004).

**Cold-start mitigation plan** (in order; stop when cold starts are acceptable):

1. **ReadyToRun** publishing from the start (plus the 1024 MB memory setting).
2. **Measure in dev**: record init duration (`Init Duration` in the Lambda REPORT log line) and first-request latency after an idle period, before deciding anything further.
3. **SnapStart**, only after confirming in the AWS Lambda SnapStart documentation that the `dotnet10` runtime is supported. If SnapStart is used, startup work must be snapshot-safe: calendar and profile loading is (deterministic, reads no clock), but the **JWKS must be fetched lazily on first token validation, not at init**, so restored snapshots never carry stale signing keys or a stale HTTP connection. Also no clock reads or random seeds cached during init.
4. Provisioned concurrency only if the above is not enough (it reintroduces a fixed cost, so compare with Option B at that point).

**Keep both hosting options open** (cheap insurance against the revisit triggers below):

- A **single `Program.cs`** whose only hosting-specific line is the `AddAWSLambdaHosting` call (a no-op outside Lambda). No Lambda-specific types in endpoints or services.
- A **`Dockerfile`** for `BondCalc.Api` is kept in the repository and **built in CI as a smoke test** (build the image, run it, hit `/health/live`). It is not deployed and not pushed to ECR.
- In the CDK app, **compute is isolated in one construct** (for example `ApiCompute`) that exposes what the HTTP API integration needs. Switching to Fargate (Option B or C) replaces that construct; Cognito, SSM, alarms and the HTTP API stay.

**Reference data (calendars, market profiles): embedded in the deployment package, not S3.**

- Already decided in ADR 0005: the JSON files are embedded resources of `BondCalc.ReferenceData`. A calendar change therefore goes through code review, the file-validation tests and a normal deploy, and every deployed version has exactly the reference data it was tested with.
- S3 (or SSM, or a database) would allow edits without a deploy but would bypass those tests; rejected for now. If it is ever needed, it is a new `ICalendarProvider` implementation, not an architectural change.

**Configuration and secrets: SSM Parameter Store, no Secrets Manager.**

- The API holds **no secrets**: JWT validation uses the issuer's public keys (ADR 0007). Its configuration (issuer URL, allowed client ids, required scope, log level) is non-secret.
- Non-secret settings are set by CDK as Lambda environment variables, sourced from SSM Parameter Store standard parameters under `/bond-calc/{env}/...` where values must be shared with other tooling. Standard parameters are free.
- Secrets Manager is not needed by the API. Machine-to-machine **client secrets** belong to the callers (their own secret store); they never reach the API.

**Logging and metrics: CloudWatch.**

- Structured JSON logs to stdout (`AddJsonConsole`), which Lambda ships to CloudWatch Logs. Log groups created by CDK with explicit retention (dev 14 days, prod 90 days). Never log request bodies at Information level or above, and never log the `Authorization` header.
- HTTP API access logs (request id, route, status, latency, JWT `sub`/`client_id` when present) to a separate log group.
- Built-in Lambda and API Gateway metrics, plus custom metrics written as CloudWatch **Embedded Metric Format** log lines (no agent, no SDK call): solver iterations, solver failures, `CalendarCoverageDaysRemaining` per calendar (emitted at startup).
- Alarms (prod only, to an SNS topic with an email subscription): API 5xx rate, p95 latency, Lambda errors and throttles, and `CalendarCoverageDaysRemaining < 365` (the ADR 0005 early warning; `/health` is not polled continuously on Lambda, so the metric replaces it).
- Tracing (X-Ray or OpenTelemetry) is not enabled initially.

**Container registry: none for now.** The zip-packaged managed runtime does not use ECR. The CI-built `Dockerfile` image is a smoke test only; ECR is added only if the app moves to Fargate (or to a Lambda container image).

**Infrastructure as code: CDK in C#**, as an `infra/BondCalc.Infra` CDK app in the same repository and solution. One stack class, instantiated once per environment. The stack owns: the compute construct (Lambda function and its log group), the HTTP API and stage, the Cognito user pool, resource server and app clients (ADR 0007), SSM parameters, alarms and the SNS topic.

**Environments: `dev` and `prod`.**

- Two instances of the same stack (`BondCalc-Dev`, `BondCalc-Prod`) with **fully separate resources, including separate Cognito user pools**, so a dev token can never call prod.
- For a personal or small-team tool, one AWS account with two stacks is acceptable. Move prod into its own account (AWS Organizations, no extra cost) once more than one person can deploy, or if anything sensitive is ever stored.
- Deploys from CI using short-lived credentials via OIDC federation (for example GitHub Actions assuming an IAM role); no long-lived access keys. `cdk diff` on pull requests, `cdk deploy` to dev on merge, prod by manual approval.

## Revisit triggers

Reopen the hosting decision (and write a superseding ADR) if any of these occur:

1. **Steady, all-day traffic**, so that Lambda's per-request cost approaches a Fargate task's fixed cost, or cold starts stop being rare.
2. **Cold starts become unacceptable** after the mitigation plan above (for example an interactive UI where users notice them).
3. **Synchronous calls that need more than 30 s or more than 6 MB** of request/response payload (for example batch portfolio revaluation). Consider an asynchronous job design or Fargate.
4. **A need to run off AWS** (another cloud or on-premises). The container path (Dockerfile already maintained) becomes the deployment.

## Consequences

- Idle cost is close to zero: Lambda and HTTP API are billed per request, Parameter Store standard parameters are free, and CloudWatch costs are small with retention set. Verify with the AWS Pricing Calculator for the expected volume.
- The first request after an idle period pays a cold start; with the confirmed usage pattern this will happen often, which is why it is mitigated (plan above) and measured rather than ignored.
- **Growth path:** because `Program.cs` is host-neutral, the Dockerfile is kept building in CI and compute is one CDK construct, moving to Fargate means adding an ECR repository and swapping that construct. The core, reference data, endpoints and auth do not change.
- Small ongoing cost of keeping options open: one Dockerfile and one CI job to maintain.
- `/health` remains useful for local runs, post-deploy smoke tests, the Docker smoke test and a future container host, but on Lambda the calendar early warning comes from the CloudWatch metric and alarm.
- Startup work (loading and validating embedded JSON, resolving time zones) runs on every cold start; it must stay small and fast, and must not fetch the JWKS eagerly.
- Calendar updates need a deploy (by design).
- Open, not blocking: AWS region (pick the one closest to the users, for example `us-east-1` for US markets), whether to add a custom domain, and which CI system runs the pipeline.
