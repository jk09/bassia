# `Bassia` - agentic monorepo

`Bassia` is my own version control implementation suited for 1. agentic development, 2. scalable monorepo support, 3. `git` compatibility (as an import and export format).

`main` is the client-server Bassia, following the design document
[Design: Cloud-Backed Version Control for Agentic Development](https://claude.ai/artifact/V2nkDzNs8XAsx1E9PpgwM7). The
earlier git-component Bassia (components, meta-repo, component graph) is deprecated and gone; git is only an import and
export format. State lives in cloud blob storage and PostgreSQL (trees included); SQLite is not used.

## Architecture

The monorepo is one tree versioned as immutable, content-addressed objects (chunks, trees, commits, operations, views)
in cloud blob storage. Users and agents never handle branches, tags or commits: each agentic run gets a *workspace*
over the monorepo (stacked on or cloned from other workspaces for branch-like work), its commits are implicit
snapshots, and workspaces *land* on the single trunk (mainline), which is linear and numbered by seq. Conflicts
follow per-path policies in the versioned `.bassia.toml`; the default re-runs the task on the new trunk (replay)
instead of merging text.

The version core (`Bassia.Core`) reaches storage only through its traits - `IObjectStore`, `IViewStore`, `IPathIndex`,
`ILeaseStore`, and the derived `IWorkspaceIndex` (the workspace registry) and `ITreeStore` - and may not reference an HTTP client, a cloud SDK or a database driver. The same core runs in a local
monorepo (a local-disk blob store standing in for S3, and a local PostgreSQL) and in `bassia-server` (state in PostgreSQL only); a clone of a server uses
remote implementations of the traits. See "Architecture" in `docs/reference.md`.

## Tech stack

.NET 10 / C#: the `bassia` command-line frontend (parsed with `System.CommandLine`; TOML results, `-human` Markdown), `bassia-server` (ASP.NET Core,
PostgreSQL, the local-disk blob store or S3 via the AWS SDK, OpenTelemetry metrics), a local PostgreSQL for local monorepos, and Bassia Studio (ASP.NET Core Blazor Server), the web UI over a server's API.
BLAKE3 (`Blake3` package) and canonical CBOR (`System.Formats.Cbor`) define object ids. A separately installed `git` is
needed only for `bassia import` and `bassia export`; weave's `weave-driver` is the default semantic merge driver.
The storage traits (registry and tree store included) and the path, lease and chunking rules carry Design-by-Contract clauses (ContractCheck, a git submodule
in `external/ContractExpressions`; catalog in `docs/contracts.md`): a changed guarantee changes its clause, and
`Bassia.Core.PropertyTests` (FsCheck) checks them.
Tests (xUnit) run without a network or a cloud account but need a local PostgreSQL (`BASSIA_TEST_POSTGRES`):
local monorepos, `bassia-server` and the tree store keep their state there.
`Bassia.Scenarios` drives the `bassia` command line by user scenario (trait `Scenario`) against a server on memory blobs
and PostgreSQL; its tests use only the documented CLI contract (see `Bassia.Scenarios/README.md`).

## Agentic workflow

### Specification first

Before each agentic run, create a specification and base all following work on it:

1. Run `./feat/new-feature.ps1` to create `feat/proposed/bassia-<id>/SPEC.md` from `feat/template.md` (see `feat/README.md`). If the request continues an existing feature record under `feat/`, update that record instead of creating a new one.
2. Fill in the specification from the request and the codebase: outcome, context, verifiable acceptance criteria, approach, and validation.
3. List any open questions that cannot be reasonably inferred from the request or the codebase, and ask the user to resolve them before implementing. Record the answers under **Decisions**.
4. Move the record to `feat/active/` when implementation starts, implement against its acceptance criteria, and keep its **Progress** and checkboxes current. Move it to `feat/done/` once every acceptance criterion is verified.

Do **not** create a specification for minor tasks that can be resolved quickly and pushed straight to `main` (e.g. typo fixes, small doc or instruction edits, one-line bug fixes, trivial tooling tweaks). Use `n/a` as the spec reference for those.

### Contracts and property tests

Every agentic run that changes code ships contracts and property tests with it, and checks that it breaks none of
the existing contracts. Follow the `dbc-property-tests` skill
(`external/ContractExpressions/.claude/skills/dbc-property-tests/SKILL.md`):

1. Add Design-by-Contract clauses for the behaviour the run adds or changes: `Dbc.Def` in the interface's
   `[ContractClassFor]` class, each message `<id>: <short spec>` with a new identifier (numbers are never reused). A
   concrete class gets an interface so its contracts can be checked. List each clause in `docs/contracts.md`.
2. Add FsCheck properties for those clauses to `Bassia.Core.PropertyTests`: single calls, and call sequences for
   stateful types.
3. Verify the change against the existing contracts. Run `dotnet test Bassia.Core.PropertyTests` three times (fresh
   seeds), and `dotnet test Bassia.Tests` once with checking off and once with `BASSIA_CONTRACTS=1`. With checking
   on, a failure other than the known ones (`docs/contracts.md`) is a violation.
4. Report every violation with its counterexample, and leave it failing until the user decides: fix the code, change
   the contract, or pin it as a known defect. Never weaken or delete a clause or an existing test to get green.

### Running it locally

To see a change running, start the dev stack with `/bassia-dev` (`pwsh scripts/bassia-local-cloud.ps1 dev-up`). It
builds `bassia-server` and Bassia Studio from the working tree and runs them in Docker on Azurite and PostgreSQL. Give
the user the Studio URL it prints (http://127.0.0.1:5280/ by default) as a link. Running it again after a change
rebuilds the stack and keeps its data.

### Pull request and auto-merge

Finish each spec-based agentic run with a pull request instead of pushing to `main`:

1. Commit on a feature branch (see **Commits**), push it, and open a pull request against `main` whose title is the commit subject and whose body links the specification.
2. Enable auto-merge on the pull request (merge commit), so it merges into `main` as soon as all of its checks pass. If auto-merge cannot be enabled, watch the pull request and merge it yourself once every check has passed.
3. Do not notify the user about a pull request that is progressing or merges cleanly. Notify the user only when:
    - a check fails, naming the failing check and its cause, or
    - the pull request has a merge conflict with `main`, naming the conflicting files.

   In both cases, leave the pull request unmerged until the failure or conflict is resolved.

### Commits

Commit the working tree after each agentic run (i.e. once the requested change is complete), using this commit message format:

```
feat|chore|fix|refactor(<area>): <short summary>

<spec reference>

<agentic run summary>
```

- Pick the single type that matches the change: 
    - `feat` for a new capability
    - `fix` for a bug fix
    - `refactor` for internal restructuring with no behavior change 
    - `chore` for everything else (docs, tooling, feature-record bookkeeping).
- `<area>` names the affected component or area (e.g. `setup`, `cli`, `docs`).
- `<short summary>` is a one-line summary of the changes
- `<spec reference>` points to the driving feature record, e.g. `bassia-d3226a2c/SPEC.md`, or `n/a` when there is none.
- `<agentic run summary>` recaps what the run did and validated. Preferably copy the agentic summary verbatim in Markdown format.
