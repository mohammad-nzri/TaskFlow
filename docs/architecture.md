# Architecture notes

Short notes on decisions that are not obvious from the code.

## Modules

Every project registers itself through `IStartupApplication`; the host only calls
`AddApplicationModules()` and `UseApplicationModules()`. Modules are ordered by `Priority`:
infrastructure (0) before application services (100), the API pipeline (1000) after them, and Hangfire
(1100) last so its dashboard is mapped after authentication is configured. Any `TaskFlow.*.dll` next
to the host is picked up the same way, which is how an extra module (another notification channel, an
importer) can be added without touching `Program.cs`.

Hosted services start in registration order. `DatabaseInitializer` is registered by the infrastructure
module, so migrations, seeding and the Hangfire schema are in place before the Hangfire server starts
polling.

## Tenancy

A workspace is a tenant. Every workspace-scoped entity implements `IWorkspaceScoped` and carries a
`WorkspaceId`; every query filters by the workspace in the route, and every child lookup filters by
both its own id and the workspace id. Access is resolved once per request:

1. `[WorkspacePermission]` / `[ProjectPermission]` attributes become authorization requirements.
2. `IAccessControl` loads the caller's membership (cached under `access:{workspace}:`) and, for project
   routes, the effective project role from the direct grant, team grants and visibility.
3. Not a member, or a private project the caller cannot see: `404`. Visible but not allowed: `403`.

`IsolationTests` call every route family with ids from another workspace and expect `404`.

## Request flow for creating a task

1. `ProjectsController.CreateTask` reads the optional `Idempotency-Key` header and sends a
   `CreateTaskCommand` through the mediator (logging and validation behaviors run first).
2. With a key, a transaction starts and inserts an `idempotency_records` row with
   `ON CONFLICT DO NOTHING`. A parallel request with the same key blocks on the unique index until the
   first transaction ends.
3. The task number is reserved with `UPDATE projects SET last_task_number = last_task_number + 1 ...
   RETURNING`, which also serializes creates in one project.
4. The task is appended to its column, the idempotency record gets the task id, and the transaction
   commits. Domain events (`TaskCreatedEvent`, `TaskAssignedEvent`) are published after the commit.
5. A request that lost the race reads the record: same body fingerprint returns the existing task with
   `Idempotent-Replayed: true`, a different body returns `422 idempotency_key_reused`.

## Concurrency

| Risk | Protection |
| --- | --- |
| Lost update on a task | `xmin` concurrency token; clients send `version`, stale ones get `409` |
| Two parallel moves or creates on one board computing the same position | Row lock on the project for the duration of the move or create |
| Two owners stepping down or leaving at the same time | Row lock on the workspace; owner count and the actor's role are re-read under the lock |
| Duplicate task on retry | Unique `(user_id, scope, key)` plus body fingerprint |
| Two tasks with the same number | Atomic `UPDATE ... RETURNING` on the project |
| Double reminder from overlapping job runs | Conditional update on `reminder_sent_at IS NULL`, in the same transaction that stores the notification |
| Two digests in one day | Digest skipped when one already exists since midnight UTC; the check and the inserts run under a transaction-scoped advisory lock |
| Refresh token used twice in parallel | Conditional revoke and the new token in one transaction; the loser is treated as reuse |
| Two managers demoted or removed at the same time | Row lock on the project; the manager count is re-read under the lock |
| Stale cache after a write | Event handlers remove keys by prefix after the commit |

## Authentication

Access tokens are HS256 JWTs with `sub`, `email`, `name`, `jti`, a security `stamp` and, for system
admins, a `role` claim. `OnTokenValidated` compares the stamp with the user's current stamp (cached,
invalidated by `UserSecurityChangedEvent`) and re-reads the active and system admin flags, so a password
change, sign-out everywhere, deactivation or revoked admin rights take effect on the next request
rather than when the token expires.

SignalR clients send the token in the `access_token` query string, which is only read for
`/hubs/notifications`. Hub methods take the user from the connection's principal, not from the HTTP
context, because with long polling a hub call can arrive on a different request.

A WebSocket outlives the request that authenticated it, so the hub keeps its own record of open
connections (`HubConnectionRegistry`: user, token stamp, joined workspaces and projects).
`HubSessionGuard` uses it in three places: `UserSecurityChangedEvent` closes the user's connections whose
stamp is no longer valid; membership, team and project access events take connections out of groups
they can no longer see; and a hub filter re-checks the session before every hub method. A background
sweep (`Realtime:RevalidateSeconds`) re-checks everything, for changes made through another instance.

The Hangfire dashboard cannot send a bearer header, so a system admin exchanges the access token for a
short-lived `HttpOnly`, `SameSite=Strict` cookie scoped to the dashboard path (`Secure` outside Development). The dashboard filter
validates it like a bearer token on every request, stamp and admin flag included.

## Refresh tokens

Refresh tokens are random 48-byte values stored as SHA-256 hashes and grouped in families. Rotation
revokes the old token with a conditional update and issues a new one in the same family. Presenting a
revoked token revokes the whole family, which signs out a stolen copy and the legitimate client alike;
the user signs in again.

## Positions on the board

Positions are doubles. Moving a card to index *i* takes the midpoint between its new neighbours. When
the gap falls below a threshold the column is renumbered with steps of 1024 in the same transaction.
Reads sort by position and then by id, so equal positions (which the lock prevents) would still give a
stable order.

## Audit and activity

They answer different questions. **Activity** is product data for users ("Sara moved WEB-5 to Review"),
written by the application where the intent is known. **Audit** is a technical record for admins,
written by `AuditInterceptor` for every insert, update and delete of `IAuditable` entities, in the same
`SaveChanges` call so it cannot be skipped by a service. Bulk `ExecuteUpdate` / `ExecuteDelete`
statements and database cascades bypass `SaveChanges` and are not recorded. Changed properties are stored as JSON with old
and new values; properties marked sensitive (`PasswordHash`, `TokenHash`, `SecurityStamp`) are
written as `***`.

## Caching

`ICacheBase` has `GetAsync(key, factory)`, `RemoveAsync` and `RemoveByPrefixAsync`. The memory
implementation keeps a key index for prefix removal and a per-key lock so a miss runs the factory once.
The Redis implementation scans keys under the instance prefix. Cache entries are only removed by event
handlers, never updated in place, so a failed write cannot leave a newer value in the cache than in the
database.

Redis calls have short client timeouts and a circuit breaker: after a failure the cache is bypassed for
a while and the factory runs against PostgreSQL. Removals skipped while the breaker is open mark the
cache as stale, and the whole instance prefix is cleared before Redis is used again. Domain event
handlers are isolated from each other by the mediator: a handler that throws is logged and the others
still run, so a cache or push failure after a commit never turns a saved change into an error response.

## Testing approach

Integration tests run the real host against a real PostgreSQL. Each test creates its own database
from the migrations and drops it with `DROP DATABASE ... WITH (FORCE)` when done; Npgsql pools are
cleared first. Test databases share a run prefix with a timestamp, and leftovers older than six hours
are dropped at the start of the next run, so a crashed run does not accumulate databases. Hangfire is
disabled except in the job tests, which run jobs directly and check the dashboard guard.
