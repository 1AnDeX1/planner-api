# planner-api

Backend of **Planner** — a planning system for Scrum projects. For a *new* task it forecasts the time the task will take (the time logged on
it, else its estimate, of completed tasks) as a **P15 / P50 / P85** range from a cluster of similar completed tasks of the same type, shows the
analog tasks, refuses to forecast when data is insufficient, and reports the risk of exceeding an estimate. It also plans a sprint from the
forecasts, reads the backlog of the tracker, can create an issue from a forecast, and shows analytics of plan against fact.

ASP.NET Core (.NET 10), Clean Architecture, PostgreSQL. This is a thesis project; the work was split into plans (the status table is in
[`CLAUDE.md`](CLAUDE.md)), carried out one at a time. The Jira Cloud adapter was checked on one live site (2026-11-29, one company-managed
Scrum project; [`docs/jira-smoke.md`](docs/jira-smoke.md)). The front end is a separate repository (`planner-web`). The map of the documents is
[`docs/README.md`](docs/README.md).

```mermaid
flowchart LR
    W["WebApi<br/>controllers, middleware"] --> A["Application<br/>use cases, ports"]
    I["Infrastructure<br/>EF Core, Hangfire, tracker adapters"] --> A
    A --> D["Domain<br/>entities, forecast engine"]
    I --> D
    W -. composition root .-> I
```

Dependencies point inwards only, and `Planner.Architecture.Tests` fails if they do not
([architecture](docs/architecture.md), [ADR 0001](docs/adr/0001-clean-architecture.md)).

## Requirements

- .NET SDK 10 (see `global.json`)
- Docker (Docker Desktop on Windows) for PostgreSQL, the full stack and the database tests

## Run

Everything in containers (PostgreSQL + API):

```bash
cp .env.example .env   # then replace every CHANGE_ME value
docker compose up --build
```

On Windows PowerShell use `Copy-Item .env.example .env`. The API listens on <http://localhost:5080>:

```bash
curl http://localhost:5080/health/live
curl -i http://localhost:5080/api/v1/system/ping
```

### What to see (three requests)

With `Seed__Demo=true` (the compose stack) the start-up creates `lead@demo.local` (team lead) and `dev@demo.local` (developer), password
`SEED_PASSWORD` from `.env`, and the projects `DEMO` (green) and `SMALL` (red), imported before the API answers:

```bash
# 1. sign in (the answer has "accessToken")
curl -s -H "Content-Type: application/json" -d '{"email":"lead@demo.local","password":"<SEED_PASSWORD>"}' http://localhost:5080/api/v1/auth/login
# 2. the projects of the user, with their readiness
curl -s -H "Authorization: Bearer <accessToken>" http://localhost:5080/api/v1/projects
# 3. a forecast: P15/P50/P85 of minutes, confidence, risk, up to ten analogs
curl -s -H "Authorization: Bearer <accessToken>" -H "Content-Type: application/json" -d '{"title":"Export download csv archive dump","issueType":"story","components":["export"],"labels":["export","files"],"userEstimateMinutes":300}' http://localhost:5080/api/v1/projects/<DEMO id>/forecasts
```

The whole path (exclude an analog and recalculate, tie a forecast to an issue, the profile of accuracy, "can I trust it", parameters, the
journal, deleting a project) is [docs/demo.http](docs/demo.http) (VS Code "REST Client"), and as an automated test `GoldenPathTests`.
Operating it (configuration, Production checklist, backup, rate limits, health): [docs/operations.md](docs/operations.md).

Locally (API on the host, PostgreSQL in a container):

```bash
docker compose up -d postgres
dotnet run --project src/Planner.WebApi
```

In Development the connection string in `src/Planner.WebApi/appsettings.Development.json` points at `localhost:5432`
with the dev-only password `planner_dev_password`: use it as `POSTGRES_PASSWORD` in your local `.env`, or override the
connection string with `ConnectionStrings__Postgres` / `dotnet user-secrets`. Never commit real secrets.

