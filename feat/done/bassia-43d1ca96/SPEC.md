# Per-user tokens for bassia-server

Status: done

## Outcome

Each person and each automated client of a `bassia-server` has a token of their own. The server knows who is calling,
records that identity on what they change instead of trusting the name the client claims, enforces a role per token,
and lets an admin issue, list and revoke a token without touching anyone else's.

## Context

Today the server accepts exactly one bearer token (`-token`, or one generated into `<data>/token`), compared in
`ServerApp.IsToken`. Everyone who holds it has full API access and is indistinguishable. Identity is self-declared on
the client (`BASSIA_USER`, `user.id`, else the login name) and travels inside client-built objects: `Operation.Agent`,
`Commit.Author.Agent`, `WorkspaceRecord.Owner`, and the lease request's `Owner`. The server never checks it.

`bassia-edb66a7f` (closed by default) chose one shared token and left per-person identity to Studio's Entra ID sign-in.
That covers browser users only: CLI clients, agent jobs (`BASSIA_JOB_TOKEN`) and Studio itself all share the one
token, so revoking one person means rotating it for everyone, and the server's record of who did what can be forged.
This record reverses that part of `bassia-edb66a7f` for the API; Studio's sign-in (`bassia-681e8902`) stays.

The deprecated component-based server (`bassia-f245cd5f`, `bassia-d3c6cfe4`) had users and grants; nothing of it
survives on `main`, and this record does not revive its per-component permissions.

## Acceptance criteria

- [x] An admin can issue a token for a user with a role (`reader`, `contributor`, `admin`, `service`), list tokens
      (id, user, role, label, created, last used, expiry, revoked; never the secret) and revoke one. The secret is shown
      once, at issue.
- [x] The server stores only a hash of each token; the database and logs never hold a usable secret.
- [x] A request with a valid, unexpired, unrevoked token is served as that token's user and role. A revoked or expired
      token gets the same JSON 401 as an unknown one, without a restart: at once on the node that revoked it, and on
      every other node as soon as it hears the revocation (well within the five seconds a node caches a token).
- [x] The existing single token keeps working unchanged (`-token`, `<data>/token`, `-no-auth`); with no per-user tokens
      issued, behaviour and the CLI contract are exactly as today.
- [x] Identity is enforced where the server takes changes: a workspace head advance is refused (403) when a newly
      created workspace's `Owner` is not the caller, when the workspace is someone else's (unless an admin), or when
      the operation's `Agent` is neither the caller nor the coding agent of a run in the workspace; a lease (held for a
      workspace) may be taken, renewed or released only for a workspace the caller owns; a landing is recorded under the
      caller or the coding agent of the workspace's run.
- [x] Roles: `reader` may only call read endpoints; `contributor` may change only workspaces and leases it owns;
      `admin` may change anyone's and manage tokens; `service` may act on behalf of a named user (see Decisions).
      Every refusal is a JSON 403 naming the missing permission.
- [x] Studio and agent jobs keep working: Studio, holding a `service` token, acts as its signed-in person; a job
      started from Studio runs with a token that acts as the run's user.
- [x] `bassia whoami` reports the identity the server sees, and whether the clone's `user.id` matches it.
- [x] Docs in `docs/reference.md` (server auth, token management, roles) and tests: issue/list/revoke, hashing,
      revocation without restart, each role's allowed and refused calls, forged `Agent`/`Owner` refused, the shared
      token's behaviour unchanged.

## Approach

- **Storage.** A `bassia_tokens` table in the server's PostgreSQL (through `SchemaMigrator`): id, user, role, label,
  hash (SHA-256 of the secret), created, last used, expires, revoked. Secrets are 32 random bytes, hex, prefixed with
  the token id (`bst_<id>_<secret>`) so lookup is by id and comparison stays constant-time on the hash.
- **Authentication.** `IsToken` becomes a lookup that yields a principal (user, role, token id), cached briefly with
  revocation honoured on the next request. The shared token maps to a built-in admin principal.
  The principal is attached to the request for the handlers.
- **Enforcement.** At the points the server already reads what clients send: `POST /heads/advance` (it already reads
  the operation to update the registry) checks `Operation.Agent` and, for a new workspace, `WorkspaceRecord.Owner`;
  `POST /leases/acquire|renew|release` check that the lease's workspace is the caller's; `POST /land` checks the
  workspace and records the caller. Read endpoints need any valid token.
- **Acting on behalf.** A `service` token may send `X-Bassia-Act-As: <user>`; the request is then authorised and
  recorded as that user with that user's role, capped by the service token's own. Studio sends it for the signed-in
  person; Studio's run host issues or uses a token for the run's user for each job.
