# 0009. Prototype scope and operations: one demo environment in eu-west-2, switched on and off by hand

- Status: Accepted. **Confirmed by the user** on 2026-12-23 (prototype/demo scope, manual on/off, default region eu-west-2, minimal security hardening for the demo)
- Date: 2026-12-23
- Superseded in part by [0010](0010-demo-simplicity-front-end-first-and-local-deploy.md): the nightly auto-off is **decided** (EventBridge Scheduler, 22:00 Europe/London, configurable); the CI pipeline outline is replaced by `cdk deploy` from the user's computer; the open question "JWT for the demo" is closed (JWT kept); HTTP API access logs and EMF metrics are deferred. Manual on/off, one environment, eu-west-2 and the deferred-hardening list stay.
- Supersedes in part:
  - [ADR 0006](0006-aws-deployment.md): the **`dev` + `prod` environments** decision (replaced by one `demo` environment), the **log retention** values (dev 14 / prod 90 days), and the **prod alarms**; the open "AWS region" item is settled here.
  - [ADR 0008](0008-container-hosting-on-fargate.md): the per-environment **desired counts** (dev 1, prod min 1 / max 2) and the **always-on** assumption (replaced by manual on/off), the **dev scheduled-scaling** option, the **ECS running-task-count alarm**, the **log retention** values, and the **automated patching cadence** (relaxed for the demo). Inspector enhanced scanning is decided against.
  - Everything else in 0006 and 0008 stays in force. [ADR 0007](0007-jwt-authentication.md) (JWT authentication) is **not** changed by this ADR.

## Context

The user has clarified that bond_calc is, for now, a **prototype for demos**:

- It will be **turned on and off manually** as needed, not run 24x7.
- "Let's not worry about security for now as we just want to create a demo." This was given in answer to the open question on image scanning (Inspector enhanced vs basic scan on push). It is read **narrowly**: no paid scanning and no extra hardening work for the demo. It is **not** read as withdrawing JWT authentication, which the user explicitly required earlier (ADR 0007); see "Open question: JWT for the demo" below.
- **Default AWS region: `eu-west-2` (London).**

Usage remains occasional calculations with long quiet gaps (confirmed earlier). Hosting remains the confirmed ECS Fargate container behind the HTTP API via VPC link and Cloud Map (ADR 0008).

Prices below are approximate list prices from general knowledge, **not verified live**; eu-west-2 prices are typically a little higher than us-east-1. Check the AWS Pricing Calculator for eu-west-2 before relying on them.

## Options considered

### 1. How to switch the demo on and off

| Option | Cost while off (approx.) | Time to switch on | What changes between sessions | Pros | Cons |
|---|---|---|---|---|---|
| **A. Keep the stack; set the ECS service desired count to 0 / 1** (AWS CLI one-liner for day-to-day; CDK context flag so deploys respect it) | About USD 1/month: Cloud Map private DNS namespace (a Route 53 private hosted zone, about USD 0.50), ECR image storage (cents), CloudWatch log storage (cents at 7-day retention). No Fargate compute and no public IPv4 charge while no task runs. API Gateway HTTP API and the VPC link have no idle charge (HTTP API bills per request; HTTP API VPC links carry no hourly fee, verify). Cognito: no charge without token requests | About 1-2 minutes (task start, image pull, health-check start period) | Nothing: API URL, Cognito user pool, app client ids and client secrets all stay the same | Fast, cheap, scriptable; callers' configuration never changes | Not literally zero cost; a CLI change is drift from the CloudFormation template (handled below) |
| B. `cdk destroy` / `cdk deploy` the whole stack | About USD 0 for the app stack (ECR repository and images in the shared stack still cost cents) | About 5-10+ minutes (VPC, Cloud Map, VPC link, Cognito, ECS) | **API URL changes** (new HTTP API id) unless a custom domain is added; **Cognito user pool id, app client ids and client secrets change** unless Cognito is moved to a separate retained stack; log history is deleted | True zero idle cost | Slow; every caller must be reconfigured each time (or extra stack splitting and a custom domain to avoid it); CloudFormation deletes can stall (VPC link / ENI clean-up) |

Rejected: Application Auto Scaling scheduled actions as the primary mechanism (they suit fixed hours, not ad-hoc demos, and fight manual changes by clamping desired count to min/max).

### 2. Environments

| Option | Pros | Cons |
|---|---|---|
| **One `demo` environment** | Half the resources, cost and Cognito pools; one deploy target; matches a prototype | No place to test a change before the demo sees it (mitigated: run the container locally, which runs the identical image) |
| Keep `dev` + `prod` (ADR 0006) | Promotion of a tested image digest; a broken change cannot spoil a demo | Doubles everything for a prototype nobody depends on yet; two things to switch on and off |

