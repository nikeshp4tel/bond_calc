# Architecture Decision Records

Each ADR records one decision: Context, Options considered, Decision, Consequences.
Number them sequentially (`NNNN-short-title.md`). To change a decision, add a new ADR that supersedes the old one; do not rewrite history.

| ADR | Title | Status | Date |
|---|---|---|---|
| [0001](0001-dotnet-10-rest-api.md) | .NET 10 REST API as the platform and first interface | Accepted; endpoint shape superseded in part by 0011 | 2026-12-23 |
| [0002](0002-own-core-quantlib-test-oracle.md) | Own analytics core, QuantLib as test oracle via offline JSON fixtures | Accepted | 2026-12-23 |
| [0003](0003-exact-decimal-numeric-policy.md) | `decimal` throughout, with custom decimal math | Accepted | 2026-12-23 |
| [0004](0004-settlement-date-defaulting.md) | Optional settlement date, defaulted from the clock at the API edge | Accepted | 2026-12-23 |
| [0005](0005-hand-maintained-holiday-calendars.md) | Hand-maintained holiday calendars behind an interface | Accepted | 2026-12-23 |
| [0006](0006-aws-deployment.md) | AWS deployment: Lambda behind API Gateway HTTP API, provisioned with CDK in C# | Superseded in part by 0008 (hosting), 0009 (environments, log retention, alarms) and 0010 (CI/OIDC deploy, SSM, EMF); CDK, CloudWatch logs, HTTP API front door, embedded calendars still in force | 2026-12-23 |
| [0007](0007-jwt-authentication.md) | JWT bearer authentication with Amazon Cognito as the token issuer | Accepted; JWT kept by 0010, which changes the app clients (user login now, client credentials deferred) and removes protected `/health` | 2026-12-23 |
| [0008](0008-container-hosting-on-fargate.md) | Container hosting on ECS Fargate behind the HTTP API (VPC link + Cloud Map) | Accepted (confirmed by user); superseded in part by 0009 (desired counts, alarms, retention, patching) and 0010 (health probe, ECR/CI push, benchmarks, metrics) | 2026-12-23 |
| [0009](0009-prototype-scope-and-operations.md) | Prototype scope and operations: one demo environment in eu-west-2, switched on and off by hand | Accepted (confirmed by user); superseded in part by 0010 (auto-off decided, local deploy, JWT question closed) | 2026-12-23 |
| [0010](0010-demo-simplicity-front-end-first-and-local-deploy.md) | Demo simplicity: nightly auto-off, front end as first caller, deploy from a workstation | Accepted (confirmed by user) | 2026-12-23 |
| [0011](0011-separate-price-yield-accrued-endpoints.md) | Separate `price`, `yield` and `accrued-interest` endpoints | Accepted (confirmed by user) | 2026-12-23 |

Overview: [../architecture.md](../architecture.md)
