# Bassia

**A client-server monorepo for fleets of coding agents: a workspace per run, one trunk to land on.**

Bassia is version control built for agents that rewrite whole files and directories in parallel. There are no
branches, tags or commits to manage: every agentic run gets its own **workspace** over the monorepo, in the client it
runs on, its work is
snapshotted implicitly, and you watch whether each workspace can **land** on the single trunk. When two agents rewrote
the same file, Bassia does not merge text nobody reviewed: it re-runs the later task on the new trunk.

![Bassia Studio's overview: open workspaces and the latest landings](docs/images/studio-overview.png)

- **[Workspaces instead of branches](#workspaces-instead-of-branches)**: one per run, stacked or cloned when work
  builds on work; commits are implicit.
- **[Landing is the only contention](#landing-is-the-only-contention)**: only the paths a workspace touched are
  compared with the trunk; disjoint work lands without any merge.
- **[Replay, not merge](#replay-not-merge)**: a conflict re-runs the task on the new trunk with the same change id;
  text, semantic and stored-conflict policies are there where you want them.
- **[Cheap rewrites, lazy reads](#cheap-rewrites-lazy-reads)**: content-defined chunks in cloud blob storage; status
  and listings come from hashes and metadata, file bytes only when something reads them.
- **[Client-server, testable on a laptop](#client-server-testable-on-a-laptop)**: the same core runs in a local
  monorepo and in `bassia-server`; a local-disk blob store, or Azurite and PostgreSQL, stand in for the cloud
  ([the local workflow](#the-local-workflow-a-server-on-emulated-cloud-storage-agents-on-several-clients)).
- **[A web client in the cloud](#a-web-client-in-the-cloud)** and **[a CLI made for agents](#a-cli-made-for-agents)**.
- **[Bring your git repositories](#bring-your-git-repositories)**: import several at once, export the trunk back.

The design behind it: [Design: Cloud-Backed Version Control for Agentic Development](https://claude.ai/artifact/V2nkDzNs8XAsx1E9PpgwM7).
The whole guide: [docs/reference.md](docs/reference.md).

**Terms used throughout:**
- **server**: `bassia-server`, which holds the monorepo (objects in blob storage, heads in a database).
- **client**: a folder connected to a server by `bassia clone`, such as `D:\clients\a`. It holds `.bassia/` (the
  settings, run logs and the cache of objects it has fetched) and the workspaces made in it. `bassia init` makes a
  **local monorepo** instead: a client with its own storage and no server.
- **workspace**: always the unit of work. Each workspace is made in a client, by `bassia workspace create` or for each
  `bassia agent start`, in `<client>/workspaces/<name>`. It has a record on the server: its base, its work and its run.
- **mainline**: the trunk that workspaces land on, numbered by seq.

## The local workflow: a server on emulated cloud storage, agents on several clients

Everything below runs on one machine. Azurite and PostgreSQL stand in for Azure Blob Storage and Azure Database for
PostgreSQL, so nothing needs a cloud account. Run the commands from a checkout of this repository, in PowerShell 7.
Each step has a Claude Code skill that does the same.

1. **Install `bassia`**: `pwsh scripts/bassia-versions.ps1 install HEAD` builds and installs this checkout's version, the
   one this README describes. `/bassia-install` picks the latest release tag, which can be older (it says by how much).
2. **Start the containers**: `/bassia-local-cloud up`. Docker is used when it runs, local Node.js and PostgreSQL
   otherwise.

   ```powershell
   pwsh scripts/bassia-local-cloud.ps1 up
   ```

3. **Start the server and import repositories**: `/bassia-cloud-server <urls> history`. The server runs at
   http://127.0.0.1:8080 (a Web API; Bassia Studio is its web UI) and keeps running after the terminal closes. The import goes through a
   first client. The server needs a token: it generates one, which
   `pwsh scripts/bassia-local-cloud.ps1 server-token` prints, for clients and Studio.

   ```powershell
   pwsh scripts/bassia-local-cloud.ps1 import -Git https://github.com/acme/api.git,https://github.com/acme/web.git -History -Clone D:\clients\setup
   ```

4. **Connect more clients**, one per machine, agent pool or task area:

   ```powershell
   $token = pwsh scripts/bassia-local-cloud.ps1 server-token
   bassia clone -from http://127.0.0.1:8080 -path D:\clients\a -token $token
   bassia clone -from http://127.0.0.1:8080 -path D:\clients\b -token $token
   ```

   On Windows, put the clients on a [Dev Drive](https://learn.microsoft.com/en-us/windows/dev-drive/), as here. A
   client then creates its workspaces by block cloning from its own cache: each file's content is stored once and
   shared copy-on-write, so a new workspace costs metadata, not bytes. `bassia devdrive status -path D:\clients\a`
   tells whether a folder qualifies.
5. **Open Studio** on the same server (optional):

   ```powershell
   dotnet run --project Bassia.Studio -- -server http://127.0.0.1:8080 -token $token -run-host local   # http://127.0.0.1:5280/
   ```

6. **Run agents in the clients.** Each run gets its own workspace in that client, landed when it succeeds. A
   workspace's context-spec (`-context`) chooses which part of the monorepo it contains, so the agent sees and changes
   only that and the client fetches and caches only that: here, profiles defined in the monorepo's `.bassia.toml`
   ([context-specs](docs/reference.md#context-specs-what-a-workspace-contains)).

   ```powershell
   bassia -C D:\clients\a agent start -context "@api" -land -prompt "add multiply() to the calculator, with a test; run the tests"
   bassia -C D:\clients\b agent start -context "@web" -land -detach -prompt "add a farewell page, with a test; run the tests"
   ```

   To let Claude Code also build and run tests, allow the commands, and keep `-p` last:

   ```powershell
   bassia -C D:\clients\a config set -key agent.command -value 'claude --permission-mode acceptEdits --allowedTools "Bash(dotnet:*)" -p'
   ```

7. **Follow and synchronize.** A client has no push or pull: mainline and workspaces live on the server, and every
   client sees each landing at once. Use these commands to follow runs and land work:
   - `bassia -C D:\clients\b agent list` lists the client's runs.
   - `bassia -C D:\clients\b workspace list -all` lists every workspace, from all clients.
   - `workspace check <workspace>` and `workspace land <workspace>` land work that didn't land on its own.
   - `workspace sync <workspace>` moves an open workspace onto the newest mainline.
   - `agent replay <workspace> -land` re-runs a task whose files another landing changed first.
8. **Stop**: `pwsh scripts/bassia-local-cloud.ps1 down` stops the server and the containers and keeps their data.
   `server-reset` empties the monorepo, and `down -Purge` deletes everything.

### The dev stack: everything in containers, Studio one click away

To see this checkout's changes in Bassia Studio, one command builds `bassia-server` and Studio from the checkout and runs
them in Docker next to Azurite and PostgreSQL. It waits until all of them are healthy, then prints the Studio URL and
opens it (`/bassia-dev` in Claude Code):

```powershell
pwsh scripts/bassia-local-cloud.ps1 dev-up      # Studio at http://127.0.0.1:5280/, the server API at http://127.0.0.1:8180
pwsh scripts/bassia-local-cloud.ps1 dev-up      # after a change: rebuilds, recreates only what changed, keeps the data
pwsh scripts/bassia-local-cloud.ps1 dev-up -Runs  # Studio can start agentic runs too: Claude Code, with $env:ANTHROPIC_API_KEY
pwsh scripts/bassia-local-cloud.ps1 dev-down    # stop (-Purge also deletes the data); dev-status, dev-token, dev-logs
```

It also prints the `bassia clone` line, with its token, to connect clients to it. This stack is separate from the
workflow above, so both can run at once.

## Workspaces instead of branches

```sh
bassia clone -from http://127.0.0.1:8080 -path ~/acme && cd ~/acme  # a client (or: bassia init, a local monorepo)
bassia workspace create fix-login -intent "fix the login redirect"   # a workspace: a folder holding the trunk's newest tree
$EDITOR workspaces/fix-login/src/auth/login.ts                        # any tool, any agent
bassia workspace status fix-login                                     # snapshotted on the way: no add, no commit
bassia workspace create fix-login-tests -on fix-login                 # stacked: starts from fix-login's work, lands after it
bassia workspace clone -from fix-login -name fix-login-alt            # the same work as a new change: try another way
```

On Windows, keep the client on a [Dev Drive](https://learn.microsoft.com/en-us/windows/dev-drive/) and its workspaces
are created by block cloning: each file's content is stored once and every workspace of the client shares it
copy-on-write, so a new workspace over a large monorepo costs metadata, not bytes (`bassia devdrive status` tells
whether a folder qualifies). A context-spec (`-context api/,docs/` or `-context @profile`) keeps a workspace to the
part of the monorepo its task needs: the agent sees and changes only that, and the client fetches and caches only that.

Every mutation is an operation in the workspace's own log, so `workspace undo` and `workspace restore -op <n>` recover
any earlier state, and an abandoned run is never lost. Workspaces never contend with each other, however many agents
snapshot at once.

![Workspaces in Bassia Studio: open ones, with their base and intent](docs/images/studio-workspaces.png)

## Landing is the only contention

```sh
bassia workspace check fix-login        # would-land, or why not: the paths and what their policy does
bassia workspace land fix-login         # the next seq on the trunk, keeping the change id
bassia mainline log                     # one linear history, numbered by seq
```

A landing compares only the paths the workspace touched with the trunk since the workspace's base: paths nobody else
changed are taken as they are, equal results are accepted, and the commit lands by compare-and-swap. Losing a race
costs only those paths again. Leases (`bassia lease acquire src/Billing`) hold a prefix for a run with fencing tokens,
so a stalled agent cannot overwrite its successor; `.bassia.toml` can require them where it matters.

## Replay, not merge

When two agents rewrote the same file, a textual merge yields plausible but unreviewed code. The default policy is
**replay**: the landing is refused with the paths and the new trunk, and

```sh
bassia agent replay add-request-logging -land
```

runs the same task (prompt, agent, model, recorded with the change) again on the new trunk, in a new workspace that
keeps the change id. Per path glob, `.bassia.toml` can choose `textmerge` (line-based, while both sides stay similar),
`semantic` (weave's language-aware merge, landed only after your validation command passes) or `conflict` (stored
with markers in the workspace to resolve by hand).

![Conflicts in Bassia Studio: workspaces that cannot land now, overlapping paths and hot paths](docs/images/studio-conflicts.png)

## Cheap rewrites, lazy reads

Every object is immutable and content-addressed (BLAKE3 over canonical CBOR). Files are cut into content-defined
chunks, so a rewrite that keeps part of a file uploads only the new part, after asking which chunks the server already
has. Comparing two trees skips every subtree with an equal id, tree entries carry size and kind, and a workspace
re-hashes only files whose size or time changed - so status, listings and diff statistics never read file content.
Diffs are derived, never stored; a file that shares little with its old version is reviewed as rewritten, side by
side, instead of as a wall of hunks.

## Client-server, testable on a laptop

`bassia-server` and `bassia-studio` are published from a checkout (`dotnet publish Bassia.Server -c Release -o <folder>`,
`dotnet publish Bassia.Studio -c Release -o <folder>`) or built as images (`deploy/docker/{server,studio}.Dockerfile`).

```sh
bassia-server -data /srv/bassia -postgres "<connection string>" -url http://0.0.0.0:8080 -token <token>          # blobs on local disk; without -token it generates one in <data>/token
bassia-server -data /srv/bassia -postgres "<connection string>" -storage s3 -bucket acme-bassia -token <token>   # blobs on S3
bassia-server -data /srv/bassia -postgres "<connection string>" -storage azure -azure-url https://acme.blob.core.windows.net/bassia
bassia-server token issue -postgres "<connection string>" -user ops -role admin       # the first admin's own token
bassia token issue -user alice -role contributor                                        # (as an admin) a token for each person or client
bassia clone -from http://bassia.example.com:8080 -path ~/acme -token <token>         # a client
```

Each person and client can have a token of their own, with a role (reader, contributor, admin, or service for Studio):
the server records them as the owner and agent of what they change and refuses changes made in anyone else's name.
The server's own token still works as before. See "Bassia server" in [`docs/reference.md`](docs/reference.md).

The version core reaches storage only through a few small interfaces - objects, heads, the path index, leases, the workspace registry and trees - so
the same core runs in a local monorepo (`bassia init`: a local-disk blob container and a local PostgreSQL) and in `bassia-server`
(the local-disk blob container, S3 or Azure Blob Storage; its state always in PostgreSQL, such as Azure Database for PostgreSQL). A client talks to the server and
caches every object it reads, in batches, for all its workspaces. Large chunks travel between
clients and blob storage on signed URLs; the server never proxies file bytes. Every test runs without a cloud account; the server's tests need a local PostgreSQL (`BASSIA_TEST_POSTGRES`).

## A web client in the cloud

Bassia Studio (`bassia-studio`) is the web counterpart of a desktop VCS client, deployed next to `bassia-server`:
browse the depot at any seq with per-file history, read the mainline log with unified or side-by-side diffs, create
and stack workspaces, edit files in the browser, land, resolve conflicts and hold leases, and start agentic runs that
execute as cloud jobs (Azure Container Apps) with their output streamed live - stop, land or replay them from the page.
People sign in with Microsoft Entra ID; pages follow the monorepo live. `deploy/azure` deploys the server, Studio and the
run job to Azure with Terraform in one command (feature record `bassia-681e8902`).

![Overview: open workspaces and the latest landings.](docs/images/studio-overview.png)
*Overview: open workspaces and the latest landings.*

![Depot browser: mainline's tree at any seq, and a file's content.](docs/images/studio-depot.png)
*Depot browser: mainline's tree at any seq, and a file's content.*

![A file's history: the landings that changed it.](docs/images/studio-file-history.png)
*A file's history: the landings that changed it.*

![Mainline log, by seq.](docs/images/studio-log.png)
*Mainline log, by seq.*

![A landing's commit, intent and unified diff.](docs/images/studio-landing-diff.png)
*A landing's commit, intent and unified diff.*

![The same diff, side by side.](docs/images/studio-diff-side-by-side.png)
*The same diff, side by side.*

![Workspaces: open ones, with their base and intent.](docs/images/studio-workspaces.png)
*Workspaces: open ones, with their base and intent.*

![A workspace: Check, Land, Sync, Undo, Describe, stored conflicts, changes and the operation log with Restore.](docs/images/studio-workspace.png)
*A workspace: Check, Land, Sync, Undo, Describe, stored conflicts, changes and the operation log with Restore.*

![Resolving a stored conflict by editing the merged text.](docs/images/studio-conflict-editor.png)
*Resolving a stored conflict by editing the merged text.*

![A workspace's files: browse, edit, add, rename and delete in the browser.](docs/images/studio-workspace-files.png)
*A workspace's files: browse, edit, add, rename and delete in the browser.*

![Conflicts: workspaces that cannot land now, overlapping paths and hot paths.](docs/images/studio-conflicts.png)
*Conflicts: workspaces that cannot land now, overlapping paths and hot paths.*

![Leases: live leases, acquire and release.](docs/images/studio-leases.png)
*Leases: live leases, acquire and release.*

![Agentic runs, with their status.](docs/images/studio-runs.png)
*Agentic runs, with their status.*

![Starting a run: prompt or command, workspace, leases and land-when-done.](docs/images/studio-new-run.png)
*Starting a run: prompt or command, workspace, leases and land-when-done.*

![A run's page: live output, Stop, Land, Replay and Discard.](docs/images/studio-run.png)
*A run's page: live output, Stop, Land, Replay and Discard.*

## A CLI made for agents

Every command answers in TOML (`-human` for Markdown), with exit codes 0, 1 and 2. `bassia help -all` teaches an agent
the whole CLI in one call. Agentic runs are built in:

```sh
bassia agent start -prompt "paginate the list endpoint" -land -detach   # a workspace of its own in this client, landed when it succeeds
bassia agent list                                                       # live, succeeded, failed, lost
bassia agent logs paginate-the-list-endpoint-4f2a91 -tail 20
```

## Bring your git repositories

```sh
bassia import -git https://github.com/acme/api.git,https://github.com/acme/web.git -history
bassia export -git ../acme-mirror                                       # the trunk as git history, incrementally
```

Each repository goes into its own top-level folder, as a baseline or with its history interleaved by commit time; each
imported commit lands like any agent's work. The export writes one git commit per landing with a `Change-Id:` trailer.

## Install, build, test

Ask Claude Code to `/bassia-install` in a checkout of this repository, or build it yourself with the .NET 10 SDK:

```sh
git submodule update --init   # external/ContractExpressions, which the build needs
dotnet build
dotnet test
dotnet test Bassia.Scenarios --filter Scenario=AgentRuns   # one user scenario, driven through the CLI
dotnet run --project Bassia -- help
```

See [docs/reference.md](docs/reference.md) for installing side by side, the server, the policy file, every command,
the architecture and the tests.