The database is migrated at start when `Database__MigrateOnStartup=true` (Development and compose). To change the model, add a
migration (`dotnet-ef` is pinned in `.config/dotnet-tools.json`; the design-time factory lives in Infrastructure, so WebApi is not needed):

```bash
dotnet tool restore
dotnet ef migrations add <Name> --project src/Planner.Infrastructure --startup-project src/Planner.Infrastructure --output-dir Persistence/Migrations
```

## Demo data and import

With `Seed__Demo=true` (the compose stack sets it; Development enables it in `appsettings.Development.json`) the start-up creates the
users `lead@demo.local` (team lead) and `dev@demo.local` (developer), a connection to the demo tracker and the projects `DEMO`
(700 completed issues, 640 usable as analogs) and `SMALL` (15 issues, readiness red), and imports them before the API answers.
The password of both users is **`Seed__Password`** and has no default: in compose put `SEED_PASSWORD` into `.env` (see `.env.example`),
for `dotnet run` use `dotnet user-secrets set Seed:Password <password> --project src/Planner.WebApi`. The application refuses to start
with `Seed__Demo=true` in Production. A second start changes nothing.

Optionally, `Seed__DemoFeedback=true` (compose: `SEED_DEMO_FEEDBACK=true` in `.env`; rebuild with `docker compose up -d --build api`) also fills
`DEMO` with forecasts that have an actual time (62 of seven authors with the default `kMinGroup` of 5), so that "can I trust it" and "my
accuracy" show data (one month of the trust page is hidden on purpose, by the rule of small groups). `Seed__DemoFeedbackReset=true` makes them again, `Seed__DemoFeedbackLinkAccounts=true`
also confirms a tracker account for each author. Off by default, refused in Production; how to use it, what it leaves behind and what to do if
it stops the start: [docs/operations.md](docs/operations.md#demo-feedback-seed-optional), the design: [ADR 0013](docs/adr/0013-demo-feedback-seed.md).

Imports, recomputation, the data quality report and how to repeat a failed run: [docs/sync.md](docs/sync.md)
(`POST /api/v1/projects/{id}/sync`, `GET .../sync-runs`, `GET .../data-quality`, `GET .../facets`).

## Authentication

Sign-up, sign-in and session renewal are plain JSON endpoints under `/api/v1/auth` (design: [ADR 0004](docs/adr/0004-authentication.md)).
An access token (a JWT, 15 minutes) comes in the response body; the refresh token is set only as the `HttpOnly` cookie `planner_rt`
(`Path=/api/v1/auth`, `SameSite=Lax`). Registration is open in Development and in the compose stack (`Auth__AllowRegistration=true`) and
closed otherwise. With the stack from the *Run* section up (use `curl.exe` in Windows PowerShell, where `curl` is an alias):

```bash
# 1. register (201); the cookie jar keeps the refresh cookie
curl -i -c jar.txt -H "Content-Type: application/json" \
  -d '{"email":"ann@example.com","password":"correct horse battery","displayName":"Ann"}' \
  http://localhost:5080/api/v1/auth/register
```

```bash
# 2. or sign in later (200); copy "accessToken" from the response
curl -i -c jar.txt -H "Content-Type: application/json" \
  -d '{"email":"ann@example.com","password":"correct horse battery"}' \
  http://localhost:5080/api/v1/auth/login
```

```bash
# 3. call the API with the token; a new user belongs to no project yet
curl -H "Authorization: Bearer <accessToken>" http://localhost:5080/api/v1/me
# {"id":"...","displayName":"Ann","memberships":[]}
```

```bash
# 4. renew the session with the cookie (a new token pair; the old refresh token is spent)
curl -i -b jar.txt -c jar.txt -X POST http://localhost:5080/api/v1/auth/refresh
```

```bash
# 5. sign out (204, cookie cleared)
curl -i -b jar.txt -c jar.txt -X POST http://localhost:5080/api/v1/auth/logout
```

`curl -i` shows `Set-Cookie: planner_rt=...; path=/api/v1/auth; samesite=lax; httponly` (plus `secure` when `Auth__SecureCookies=true`).
`POST /auth/refresh` without the cookie answers `401` with `"code":"auth.invalid_refresh_token"`; any other protected endpoint without a
token answers `401` with `"code":"auth.unauthorized"`. `GET /api/v1/meta` needs no token. Error codes: [docs/error-codes.md](docs/error-codes.md).

## Tracker connections and projects

A user connects a tracker, picks one of its projects and becomes that project's team lead (design: [docs/trackers.md](docs/trackers.md),
[ADR 0006](docs/adr/0006-tracker-port.md)). Two trackers exist: Jira Cloud (`jira`, an API token) and the demo tracker (`fake`), which is on in
Development and in the compose stack (`Trackers__EnableFake=true`). Its address decides what happens, so `https://demo.fake.local` works and `https://down.fake.local`
simulates an outage (all scenario hosts are in [docs/trackers.md](docs/trackers.md)). With a token from *Authentication* above
(`curl.exe` in Windows PowerShell):

