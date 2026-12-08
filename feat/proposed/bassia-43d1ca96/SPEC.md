# Per-user tokens for bassia-server

Status: proposed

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

- [ ] An admin can issue a token for a user with a role (`reader`, `contributor`, `admin`, `service`), list tokens
      (id, user, role, label, created, last used, expiry, revoked; never the secret) and revoke one. The secret is shown
      once, at issue.
- [ ] The server stores only a hash of each token; the database and logs never hold a usable secret.
- [ ] A request with a valid, unexpired, unrevoked token is served as that token's user and role. A revoked or expired
      token gets the same JSON 401 as an unknown one, effective on the next request (no restart).
- [ ] The existing single token keeps working unchanged (`-token`, `<data>/token`, `-no-auth`); with no per-user tokens
      issued, behaviour and the CLI contract are exactly as today.
- [ ] Identity is enforced where the server takes changes: a workspace head advance is refused (403) when the
      operation's `Agent` or a newly created workspace's `Owner` is not the caller; a lease acquired by a caller is owned
      by the caller whatever the request body says; a landing is recorded under the caller.
- [ ] Roles: `reader` may only call read endpoints; `contributor` may change only workspaces and leases it owns;
      `admin` may change anyone's and manage tokens; `service` may act on behalf of a named user (see Decisions).
      Every refusal is a JSON 403 naming the missing permission.
- [ ] Studio and agent jobs keep working: Studio, holding a `service` token, acts as its signed-in person; a job
      started from Studio runs with a token that acts as the run's user.
- [ ] `bassia whoami` (or `config get user.id` against a server) reports the identity the server sees.
- [ ] Docs in `docs/reference.md` (server auth, token management, roles) and tests: issue/list/revoke, hashing,
      revocation without restart, each role's allowed and refused calls, forged `Agent`/`Owner` refused, the shared
      token's behaviour unchanged.

## Approach

- **Storage.** A `bassia_tokens` table in the server's PostgreSQL (through `SchemaMigrator`): id, user, role, label,
  hash (SHA-256 of the secret), created, last used, expires, revoked. Secrets are 32 random bytes, hex, prefixed with
  the token id (`bst_<id>_<secret>`) so lookup is by id and comparison stays constant-time on the hash.
- **Authentication.** `IsToken` becomes a lookup that yields a principal (user, role, token id), cached briefly with
  revocation honoured on the next request. The shared token maps to a built-in principal (see open question 2).
  The principal is attached to the request for the handlers.
- **Enforcement.** At the points the server already reads what clients send: `POST /heads/advance` (it already reads
  the operation to update the registry) checks `Operation.Agent` and, for a new workspace, `WorkspaceRecord.Owner`;
  `POST /leases/acquire` overwrites `Owner`; `POST /land` records the caller. Read endpoints need any valid token.
- **Acting on behalf.** A `service` token may send `X-Bassia-Act-As: <user>`; the request is then authorised and
  recorded as that user with that user's role, capped by the service token's own. Studio sends it for the signed-in
  person; Studio's run host issues or uses a token for the run's user for each job.
- **Management.** Admin endpoints under `/api/v1/tokens` and CLI commands (`bassia server token issue|list|revoke`),
  plus a server-side bootstrap (`bassia-server token issue -user <u> -role admin`) that works on the database directly,
  for the first admin.
- **Client.** No change to how a client presents a token (`server.token`, `BASSIA_SERVER_TOKEN`, `-token`). The
  client's `user.id` must match the token's user or its changes are refused; `bassia clone` sets `user.id` from the
  server's answer to a new `GET /api/v1/whoami`.

## Decisions

- Store hashes only; show a secret once. (Proposed.)
- Identity is enforced at head advance, lease acquire and land, not on every object upload: objects are
  content-addressed and harmless until a head points at them. (Proposed.)
- Not in scope: per-path or per-prefix permissions, OIDC/JWT validation on the API, rate limiting, TLS.

## Open questions

1. **Shared token after this lands.** Keep `-token` / `<data>/token` as a full-access built-in admin (simplest,
   compatible), downgrade it to bootstrap-only, or remove it once per-user tokens exist?
2. **Commit authors.** Enforce `Commit.Author.Agent` too (the server would walk new commits on each head advance), or
   only `Operation.Agent` and workspace `Owner`?
3. **Studio jobs.** For runs started from Studio, should Studio mint a short-lived token per run for the run's user,
   or pass its `service` token plus `X-Bassia-Act-As` into the job?
4. **Token lifetime.** Expiry required (with a default, e.g. 90 days), optional, or none?
5. **Roles.** Are `reader`, `contributor`, `admin`, `service` the right set, matching Studio's `Reader`/`Contributor`/
   `Admin`?

## Progress

- [ ] Open questions resolved and recorded under Decisions.
- [ ] Token store, hashing and management (server, CLI, bootstrap).
- [ ] Principal-based authentication; shared token compatibility.
- [ ] Enforcement at head advance, leases and land; roles.
- [ ] Studio and agent jobs on service tokens.
- [ ] Docs and tests.

## Validation

- `dotnet test Bassia.Tests --filter "FullyQualifiedName~ServerAuth"` (extended) with `BASSIA_TEST_POSTGRES` set.
- `dotnet test Bassia.Tests --filter "FullyQualifiedName~Studio"` for Studio acting on behalf of a person.
- `dotnet test Bassia.Scenarios` to confirm the CLI contract is unchanged with only the shared token.
- Manual: issue two contributor tokens, clone with each, confirm one cannot advance or land the other's workspace and
  that a forged `BASSIA_USER` is refused; revoke one and confirm its next call is a 401.