## Decision

### Prototype scope

- bond_calc on AWS is a **demo prototype**: no availability target, no on-call, no production data. It is switched on for a demo or a working session and switched off afterwards.
- The analytics, API contract, numerics, reference data, hosting model and authentication decisions (ADRs 0001-0005, 0007, 0008) are unchanged: the prototype is built the way the real thing would be, only operated more cheaply.

### Single environment (supersedes the `dev` + `prod` part of 0006)

- **One CDK stack instance, `BondCalc-Demo`**, with one Cognito user pool, one HTTP API, one ECS service. Plus the existing small shared ECR stack (`BondCalc-Ecr`).
- **Pipeline simplifies to:** build and test -> build and check the image -> push to ECR (commit-SHA tag) -> `cdk deploy BondCalc-Demo` -> smoke test. No manual prod approval and no digest promotion.
- Adding `dev`/`prod` later is a second instantiation of the same stack class (the stack is already parameterised per environment); revisit before any non-demo use.

### Manual on/off: Option A, desired count 0 / 1

**Recommended mechanism:** keep the stack deployed; switch the ECS service between 0 and 1 tasks. Use `cdk destroy` only to tear the prototype down for good (or for a long pause of months), accepting the URL and Cognito id changes.

To make the commands stable, CDK sets **explicit names**: cluster `bond-calc-demo`, service `bond-calc-api`.

Day-to-day commands (region shown explicitly; omit if `AWS_REGION=eu-west-2` is set):

```bash
# Switch ON (about 1-2 minutes until requests succeed)
aws ecs update-service --region eu-west-2 --cluster bond-calc-demo --service bond-calc-api --desired-count 1
aws ecs wait services-stable --region eu-west-2 --cluster bond-calc-demo --services bond-calc-api

# Switch OFF
aws ecs update-service --region eu-west-2 --cluster bond-calc-demo --service bond-calc-api --desired-count 0

# Status (desired vs running)
aws ecs describe-services --region eu-west-2 --cluster bond-calc-demo --services bond-calc-api \
  --query "services[0].{desired:desiredCount,running:runningCount}"
```

**CDK context flag** so a deploy does not silently switch the demo on or off:

- The stack reads context `apiRunning` (default `true`) and sets the service's `DesiredCount` to 1 or 0.
- `cdk deploy BondCalc-Demo` deploys and leaves the service **on**; `cdk deploy BondCalc-Demo -c apiRunning=false` deploys a change while leaving it **off**.
- Known drift: the CLI one-liner changes the live service without changing the template. The next `cdk deploy` resets desired count to whatever the flag says. That is acceptable (and usually what you want after a deploy: the new version running for a smoke test); just switch off again afterwards.
- Thin wrapper scripts (for example `scripts/demo-on.sh`, `scripts/demo-off.sh`, `scripts/demo-status.sh`) holding the three commands above are recommended; they are implementation, not architecture.

**Behaviour while off:** API Gateway still answers, but with no registered Cloud Map instance it returns **503** for every route. Callers see "service unavailable", not a timeout. Cognito still issues tokens.

**Optional safety net (recommended, cheap):** an **EventBridge Scheduler** schedule (time zone `Europe/London`, for example daily at 22:00) calling `ecs:UpdateService` with `desiredCount = 0`, so a forgotten demo does not run all month. It only ever switches off, never on, so it does not conflict with manual use. Cost is effectively nil at one invocation a day (verify the free tier).

**Running cost:** about USD 0.40-0.55 per day while on (the USD 11-15/month always-on estimate of 0008, pro rata, slightly higher in eu-west-2); about USD 1/month while off. Approximate, unverified.

**If Option B (destroy/deploy) is ever preferred:** first move Cognito (user pool, resource server, app clients) into its own stack with `RemovalPolicy.RETAIN`, and add a custom domain to the HTTP API, so that client ids, secrets and the URL survive a destroy. Not recommended for the prototype.

### Default region eu-west-2, overridable

- CDK stacks are created with `Env = new Environment { Account = CDK_DEFAULT_ACCOUNT, Region = context "region" ?? "eu-west-2" }`, so the default is London and an override is `cdk deploy -c region=<other-region>` (record the default in `cdk.json` as `"region": "eu-west-2"`).
- Bootstrap once: `cdk bootstrap aws://<account-id>/eu-west-2`.
- The ECR repository, the Cognito issuer URL (`https://cognito-idp.eu-west-2.amazonaws.com/{userPoolId}`) and the API URL (`https://{api-id}.execute-api.eu-west-2.amazonaws.com`) follow the region; the app takes the issuer from configuration set by CDK, so nothing in the code names a region.
- **Market "today" is independent of the hosting region.** Defaulted settlement for US bonds still uses today in **`America/New_York`** from the UST/US-CORP market profile (ADR 0004), plus T+1 on the US government bond calendar. Hosting in London changes nothing: the task's system time zone (UTC) is never used. The existing `FakeTimeProvider` tests (NY 23:30 vs UTC date boundary) remain the guard.
- To verify when implementing: Fargate arm64, HTTP API VPC links with Cloud Map integration, and Cognito are available in eu-west-2 (expected), and eu-west-2 prices.

