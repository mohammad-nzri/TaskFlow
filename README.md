# TaskFlow

A multi-tenant task and project management API on **.NET 8**, **PostgreSQL** and **Redis**: workspaces,
teams, projects with kanban boards, tasks, comments, activity history and notifications that reach the
browser in real time. A small kanban client is served from the same application.

It is a simplified Trello / Asana backend, built the same way as a larger product would be:
self-registering startup modules, role and permission based access checked on every request,
prefix-based cache invalidation driven by domain events, optimistic concurrency on PostgreSQL's `xmin`,
idempotent creates, background jobs on Hangfire and an audit trail written by an EF Core interceptor.

![Board](docs/screenshots/board.png)

## Quick start

Requirements: .NET 8 SDK and a PostgreSQL 14+ server reachable with the default connection string
(`Host=localhost;Port=5432;Database=taskflow;Username=postgres;Password=postgres`, or set
`ConnectionStrings__Postgres`).

```bash
git clone https://github.com/mohammad-nzri/TaskFlow.git && cd TaskFlow
dotnet run --project src/TaskFlow.API --launch-profile http
```

Open http://localhost:5100 and sign in as `sara@taskflow.local` / `Demo123!` (more accounts under
[Demo accounts](#demo-accounts-development-only)); Swagger is at http://localhost:5100/swagger.
The database, schema and demo data are created on the first start. Redis is optional. See
[Getting started](#getting-started) for Docker Compose and HTTPS.

## Contents

- [Quick start](#quick-start)
- [Features](#features)
- [Tech stack](#tech-stack)
- [Architecture](#architecture)
- [Project layout](#project-layout)
- [Getting started](#getting-started)
- [Configuration](#configuration)
- [API overview](#api-overview)
- [Roles and permissions](#roles-and-permissions)
- [Boards, concurrency and idempotency](#boards-concurrency-and-idempotency)
- [Real time and notifications](#real-time-and-notifications)
- [Background jobs](#background-jobs)
- [Caching](#caching)
- [Error format](#error-format)
- [Testing](#testing)
- [CI and Docker](#ci-and-docker)
- [Postman](#postman)
- [Screenshots](#screenshots)
- [Production readiness](#production-readiness)
- [License](#license)

## Features

**Accounts and sessions**

- Registration and sign-in with short-lived JWT access tokens and rotating refresh tokens. Refresh tokens
  are stored hashed; presenting a token that was already rotated revokes the whole token family.
- Two parallel refreshes with the same token cannot both succeed: rotation is a conditional update.
- Security stamp in every access token. Changing the password, signing out everywhere, deactivation or a
  change of system admin rights invalidates tokens that were already issued, on the next request.
- Account lockout after repeated failed sign-ins (a locked account gets the same answer as a wrong
  password or an unknown email), BCrypt password hashing, rate limit on sign-in, registration and
  refresh per IP address.

**Workspaces, teams and projects**

- Workspaces are tenants. Every query is scoped to the workspace in the route, and a user who is not a
  member gets `404`, not `403`, so ids from other tenants reveal nothing.
- Workspace roles `Owner`, `Admin`, `Member`, `Viewer`; invitations by email with a one-time token.
- Teams inside a workspace. Projects can be granted to single members or to whole teams.
- Projects with `Workspace` or `Private` visibility, project roles `Manager`, `Editor`, `Viewer`,
  archive and restore.

**Boards and tasks**

- Kanban columns (default *Todo / In progress / Review / Done*) that can be added, renamed, reordered
  and removed when empty.
- Tasks with a per-project number (`WEB-12`), description, assignee, priority, due date, labels and a
  checklist. Cards are moved between columns with fractional positions, rebalanced when needed.
- Comments with `@name` mentions, task and project activity history.
- Task search across the projects the caller can see: text search, project, assignee, status, priority,
  label, due date range, overdue; sorting and pagination.

**Platform**

- Notifications stored per user and pushed over SignalR; optional Redis backplane for several instances.
  Live updates follow access: removing a member or a grant stops their updates at once, and signing out
  everywhere closes open connections.
- Redis is optional and never a single point of failure: short timeouts and a circuit breaker fall back
  to PostgreSQL when it is slow or down.
- Hangfire jobs for due date reminders, a daily digest and data cleanup, with an admin-only dashboard.
- Audit log of changes to auditable entities saved through EF Core, with old and new values and secrets
  masked (bulk updates and deletes and database cascades are not recorded).
- Optimistic concurrency (`xmin`), `Idempotency-Key` on task creation, RFC 7807 problem responses with
  stable error codes, correlation ids, Serilog, health checks, Swagger with JWT support.

## Tech stack

| Area | Choice |
| --- | --- |
| Runtime | .NET 8, ASP.NET Core controllers |
| Database | PostgreSQL 14+ with EF Core 8 (Npgsql, snake_case naming, `xmin` concurrency tokens) |
| Cache | Redis (StackExchange.Redis) with an in-memory fallback |
| Real time | SignalR, optional Redis backplane |
| Jobs | Hangfire 1.8 on PostgreSQL storage |
| Auth | JWT bearer (HS256), BCrypt password hashing |
| Validation | FluentValidation |
| Logging | Serilog (console + rolling file), request logging with correlation id |
| Docs | Swashbuckle / Swagger UI, XML comments |
| Tests | xUnit, FluentAssertions, NSubstitute, `WebApplicationFactory`, Testcontainers |
| Delivery | Dockerfile, docker-compose, GitHub Actions |

## Architecture

```mermaid
flowchart LR
    Client[Browser / mobile / Postman]
    subgraph Host[TaskFlow.API]
        Controllers[Controllers<br/>auth, workspaces, projects, tasks...]
        Hub[NotificationsHub<br/>SignalR]
        Dashboard[Hangfire dashboard]
    end
    App[TaskFlow.Application<br/>services, commands, queries, validators,<br/>event handlers, jobs, access control]
    Infra[TaskFlow.Infrastructure<br/>EF Core, interceptors, cache, JWT,<br/>Hangfire, seeding, health checks]
    Domain[TaskFlow.Domain<br/>entities, roles, permissions, board rules, events]
    Kernel[TaskFlow.SharedKernel<br/>mediator, paging, ids, module contract]

    Client -->|REST + JWT| Controllers
    Client -->|WebSocket| Hub
    Controllers --> App
    Hub --> App
    Infra --> App
    App --> Domain
    App --> Kernel
    Domain --> Kernel
    Infra --> PG[(PostgreSQL)]
    Infra --> Redis[(Redis)]
    Hub -. backplane .-> Redis
```

**Startup modules.** Each project exposes an `IStartupApplication` with a `Priority`. The `ModuleLoader`
finds every `TaskFlow.*.dll` next to the executable, orders the modules and lets each one register its
services; modules that also implement `IStartupPipeline` add middleware and endpoints. `Program.cs` is
a few lines long.

| Module | Priority | Responsibility |
| --- | --- | --- |
| `InfrastructureStartup` | 0 | DbContext and interceptors, cache, JWT, email, seeding, health checks |
| `ApplicationStartup` | 100 | Services, mediator handlers, validators, access control, jobs |
| `ApiStartup` | 1000 | Controllers, JWT bearer, SignalR, rate limiting, Swagger, request pipeline |
| `HangfireStartup` | 1100 | Hangfire storage, server, recurring jobs and dashboard |

**Mediator.** A small in-house mediator carries task commands and queries through pipeline behaviors
(logging, validation) and publishes domain events. Events raised inside a transaction are published
after the commit.

**Domain events.** Changes raise events such as `TaskMovedEvent`, `ProjectAccessChangedEvent` or
`UserSecurityChangedEvent`. Handlers invalidate caches, write activity, create notifications and push
SignalR messages; the services that change data do not know about any of that.

More detail in [docs/architecture.md](docs/architecture.md).

## Project layout

```
TaskFlow.sln
├── src
│   ├── TaskFlow.SharedKernel      mediator, paging and cursors, sequential ids, IStartupApplication
│   ├── TaskFlow.Domain            entities, enums, roles and permissions, board positioning, events
│   ├── TaskFlow.Application       features (auth, workspaces, teams, projects, tasks, comments,
│   │                              notifications, audit), access control, event handlers, jobs
│   ├── TaskFlow.Infrastructure    EF Core, migrations, interceptors, caching, identity, Hangfire, seeding
│   └── TaskFlow.API               host: controllers, hub, middleware, demo client (wwwroot)
├── tests
│   ├── TaskFlow.UnitTests         domain rules, application services, cache, tokens, mediator
│   └── TaskFlow.IntegrationTests  HTTP and SignalR tests against PostgreSQL (and Redis)
├── docs
│   ├── architecture.md
│   ├── postman/TaskFlow.postman_collection.json
│   └── screenshots/
├── Dockerfile
├── docker-compose.yml
└── .github/workflows/ci.yml
```

## Getting started

### Option 1: Docker Compose

```bash
cp .env.example .env      # then fill in POSTGRES_PASSWORD, JWT_SIGNING_KEY and ADMIN_PASSWORD
docker compose up --build
```

| URL | |
| --- | --- |
| http://localhost:8080 | Demo kanban client |
| http://localhost:8080/swagger | Swagger UI |
| http://localhost:8080/hangfire | Jobs dashboard (system admins, see below) |
| http://localhost:8080/health/ready | Readiness (PostgreSQL, Redis) |

Compose starts PostgreSQL 16 and Redis 7, waits until both are healthy, then starts the API in the
`Production` environment. It creates no demo data: the only account is the system administrator from
`ADMIN_EMAIL` / `ADMIN_PASSWORD` (see [Production admin](#production-admin)). There are no default secrets: `POSTGRES_PASSWORD`, `JWT_SIGNING_KEY` (at least 32 characters, e.g.
`openssl rand -base64 48`) and `ADMIN_PASSWORD` must be set in `.env` or the shell, otherwise Compose
stops with an error naming the missing value. PostgreSQL and Redis are published on `127.0.0.1` only;
only the API listens on the network.

### Option 2: Run locally

Requirements: .NET 8 SDK and PostgreSQL 14 or newer. Redis is optional; without it the API uses an
in-memory cache and a single-instance SignalR.

```bash
docker run -d --name taskflow-pg -e POSTGRES_PASSWORD=postgres -p 127.0.0.1:5432:5432 postgres:16-alpine
docker run -d --name taskflow-redis -p 127.0.0.1:6379:6379 redis:7-alpine   # optional

dotnet run --project src/TaskFlow.API --launch-profile http
```

Any PostgreSQL 14+ works; the default connection string is
`Host=localhost;Port=5432;Database=taskflow;Username=postgres;Password=postgres` (override it with
`ConnectionStrings__Postgres`). The database is created by the migrations.

The `http` profile runs the `Development` environment on http://localhost:5100: Swagger enabled, demo
data, and a random signing key generated at start-up (`Jwt:GenerateKeyIfMissing`), so no key is stored
in the repository and tokens stop working when the process restarts; just sign in again. Open
http://localhost:5100 for the demo client or http://localhost:5100/swagger for the API. Migrations run
on start-up (`Database:MigrateOnStartup`). To use Redis, set `ConnectionStrings__Redis=localhost:6379`.

For HTTPS on https://localhost:5101 use the `https` profile after trusting the ASP.NET Core development
certificate once:

```bash
dotnet dev-certs https --trust
dotnet run --project src/TaskFlow.API --launch-profile https
```

### Demo accounts (Development only)

These accounts are created only by `dotnet run` in the `Development` environment (or by the test
suite), on an empty database.

| User | Email | Password | Role in *Northwind Studio* |
| --- | --- | --- | --- |
| Alex Morgan | `admin@taskflow.local` | `Admin123!` | Owner, system admin |
| Sara Ahmadi | `sara@taskflow.local` | `Demo123!` | Admin |
| David Chen | `david@taskflow.local` | `Demo123!` | Member, *Engineering* team |
| Lina Rossi | `lina@taskflow.local` | `Demo123!` | Member, *Design* team |
| Omid Karimi | `omid@taskflow.local` | `Demo123!` | Viewer |

Demo data has two projects: *Website Redesign* (`WEB`, visible to the workspace) and *Mobile App*
(`MOB`, private, granted to the Engineering team), with labels, checklists, comments and activity.
Seeding only runs against an empty database. The demo passwords above are public, so the
`Production` environment refuses to start when `Seed:SampleData` is `true`; Docker Compose does not
create them either.

### Production admin

In `Production` the only seeded account is the system administrator from `Seed:AdminEmail` and
`Seed:AdminPassword` (`ADMIN_EMAIL` / `ADMIN_PASSWORD` with Compose), created once on an empty
database. The application refuses to start when that password is shorter than 12 characters or is one
of the demo passwords above. Leave `Seed:AdminEmail` empty to create no account at all. Change the
password after the first sign-in and remove it from the environment; it is not read again once users
exist. `ProductionSeedingTests` checks that a `Production` start creates no demo users and that the
demo passwords do not sign in.

## Configuration

All values can be set in `appsettings.json`, user secrets or environment variables
(`Section__Key`, e.g. `Jwt__SigningKey`).

| Key | Default | Notes |
| --- | --- | --- |
| `ConnectionStrings:Postgres` | `Host=localhost;Port=5432;Database=taskflow;Username=postgres;Password=postgres` | |
| `ConnectionStrings:Redis` | *(empty)* | Empty: in-memory cache, no backplane |
| `Redis:InstanceName` | `taskflow:` | Key prefix for cache entries and SignalR channels |
| `Redis:TimeoutMilliseconds` | `500` | Connect, sync and async timeout of every Redis call |
| `Redis:BreakSeconds` | `15` | How long the cache is bypassed after a Redis failure |
| `Realtime:RevalidateSeconds` | `30` | How often open hub connections are re-checked (session and access) |
| `Database:MigrateOnStartup` | `true` | Apply migrations and seed on start-up |
| `Jwt:SigningKey` | *(empty)* | **Required**, at least 32 characters |
| `Jwt:GenerateKeyIfMissing` | `false` (`true` in Development) | Use a random per-process key when none is set; local development only |
| `Jwt:Issuer` / `Jwt:Audience` | `TaskFlow` / `TaskFlow.Clients` | |
| `Jwt:AccessTokenMinutes` | `15` | |
| `Security:RefreshTokenDays` | `14` | |
| `Security:MaxFailedLogins` / `Security:LockoutMinutes` | `5` / `15` | |
| `Security:AllowRegistration` | `true` | |
| `Security:InvitationDays` | `7` | |
| `Security:PasswordWorkFactor` | `12` | BCrypt cost |
| `Cache:DefaultMinutes` / `BoardMinutes` / `AccessMinutes` | `10` / `5` / `10` | |
| `Hangfire:Enabled` | `true` | Storage, recurring jobs and dashboard |
| `Hangfire:ServerEnabled` | `true` | Process jobs in this instance |
| `Hangfire:WorkerCount` | `2` | |
| `Hangfire:DueDateRemindersCron` | `*/15 * * * *` | |
| `Hangfire:DailyDigestCron` | `0 6 * * *` | UTC |
| `Hangfire:CleanupCron` | `30 3 * * *` | UTC |
| `Hangfire:DashboardPath` | `/hangfire` | |
| `Retention:ReadNotificationDays` | `30` | Cleanup job |
| `Retention:AuditLogDays` | `365` | Cleanup job |
| `Retention:IdempotencyHours` | `24` | Cleanup job |
| `Retention:ExpiredTokenDays` | `7` | Cleanup job |
| `Seed:SampleData` | `false` | Demo workspace, users and projects; `true` in Development, refused in Production |
| `Seed:AdminEmail` / `Seed:AdminPassword` | *(empty)* | Creates the first system admin; in Production the password needs 12+ characters and cannot be a demo password |
| `RateLimiting:AuthPermitLimit` | `20` | Sign-in, registration and refresh per IP per minute |
| `RateLimiting:ApiTokensPerMinute` | `300` | Everything else, per user (or per IP when anonymous) |
| `Cors:AllowedOrigins` | `[]` | Only needed for clients on another origin |
| `Swagger:Enabled` | `false` | Always on in Development |

## API overview

All routes below `/api/workspaces/{workspaceId}` require membership of that workspace.

| Method | Route | Access | Description |
| --- | --- | --- | --- |
| POST | `/api/auth/register` | anonymous | Create an account, returns tokens |
| POST | `/api/auth/login` | anonymous | Access and refresh token |
| POST | `/api/auth/refresh` | anonymous | Rotate the refresh token |
| POST | `/api/auth/logout` | user | Revoke one refresh token |
| POST | `/api/auth/logout-all` | user | Revoke all sessions and issued access tokens |
| POST | `/api/auth/change-password` | user | Signs out every other session |
| GET | `/api/auth/me` | user | Current user |
| POST | `/api/auth/jobs-dashboard-session` | system admin | Cookie for the jobs dashboard |
| GET / POST | `/api/workspaces` | user | Own workspaces with role and permissions / create |
| GET / PUT / DELETE | `/api/workspaces/{id}` | member / admin / owner | |
| GET | `/api/workspaces/{id}/members` | member | |
| PUT / DELETE | `/api/workspaces/{id}/members/{userId}` | admin (or self to leave) | Change role / remove |
| GET / POST | `/api/workspaces/{id}/invitations` | admin | List / invite by email |
| DELETE | `/api/workspaces/{id}/invitations/{invitationId}` | admin | Revoke |
| POST | `/api/invitations/accept` | user | Accept with the token |
| GET / POST / PUT / DELETE | `/api/workspaces/{id}/teams[/{teamId}]` | member / admin | |
| PUT / DELETE | `/api/workspaces/{id}/teams/{teamId}/members/{userId}` | admin | |
| GET / POST / PUT / DELETE | `/api/workspaces/{id}/labels[/{labelId}]` | member / admin | |
| GET / POST | `/api/workspaces/{id}/projects` | member / `CreateProjects` | Visible projects, paged / create |
| GET / PUT / DELETE | `/api/workspaces/{id}/projects/{projectId}` | viewer / manager | |
| POST | `.../projects/{projectId}/archive`, `/restore` | manager | |
| GET | `.../projects/{projectId}/access` | viewer | Members and teams with access |
| PUT / DELETE | `.../projects/{projectId}/members/{userId}` | manager | Direct grant |
| PUT / DELETE | `.../projects/{projectId}/teams/{teamId}` | manager | Team grant |
| POST / PUT / DELETE | `.../projects/{projectId}/columns[/{columnId}]` | manager | |
| POST | `.../projects/{projectId}/columns/{columnId}/move` | manager | Reorder |
| GET | `.../projects/{projectId}/board` | viewer | Columns with ordered cards |
| POST | `.../projects/{projectId}/tasks` | editor | Create, optional `Idempotency-Key` |
| GET | `.../projects/{projectId}/activity` | viewer | Cursor paging |
| GET | `/api/workspaces/{id}/tasks` | member | Search (see below) |
| GET / PUT / DELETE | `/api/workspaces/{id}/tasks/{taskId}` | viewer / editor | `PUT` takes `version` |
| PUT | `.../tasks/{taskId}/assignee` | editor | Assign / unassign |
| POST | `.../tasks/{taskId}/move` | editor | Column, index and `version` |
| POST / PUT / DELETE | `.../tasks/{taskId}/checklist[/{itemId}]` | editor | |
| GET / POST | `.../tasks/{taskId}/comments` | viewer / editor | `@name` mentions |
| PUT / DELETE | `.../tasks/{taskId}/comments/{commentId}` | author (or manager to delete) | |
| GET | `.../tasks/{taskId}/activity` | viewer | Task history |
| GET | `/api/workspaces/{id}/audit-logs` | admin | Filter by entity, action, user, date |
| GET | `/api/notifications` | user | Cursor paging, `unreadOnly` |
| GET | `/api/notifications/unread-count` | user | |
| POST | `/api/notifications/{id}/read`, `/api/notifications/read-all` | user | |
| WS | `/hubs/notifications` | user | SignalR, token in `access_token` query |
| GET | `/health/live`, `/health/ready` | anonymous | Liveness / readiness |

**Task search** (`GET /api/workspaces/{id}/tasks`): `search`, `projectId`, `assigneeId`, `unassigned`,
`assignedToMe`, `status` (`Todo`, `InProgress`, `Review`, `Done`), `priority`, `labelId`, `dueFrom`,
`dueTo`, `overdue`, `includeCompleted`, `sortBy` (`Created`, `Updated`, `DueDate`, `Priority`, `Title`,
`Number`), `descending`, `page`, `pageSize`. Lists that grow without bound (activity, comments,
notifications) use opaque cursors instead of page numbers.

Every response carries an `X-Correlation-Id` header; send your own to trace a request across services.

## Roles and permissions

Permissions are strings (`workspace.members.manage`, `project.tasks.edit`...) mapped to roles in one
place, `RolePermissions`. Controllers declare what they need with
`[WorkspacePermission(...)]` / `[ProjectPermission(...)]`; the access control service resolves the
caller's membership (cached) and answers.

| Workspace role | Can |
| --- | --- |
| Viewer | Read everything they can see; never write |
| Member | + create projects, edit tasks in projects they can edit |
| Admin | + manage the workspace, members, teams, labels; read the audit log; manage every project |
| Owner | + delete the workspace, manage other owners |

The effective **project role** is the highest of: the direct grant, every team grant, and the baseline
from visibility (`Workspace` projects give members `Editor` and viewers `Viewer`; `Private` projects
give nothing). Workspace admins are always `Manager`; workspace viewers are always capped at `Viewer`.

Rules that are easy to get wrong are in the domain and covered by tests: a workspace always keeps an
owner, admins cannot change or remove owners or other admins, a project always keeps a manager.

## Boards, concurrency and idempotency

**Positions.** Cards have a `double` position. Moving a card to index *i* places it halfway between its
new neighbours; when the gap gets too small the column is renumbered. Moves on one board take a row
lock on the project, so parallel moves never compute positions from the same neighbours.

**Concurrency.** Tasks carry PostgreSQL's `xmin` as `version`. `PUT` and `move` must send the version
they read; a stale one returns `409 concurrency_conflict` and the client reloads.

**Idempotency.** `POST .../tasks` accepts an `Idempotency-Key` header. The first request creates the
task (`201`); a retry with the same key and body returns the same task with `200` and
`Idempotent-Replayed: true`; the same key with a different body returns `422 idempotency_key_reused`.
Keys are scoped per user and kept for `Retention:IdempotencyHours`.

**Audit.** An EF Core `SaveChangesInterceptor` writes an `audit_logs` row for every insert, update and
delete of auditable entities that goes through `SaveChanges`, in the same transaction, with changed properties as JSON. Password and
token hashes are stored as `***`.

## Real time and notifications

Clients connect to `/hubs/notifications` with their access token. Every connection joins a group for its
user; clients call `JoinWorkspace(workspaceId)` and `JoinProject(workspaceId, projectId)` to receive
workspace and board events. Membership and project access are checked on join, and again whenever they
change: when a member is removed, loses a team or project grant or a project becomes private to them,
their connections leave the groups they can no longer see. A password change, sign-out everywhere,
deactivation or revoked admin rights close the user's open connections (`sessionEnded`), every hub call
re-checks the session, and all connections are re-checked every `Realtime:RevalidateSeconds` (which
also covers changes made through another instance).

Notifications are only created for people who can see the project at that moment. Removing a member
also deletes their notifications for that workspace and unassigns their open tasks.

| Event | Sent to | Payload |
| --- | --- | --- |
| `notification` | user | A stored notification: `TaskAssigned`, `CommentAdded` (comments on own or assigned tasks, mentions), `TaskDueSoon`, `DailyDigest`, `InvitationReceived`, `RoleChanged` |
| `boardChanged` | project | `{ projectId, taskId, kind, actorId }` with `kind` one of `created`, `updated`, `moved`, `assigned`, `deleted`, `commented`, `board` |
| `projectChanged` | workspace, or only the users who can see a private project | `{ workspaceId, projectId }` when a project is renamed, archived or its access changes |
| `membershipChanged` | user | `{ workspaceId, role }` when the user's workspace role changes or they are removed (`role: null`) |
| `sessionEnded` | connection | Sent before the server closes a connection whose session is no longer valid |

Notifications are stored first and then pushed, so a client that was offline reads them from
`GET /api/notifications`. With `ConnectionStrings:Redis` set, the Redis backplane delivers events to
clients connected to any instance.

## Background jobs

| Job | Default schedule | What it does |
| --- | --- | --- |
| `due-date-reminders` | every 15 minutes | Notifies assignees about open tasks due within 24 hours; each task is claimed with a conditional update in the same transaction that stores the notification, so overlapping runs never remind twice and a failed run is retried by the next one |
| `daily-digest` | 06:00 UTC | One summary per user and workspace: open, due today and overdue tasks; skipped if already sent today, and runs under a database lock so two servers cannot both send |
| `cleanup` | 03:30 UTC | Deletes read notifications, expired tokens, idempotency records, old invitations and audit rows |

The dashboard at `/hangfire` is for system admins only. A signed-in system admin calls
`POST /api/auth/jobs-dashboard-session` (the demo client has a *Jobs* link), which sets a short-lived
HttpOnly, SameSite=Strict cookie (Secure outside Development); the dashboard re-validates the token, the security stamp and the admin flag on every
request. Run several API instances with `Hangfire:ServerEnabled=false` on all but the job workers.

## Caching

`ICacheBase` has two implementations: Redis (`ConnectionStrings:Redis`) and an in-memory cache. Keys are
grouped by prefix, and `RemoveByPrefixAsync` drops a whole group:

| Prefix | Content | Invalidated by |
| --- | --- | --- |
| `access:{workspace}:` | Memberships and effective project roles | Member, team and project access events |
| `board:{workspace}:` | Board snapshots | Task, column and label events |
| `labels:{workspace}` | Workspace labels | Label changes |
| `user-stamp:{user}` | Security stamp checked on every request | `UserSecurityChangedEvent` |

Invalidation happens in event handlers after the commit. Integration tests check that every change shows
up on the next read, with both implementations.

Redis is a cache and a backplane, not a dependency. Every call has a short timeout
(`Redis:TimeoutMilliseconds`); after a failure the cache is bypassed for `Redis:BreakSeconds` and reads
go straight to PostgreSQL, so an outage costs one timeout rather than one per request. Invalidations
missed while Redis was unreachable are not lost: before the cache is used again, all entries under the
instance prefix are dropped. Real-time pushes are sent in the background and never delay or fail a
request. `/health/ready` reports Redis as `Degraded`, not `Unhealthy`, so the instance stays in rotation.

## Error format

Errors are RFC 7807 problem details with a stable `code` and the request's `traceId`:

```json
{
  "type": "https://datatracker.ietf.org/doc/html/rfc9110#section-15.5.10",
  "title": "Conflict",
  "status": 409,
  "detail": "The task was changed by someone else. Reload it and try again.",
  "code": "concurrency_conflict",
  "traceId": "0HNQ..."
}
```

| Status | Codes |
| --- | --- |
| 400 | `validation_failed` (with `errors` per field), `bad_request` |
| 401 | `unauthorized`, `invalid_credentials`, `invalid_refresh_token`, `account_disabled` |
| 403 | `forbidden` |
| 404 | `not_found` (also for resources in workspaces the caller does not belong to) |
| 409 | `concurrency_conflict`, `last_owner`, `last_manager`, `column_not_empty`, `email_taken`, `already_member`... |
| 422 | `idempotency_key_reused`, `invalid_cursor`, `invalid_assignee`, `invalid_column`, `project_archived`... |
| 429 | `rate_limited` (with `Retry-After`) |
| 503 | `database_unavailable` (PostgreSQL only; Redis problems never surface as errors) |

## Testing

```bash
dotnet test tests/TaskFlow.UnitTests

export TASKFLOW_TEST_POSTGRES="Host=localhost;Port=5432;Username=postgres;Password=postgres"
export TASKFLOW_TEST_REDIS="localhost:6379"   # optional
dotnet test tests/TaskFlow.IntegrationTests
```

- **Unit tests** (113): role permissions, effective project access, membership rules, card positioning,
  task rules, cursors, sequential ids, mediator pipeline (including failing event handlers), memory
  cache, JWT and BCrypt, and application services on the EF Core in-memory provider with a fake clock,
  including the permission checks inside each service.
- **Integration tests** (130): the real API through `WebApplicationFactory` on PostgreSQL. Every test gets
  its own database (`taskflow_test_<run>_<n>`), created by migrations and dropped afterwards;
  leftovers of crashed runs older than six hours are dropped at the next start. They cover registration,
  refresh rotation and reuse detection under parallel requests, revocation of issued tokens, rate limits,
  tenant isolation for every route family, roles and team grants, parallel owner changes, boards with
  parallel moves and creates, stale versions, idempotency under parallel retries, search and paging,
  comments, mentions and notifications over SignalR, live updates stopping after access is lost, hub
  connections closed on sign-out, cache invalidation, a Redis server that stops answering, audit
  masking, jobs (including failed and parallel runs) and the dashboard guard.
- **Without `TASKFLOW_TEST_POSTGRES`** the integration tests start PostgreSQL in a container with
  Testcontainers when Docker is available, and are **skipped** otherwise (the run still passes, so check
  the skipped count). Set `TASKFLOW_REQUIRE_DB=1` to make a missing database fail the run instead; CI
  does. With `TASKFLOW_TEST_REDIS` the same tests run against the Redis cache and backplane.

## CI and Docker

`.github/workflows/ci.yml` restores, checks formatting (`dotnet format --verify-no-changes`) and
vulnerable packages (direct and transitive), builds with warnings as errors, runs unit tests and
integration tests against PostgreSQL 16 and Redis 7 service containers (with `TASKFLOW_REQUIRE_DB=1`),
uploads test results, then builds the Docker image. The `Dockerfile` is a two-stage build that runs as the non-root `app` user on port 8080.

## Postman

Import `docs/postman/TaskFlow.postman_collection.json`. Run *Auth > Login* first; the token, workspace,
project, column and task ids are stored in collection variables by the test scripts, so the other
requests work in order. `baseUrl` defaults to `http://localhost:5100`.

## Screenshots

| | |
| --- | --- |
| ![Sign in](docs/screenshots/login.png) | ![Board](docs/screenshots/board.png) |
| ![Task details](docs/screenshots/task-details.png) | ![My tasks](docs/screenshots/my-tasks.png) |
| ![Activity](docs/screenshots/activity.png) | ![Swagger](docs/screenshots/swagger.png) |

## Production readiness

What is in place:

- Secrets come from configuration; the API refuses to start without a signing key of at least 32
  characters. Swagger is off outside Development unless enabled.
- Access tokens are short-lived and re-checked against the security stamp, the active flag and the
  system admin flag on every request; refresh tokens rotate with reuse detection.
- Health checks split into liveness and readiness for orchestrators: PostgreSQL down is `Unhealthy`,
  Redis down only `Degraded`.
- Stateless instances: cache and SignalR scale out through Redis, Hangfire coordinates through
  PostgreSQL, and job processing can be limited to some instances.
- Structured logs with correlation ids; unexpected errors never return stack traces outside Development.

Before a real deployment:

- Replace `LoggingEmailSender` with a real email provider (invitations and digests are only logged).
- Terminate TLS in front of the API and configure forwarded headers so rate limiting sees client IPs.
- Run migrations as a release step (`Database:MigrateOnStartup=false` on the instances) and back up
  PostgreSQL.
- Move the demo client to its own deployment if it grows; it is plain JavaScript without a build step.

### Known gaps

- Domain events are handled in-process after the commit; there is no outbox. If the process stops
  between the commit and the handlers, a cache entry may stay stale until it expires and a live update
  may be missed (stored notifications are not affected).
- The audit trail covers inserts, updates and deletes of auditable entities through `SaveChanges`.
  Bulk statements (`ExecuteUpdate`/`ExecuteDelete`), team memberships, task labels and checklist items
  are not audited, and audit rows are deleted after `Retention:AuditLogDays`.
- Project managers can still change settings, members and columns of an archived project; only task
  and comment changes are blocked until it is restored.
- `POST /api/workspaces/{id}/invitations` returns the invitation token to the inviting admin, because
  the only email sender writes to the log (without the body). Remove it from the response once a real
  sender is configured.
- The jobs dashboard relies on its SameSite=Strict cookie against cross-site requests; Hangfire's own
  pages have no antiforgery token.
- `TaskFlow.Application` references EF Core (relational) for queries, so it is not persistence-agnostic.
- The GitHub Actions workflow (format check, build, unit and integration tests, Docker image build)
  runs on pushes to `main` and on pull requests, and passes. `docker compose up` has not been tried end to end on the author's
  machine.

## License

[MIT](LICENSE). Third-party components and their licenses, including Hangfire (LGPL-3.0, used
unmodified as a NuGet dependency) and the bundled SignalR JavaScript client (MIT), are listed in
[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