- **Management.** Admin endpoints under `/api/v1/tokens` and CLI commands (`bassia token issue|list|revoke`),
  plus a server-side bootstrap (`bassia-server token issue -user <u> -role admin`) that works on the database directly,
  for the first admin.
- **Client.** No change to how a client presents a token (`server.token`, `BASSIA_SERVER_TOKEN`, `-token`). The
  client's `user.id` must match the token's user or its changes are refused; `bassia clone` sets `user.id` from the
  server's answer to a new `GET /api/v1/whoami`.

## Decisions

- Store hashes only; show a secret once.
- Identity is enforced at head advance, lease acquire and land, not on every object upload: objects are
  content-addressed and harmless until a head points at them.
- The shared token (`-token`, `<data>/token`) stays, as a built-in full-access admin principal named `server`: nothing
  that uses it today breaks; it can be retired later. (User decision.)
- Commit authors (`Commit.Author.Agent`) are not checked; only `Operation.Agent` and a new workspace's `Owner` are,
  which the server already reads on head advance. (User decision.)
- Runs started from Studio get a short-lived token minted for the run's user, revoked when the run ends; Studio's own
  `service` token never goes into a job. (User decision.)
- Expiry is optional per token; issuing defaults it to 90 days (`-expires-days 0` for none). (User decision.)
- Roles: `reader`, `contributor`, `admin`, `service`, matching Studio's `Reader`/`Contributor`/`Admin` plus a role for
  Studio itself. (User decision.)
- An operation's `agent` names the coding agent inside an agentic run (`claude`, or a command), not its person, so
  "the agent is the caller" would refuse every run made with a per-user token. The agent may also be the coding agent
  of a run in the workspace (the run the workspace records, or the author of its working commit when a run made it),
  and a landing keeps such an agent. The person is the workspace's owner, enforced strictly: a workspace is created as
  its owner, never handed over, and changed or landed only by its owner or an admin. A client could name a made-up
  run agent in its own workspace; that cannot change whose workspace it is. (Found in implementation.)
- Leases are held for workspaces (their `owner` is a workspace id), so the server checks the lease's workspace's owner
  instead of overwriting the lease's owner, as the draft said.
- The CLI group is `bassia token`, beside `bassia lease`, rather than `bassia server token`: the CLI has no nested groups.
- Revocations reach other nodes on a PostgreSQL notification channel (`tokens`); each node caches a looked-up token for
  five seconds at most, so a lost notification still takes effect within seconds.
- A `service` token without `X-Bassia-Act-As` acts as itself with admin rights; acting for someone, it has their role
  and may not manage tokens. A service issues only non-service tokens that expire within a day, and revokes only those
  it issued. The shared token ignores `X-Bassia-Act-As`.
- Studio sends `X-Bassia-Act-As` only when its own token is a service token (it asks `GET /whoami` when it connects),
  so a Studio on the shared token works as before.
- Not in scope: per-path or per-prefix permissions, OIDC/JWT validation on the API, rate limiting, TLS.

## Progress

- [x] Open questions resolved and recorded under Decisions.
- [x] Token store, hashing and management (server API, `bassia token`, `bassia-server token` bootstrap).
- [x] Principal-based authentication; shared token compatibility.
- [x] Enforcement at head advance (including name reservations), leases and land; roles.
- [x] Studio and agent jobs on service tokens.
- [x] Docs and tests: 418 unit tests and 81 scenarios pass (4 scenarios skip for want of FUSE, the weave driver or
      the Claude CLI here, as before).
- Not done here: `deploy/azure` still gives Studio the shared token; switching it to a service token is a deployment
  change for a follow-up.

## Validation

With `BASSIA_TEST_POSTGRES` set:

- `dotnet test Bassia.Tests --filter "FullyQualifiedName~ServerTokenTests|FullyQualifiedName~ServerAuthTests"`: issue,
  list and revoke; hashes only; revocation through the API and on the database (heard by a running server); expiry;
  each role's allowed and refused calls; forged owners and agents refused; a run's coding agent accepted in the
  owner's workspace; admins acting as themselves; service tokens acting for people and issuing run tokens; the shared
  token unchanged.
- `dotnet test Bassia.Tests --filter "FullyQualifiedName~StudioServiceTokenTests"`: Studio on a service token records
  changes as the person acting, a Studio reader is a reader on the server, and a real local run gets its user's own
  day-long token, revoked when it ends.
- `dotnet test Bassia.Scenarios --filter Scenario=Tokens`: the CLI end to end - `bassia token issue|list|revoke`,
  `bassia clone -token` setting `user.id`, `bassia whoami`, a clone claiming another user refused, a revoked token refused.
- `dotnet test Bassia.Tests` and `dotnet test Bassia.Scenarios`: everything else unchanged with the shared token.