### Security posture for the demo

Kept, because they are free and already designed:

- **JWT authentication exactly as ADR 0007** (Cognito, scope `bond-calc/calculate`, fallback policy, only `/health/live` anonymous).
- HTTP API stage throttling (for example 20 requests/s, burst 50).
- Non-root chiselled container image; task security group accepting 8080 only from the VPC link; no secrets held by the API; no long-lived AWS access keys in CI.
- **ECR basic scan on push** (free, the default). **No Amazon Inspector enhanced scanning.**

**Deferred hardening (non-goals for the demo; revisit before any non-demo use):**

1. Amazon Inspector enhanced (continuous) image scanning.
2. Automated patching cadence (weekly scheduled build, dependency bot). For the demo: rebuild and redeploy before a demo if the image is more than about a month old, or on a critical CVE from the basic scan.
3. Private subnets with NAT gateway or VPC interface endpoints instead of a public IP on the task.
4. IAM least-privilege review beyond CDK's generated roles (execution role, CI deploy role).
5. Separate AWS account for any production environment; AWS Organizations guardrails.
6. AWS WAF or another edge filter (WAF does not attach to HTTP APIs directly; would need a CloudFront distribution or REST API in front).
7. HTTP API JWT authorizer as a pre-filter (defence in depth, ADR 0007 consequences).
8. Custom domain with a managed TLS certificate and TLS policy.
9. Account-level detective controls (CloudTrail trail with retention, GuardDuty, Security Hub) and Container Insights.
10. Alarms to SNS (see Observability below).

### Observability for the demo (supersedes retention and alarms in 0006/0008)

- **Log retention 7 days** for the application log group and the HTTP API access-log group (keeps storage cost negligible; long enough to debug a demo).
- Structured JSON logging rules unchanged (no request bodies, never the `Authorization` header). EMF metrics unchanged (solver failures, daily `CalendarCoverageDaysRemaining`).
- **No alarms and no SNS topic for the demo.** In particular the "ECS running task count < 1" alarm is dropped: it would fire every time the demo is switched off. Calendar coverage is checked by the protected `/health` readiness endpoint in the post-deploy smoke test instead (ADR 0005 early warning) and by the reference-data tests. Reinstate the 0008 alarm set when a non-demo environment exists.

## Open question: JWT for the demo

JWT stays as decided in ADR 0007. The phrase "let's not worry about security" could also mean the user wants to **drop JWT for the demo**. That has not been confirmed and needs an explicit answer. What dropping it would mean:

- Every endpoint becomes **anonymous on a public URL** (`https://{api-id}.execute-api.eu-west-2.amazonaws.com`). Anyone who finds the URL can call it while the demo is on.
- No Cognito user pool, app clients or token step for callers (simpler demos, slightly less infrastructure).
- Exposure is limited by: no data or secrets behind the API, a fixed-size task (no runaway compute bill), the demo being off most of the time, and the unguessable API id.
- **If dropped, at minimum keep HTTP API stage throttling** (consider tightening it to, for example, 5 requests/s, burst 10), and implement it as a configuration switch (an `Auth:Enabled` style flag defaulting to on) rather than deleting the auth code, so re-enabling is a deploy, not a rewrite. It would need a new ADR superseding 0007 for the demo environment, and the auth tests would still run against the enabled configuration.

## Consequences

- Cost is driven by how long the demo is on: about USD 0.40-0.55 per running day, about USD 1/month off (approximate, unverified), instead of USD 11-15/month per always-on environment.
- Switching on takes 1-2 minutes; plan to start the service a few minutes before a demo. Requests while off return 503.
- The API URL, Cognito pool and client credentials are stable across on/off cycles, so callers configure once.
- One environment means changes go straight to the demo; test locally (same container image) before deploying near a demo.
- CDK deploys reset the on/off state to the `apiRunning` flag; the operator must remember this (wrapper scripts and the optional nightly auto-off reduce the risk).
- Security is adequate for a demo with no sensitive data, but the deferred list above must be worked through before anyone relies on bond_calc for real use.
- Hosting region and market time zone are decoupled by design; moving region later is a redeploy with `-c region=...` plus re-bootstrapping, with new URL and Cognito ids.