```bash
# 1. connect the demo tracker (201); copy "id" from the response. Credentials are write-only: no response ever shows them
curl -H "Authorization: Bearer <accessToken>" -H "Content-Type: application/json"   -d '{"trackerType":"fake","displayName":"Demo tracker","baseUrl":"https://demo.fake.local","authMode":"none"}'   http://localhost:5080/api/v1/connections
```

```bash
# 2. the tracker's projects: DEMO and SMALL, each with "alreadyLinked" (add ?q=demo to filter by key or name)
curl -H "Authorization: Bearer <accessToken>" http://localhost:5080/api/v1/connections/<connectionId>/projects
```

```bash
# 3. link DEMO (201): the key and name come from the tracker; the caller becomes its team lead
curl -H "Authorization: Bearer <accessToken>" -H "Content-Type: application/json"   -d '{"connectionId":"<connectionId>","externalProjectId":"10001"}'   http://localhost:5080/api/v1/projects
```

```bash
# 4. /me now lists the membership with "role":"teamLead"
curl -H "Authorization: Bearer <accessToken>" http://localhost:5080/api/v1/me
```

```bash
# 5. how complete the data is: the target time of every usable issue comes from its logged time, else its estimate
curl -H "Authorization: Bearer <accessToken>" http://localhost:5080/api/v1/projects/<projectId>/data-quality
```

The system takes no statuses and no working calendar from the tracker: the time of an issue is its logged time (worklog), else its original
estimate ([ADR 0014](docs/adr/0014-target-time-from-worklog.md)). Failures of a tracker are never 401 or 403: a rejected token is
`400 tracker.credentials_rejected`, an outage `502 tracker.unavailable` ([docs/error-codes.md](docs/error-codes.md)).

## Test

```bash
dotnet build -warnaserror
dotnet test --solution planner-api.sln --no-build
```

Do not add flags of `dotnet build` (such as `--nologo`) to `dotnet test`: on Microsoft.Testing.Platform they are passed to the test host and
break it. Tests use xUnit v3 (configured in `global.json`). Tests with a database start PostgreSQL with Testcontainers and are skipped, with a message,
when Docker is not available; a step that cannot start the container fails with a `TimeoutException` that names the stage.

| What | Command |
|---|---|
| everything usual (unit, integration, architecture, contract; no Perf, no ManualJira) | `dotnet test --solution planner-api.sln` |
| one category | `dotnet test --solution planner-api.sln --filter-trait "Category=X" --ignore-exit-code 8` (`8`: projects with no such test) |
| performance (on request; Docker; a quiet machine), results in [docs/perf.md](docs/perf.md) | `dotnet test --solution planner-api.sln --filter-trait "Category=Perf" --ignore-exit-code 8` |
| the Jira smoke test (plan 08, done; needs a real Jira and variables, [jira-smoke.md](docs/jira-smoke.md)) | `dotnet test --solution planner-api.sln --filter-trait "Category=ManualJira" --ignore-exit-code 8` |
| accept a change of the API contract | `UPDATE_SNAPSHOT=1` with `--filter-class "*OpenApiSnapshotTests"` and `"*ApiDocumentTests"`, then add an entry to [docs/api-changelog.md](docs/api-changelog.md) |

