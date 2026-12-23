# 0006. AWS deployment: Lambda behind API Gateway HTTP API, provisioned with CDK in C#

- Status: Accepted
- Date: 2026-12-23

## Context

The user has decided to deploy bond_calc to **AWS**, with JWT-protected access (ADR 0007). The workload, from ADRs 0001-0005 and the working assumptions:

- A small, **stateless** ASP.NET Core minimal API on .NET 10. Bond terms arrive in each request; no database.
- Reference data (market profiles, holiday calendars) is hand-maintained JSON, embedded in the assembly (ADR 0005).
- Personal or small-team use: low, bursty traffic, long idle periods. Single calculations on demand, not batch revaluation.
- CPU-bound requests (decimal math, ADR 0003), each completing in milliseconds; no long-running work.
- "Today" is computed in `America/New_York` from `TimeProvider` (ADR 0004), so the host's own time zone does not matter, but the host must have IANA time-zone data.

The deployment should cost close to nothing when idle, need little operational work, and not lock the code into one hosting model.

## Options considered

### Compute

| Option | Pros | Cons |
|---|---|---|
| **A. AWS Lambda (`dotnet10` managed runtime) running the ASP.NET Core app via `Amazon.Lambda.AspNetCoreServer.Hosting`, behind an API Gateway HTTP API** | Scales to zero: roughly zero cost at personal-tool volume; no VPC, load balancer, patching or capacity to manage; same `Program.cs` runs under Kestrel locally (the Lambda hosting call is a no-op outside Lambda); HTTP API adds throttling, access logs and custom domains | Cold starts (typically around a second for an ASP.NET Core app; mitigated by ReadyToRun, more memory, SnapStart); 30 s API Gateway integration timeout (irrelevant for millisecond calculations); per-instance in-memory caches are short-lived |
| B. Amazon ECS on Fargate behind an Application Load Balancer (most simply via ECS Express Mode) | Always warm, no cold starts; plain container, portable to any container host; best for sustained traffic | Fixed monthly cost even when idle (ALB plus at least one task, together very roughly USD 25-40/month); needs a VPC, ECR, image builds and patching of the base image |
| C. Lambda with a Function URL (no API Gateway) | Simplest and cheapest Lambda front door | No stage throttling (only reserved concurrency), no custom domain without adding CloudFront, no access-log configuration; saves little over A at this volume |

Not considered: **AWS App Runner**, which AWS closed to new customers on 30 April 2026 (AWS points to ECS Express Mode instead), and EKS, which is far beyond the need.

### Infrastructure as code

| Option | Pros | Cons |
|---|---|---|
| **CDK in C#** | Same language as the application; high-level constructs for Lambda, HTTP API, Cognito and alarms; deploys through CloudFormation, so AWS holds the state (no state bucket or locking to run); `cdk diff` shows changes before deploy | AWS-only; the CDK CLI needs Node.js installed alongside .NET; CloudFormation rollbacks can be slow |
| Terraform (or OpenTofu) | Cloud-neutral, widely known, explicit `plan` | A second language (HCL); you run state storage and locking yourself (S3 bucket plus lock); multi-cloud is not a stated need |
| AWS SAM | Lambda-focused, simple templates, local invoke | YAML/CloudFormation templates; weaker abstractions for Cognito, alarms and multi-environment setups |

## Decision

**Compute: Option A**, Lambda (`dotnet10` managed runtime, zip package) behind an **API Gateway HTTP API**, with a single Lambda function hosting the whole ASP.NET Core app (one "Lambdalith", not one function per endpoint).

- `Program.cs` calls `builder.Services.AddAWSLambdaHosting(LambdaEventSource.HttpApi)`. Locally and in tests the app runs under Kestrel unchanged; the code has no other AWS-specific dependency.
- Function settings (starting points, tune with measurements): **arm64** (Graviton, cheaper per ms), **1024 MB** memory (CPU scales with memory and decimal math is CPU-bound), 10 s timeout, publish with ReadyToRun. Enable **SnapStart** if cold starts are a nuisance (verify `dotnet10` SnapStart support and that startup work such as calendar loading is snapshot-safe; it is, because it is deterministic and reads no clock). Native AOT is not pursued now.
- **Cost guard rails:** HTTP API stage throttling (for example 20 requests/s, burst 50) and Lambda reserved concurrency (for example 10). AWS WAF is not used: it does not attach to HTTP APIs, and JWT validation plus throttling is proportionate for this tool.
- **Default endpoint first**; a custom domain (Route 53 plus an ACM certificate on the HTTP API) is optional and can be added later without code changes.
- **Time-zone data check:** at startup the API resolves `TimeZoneInfo.FindSystemTimeZoneById` for every market profile's `TimeZoneId` and **fails fast** if one is missing. Verify in the dev environment that the Lambda runtime image provides `America/New_York`; a wrong "today" would silently shift defaulted settlement dates (ADR 0004).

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

**Container registry: none for now.** The zip-packaged managed runtime does not use ECR. ECR becomes part of the design only if the app moves to Option B (or to a Lambda container image); a `Dockerfile` for local runs is optional and harmless.

**Infrastructure as code: CDK in C#**, as an `infra/BondCalc.Infra` CDK app in the same repository and solution. One stack class, instantiated once per environment. The stack owns: the Lambda function and its log group, the HTTP API and stage, the Cognito user pool, resource server and app clients (ADR 0007), SSM parameters, alarms and the SNS topic.

**Environments: `dev` and `prod`.**

- Two instances of the same stack (`BondCalc-Dev`, `BondCalc-Prod`) with **fully separate resources, including separate Cognito user pools**, so a dev token can never call prod.
- For a personal or small-team tool, one AWS account with two stacks is acceptable. Move prod into its own account (AWS Organizations, no extra cost) once more than one person can deploy, or if anything sensitive is ever stored.
- Deploys from CI using short-lived credentials via OIDC federation (for example GitHub Actions assuming an IAM role); no long-lived access keys. `cdk diff` on pull requests, `cdk deploy` to dev on merge, prod by manual approval.

## Consequences

- Idle cost is close to zero: Lambda and HTTP API are billed per request, Parameter Store standard parameters are free, and CloudWatch costs are small with retention set. Verify with the AWS Pricing Calculator for the expected volume.
- The first request after an idle period pays a cold start. Acceptable for an analytical tool; if not, enable SnapStart, then consider provisioned concurrency, then Option B.
- **Growth path:** the app is a normal ASP.NET Core app, so moving to ECS Express Mode (Fargate plus ALB) means adding a `Dockerfile`, an ECR repository and a different CDK construct. The core, reference data, endpoints and auth do not change.
- `/health` remains useful for local runs, post-deploy smoke tests and a future container host, but on Lambda the calendar early warning comes from the CloudWatch metric and alarm.
- Startup work (loading and validating embedded JSON, resolving time zones) runs on every cold start; it must stay small and fast.
- Calendar updates need a deploy (by design).
- Open, not blocking: AWS region (pick the one closest to the users, for example `us-east-1` for US markets), whether to add a custom domain, and which CI system runs the pipeline.