## API contract

`dotnet build` regenerates [`openapi/planner.v1.json`](openapi/planner.v1.json), the contract for the frontend
(see [ADR 0002](docs/adr/0002-openapi-generation.md)). A normalized copy is frozen in the tests, so a change of the contract is always deliberate
([docs/api-changelog.md](docs/api-changelog.md)); [docs/api.md](docs/api.md) lists the endpoints and is generated from it. Errors are
`application/problem+json` with stable `code`s ([docs/error-codes.md](docs/error-codes.md)).

## Structure

```
planner-api/
├─ CLAUDE.md, README.md
├─ plans/                 implementation plans (00-architecture.md first); kept on the author's machine, not in the repository
├─ docs/                  README.md (the map), architecture.md, forecasting.md, DATABASE.md, adr/, per-topic documents
├─ openapi/               planner.v1.json (generated by the build)
├─ src/
│  ├─ Planner.Domain/                       entities, value objects, pure logic, the forecast engine and sprint simulation (no packages)
│  ├─ Planner.Application/                  use cases, ports, Result, decorators
│  ├─ Planner.Infrastructure/               EF Core/PostgreSQL, identity, Hangfire jobs, history cache, secret protection
│  ├─ Planner.Infrastructure.Trackers.Fake/ the demo tracker (data with a known truth)
│  ├─ Planner.Infrastructure.Trackers.Jira/ the Jira Cloud adapter
│  └─ Planner.WebApi/                       controllers, middleware, composition root
├─ tools/Planner.JiraSeed/ fills a test project of Jira for the live check (plan 22)
├─ tests/                 unit, integration (Testcontainers), contract, architecture, quality and performance tests
├─ docker/Dockerfile, docker-compose.yml
```

## Adding a tracker

A tracker is an adapter that implements `ITrackerAdapter` (read only: there is no write method, on purpose; creating an issue is a separate
port, `ITrackerIssueCreator`, [ADR 0016](docs/adr/0016-writing-to-the-tracker.md)) in its own project
`Planner.Infrastructure.Trackers.<Name>`, which references only Application and Domain and nothing of another tracker. Everything that is specific
to the tracker stays in it (types, field names, paging, the vocabulary); the rest of the system sees `TrackerIssue` and the port. Register it in
`AddTrackerAdapters` (the WebApi composition root), add its type to `TrackerType`, and run the shared contract tests
(`Planner.Infrastructure.Trackers.Contract.Tests`: subclass the base class and give it a project and the known keys). Test it on recorded
fixtures (WireMock.Net), and write `TODO(verify)` and a line in [docs/open-questions.md](docs/open-questions.md) for everything taken from
documentation and not from a real system. See [docs/trackers.md](docs/trackers.md) and [ADR 0006](docs/adr/0006-tracker-port.md).

## Plans

`plans/` has one plan per step (`00-architecture.md` is the shared reference; `CLAUDE.md` holds the rules, the status and the decisions that
bind later steps). What is left out of the product is listed in [docs/open-questions.md](docs/open-questions.md).

## Documents

[map](docs/README.md) · [traceability](docs/traceability.md) · [acceptance](docs/acceptance.md) · [testing](docs/testing.md) ·
[quality](docs/quality.md) · [architecture](docs/architecture.md) · [operations](docs/operations.md) · [performance](docs/perf.md) · [endpoints](docs/api.md) ·
[API changelog](docs/api-changelog.md) · [error codes](docs/error-codes.md) · [database](docs/DATABASE.md) · [privacy](docs/privacy.md) ·
[import](docs/sync.md) · [forecasting](docs/forecasting.md) · [analytics](docs/analytics.md) · [project administration](docs/projects-admin.md) ·
[trackers](docs/trackers.md) · [demo data](docs/fake-dataset.md) · [demo requests](docs/demo.http) · [open questions](docs/open-questions.md) ·
[decisions (ADR)](docs/adr/README.md)
