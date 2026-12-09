# Subtree lines: teams land into their own subtree, with read-only access to the rest

Status: done

## Outcome

A team that works on one subtree of the monorepo (say `api/`) gets a **subtree line**: a long-lived workspace whose
context-spec makes that subtree writable and the rest of the monorepo read-only. The team's workspaces and agentic runs
stack on the line and **land into it** - a compare-and-swap on the line's head, not on `main` - so their minor changes
neither wait for nor disturb mainline, and do not trigger reconciliation of every other open workspace. The line
**delivers** to mainline in batches, as one ordinary landing that touches only its subtree. Bassia Studio shows each
line, its subtree, its read-only paths, its own landing history, what is pending delivery, and the line a workspace
belongs to.

## Context

- Context-specs (`feat/done`, `docs/reference.md` "Context-specs") are Bassia's analogue of git sparse checkout: a
  workspace contains only the paths its rules select, the snapshot boundary refuses changes outside, and the rest of
  the tree is carried along unchanged. They are all-or-nothing: a path is either in context (visible *and* writable)
  or out of it (invisible). A team that writes `api/` but must read `libs/shared/` has to take `libs/shared/` in as
  writable.
- Landing is serialized per repository on the compare-and-swap of `main`; every landing advances the mainline seq and
  re-reconciles the open workspaces whose paths it moved. The design document lists this as an open risk: *"Mainline
  throughput. Landing is serialized per repository. If it becomes a bottleneck, partition by top-level path into
  independently landing sub-trees."* This feature is that partition, opt-in per subtree.
- Existing building blocks: stacked workspaces (`workspace create -on <w>`: lands after its parent, `sync` follows
  it), `workspace land -keep` (stays open on the new head), the per-workspace operation log, reconciled candidates
  (`rc/<workspace>`), leases, and Studio's workspace, history and conflict pages.
- Related records: Bassia Studio (`feat/active/bassia-681e8902`), scenario tests (`feat/active/bassia-fba9a64c`).

## Acceptance criteria

Read-only context rules

- [x] A context rule may be marked read-only (a leading `~`, e.g. `-context "api/,~libs/shared/,~*"`;
      `~` combines with globs, and `!` still excludes). Read-only paths are materialized (or lazily fetched) like
      in-context paths and are readable by agents.
- [x] A snapshot that finds a read-only path created, changed or deleted fails, names the paths and snapshots nothing
      - the same boundary as for paths outside the context, with a message saying the path is read-only. Touching a
      read-only file without changing its content is no change. Full and lazy folders behave the same. A spec change
      that makes a path the workspace changed read-only is refused, and so are Studio edits to read-only paths.
- [x] `workspace context` reports `writable` and `read_only` rules and counts (`paths_in_context`,
      `paths_read_only`); `BASSIA_CONTEXT` carries both. `.bassia.toml` profiles may contain `~` rules. Existing
      specs without `~` behave exactly as today.

Subtree lines

- [x] `bassia line create <name> -context <rules|@profile>` opens a
      line: a workspace of kind `line`, based on mainline's head, whose writable rules define its **subtree**. A line
      must have at least one writable rule and may not be the whole monorepo. Two open lines with overlapping writable
      subtrees are refused, naming the overlap (a mainline file both would own, or nested literal rules).
- [x] A workspace created `-on <line>` (or `agent start -on <line>`) inherits the line's context-spec by default and
      may only narrow its writable part (a writable rule outside the line's subtree is refused).
- [x] `workspace land` of a workspace stacked on a line lands **into the line**: the line's working commit advances by
      compare-and-swap of the line's head, planned against the line instead of mainline (a three-way merge with the
      conflict policies of `.bassia.toml`: `textmerge` merges, otherwise `needs-replay` or `conflict`; no semantic
      driver; strict read sets and required leases are checked). Outcomes are the existing ones (`landed`,
      `needs-replay`, ...) and the result names `target = "line:<name>"` and the line's own `line_seq`. Mainline's
      seq, `main` head and other workspaces' candidates are untouched.
- [x] The line keeps a linear, numbered history of these landings (`line log <name>`), each with its change id and
      intent, so delivery and git export can preserve them.
- [x] `bassia line deliver <name>` (and Studio's **Deliver**) lands the line's pending work on mainline as one landing
      that touches only its subtree, then keeps the line open on the new head. While a line is open, a mainline
      landing from a workspace not on that line that touches the line's subtree is `rejected`, naming the line
      (the line owns its subtree), so delivery never conflicts on its own paths.
- [x] `bassia line sync <name>` moves the line's read-only part to mainline's head; workspaces on the line see it on
      their next `sync`. Delivery merges mainline's moves itself and leaves the line on the new head, so there is no
      automatic sync on each landing. A read declared under `-strict -reads` is checked against the line's tree.
- [x] Automatic delivery: with `[lines] deliver_after_landings` or `deliver_after_minutes` set in `.bassia.toml`, a
      line with pending work is delivered once the threshold is reached; a delivery that fails is recorded on the line
      and shown, and the line keeps accepting landings.
- [x] `bassia line list|show|close` report every line: subtree, read-only rules, base seq, `line_seq`, landings
      pending delivery, open workspaces on it, last delivery. `line close` refuses while work is pending unless
      `-abandon`.
- [x] Git export emits each delivered line landing as its own git commit (same change id, intent and author), so
      history granularity is not lost by batching (with a `Bassia-Line:` trailer), followed by the delivery commit
      with `Bassia-Seq:`.

Bassia Studio

- [x] A **Lines** page lists the lines with their subtree, pending landings, open workspaces and last delivery, with
      **Create**; a line's page has **Deliver**, **Sync** and **Close**.
- [x] A line's page shows its subtree and read-only rules, its landing history, the diff pending delivery, and its
      workspaces; it refreshes on watch events for landings into the line.
- [x] The workspace page shows the line a workspace belongs to and its writable and read-only rules; the tree browser
      marks read-only and writable folders distinctly, and the conflict overview groups workspaces by the line they
      land into.

Compatibility and failure behaviour

- [x] Workspaces not on a line, and monorepos with no lines, behave exactly as today; existing records and stored
      context-specs need no migration beyond an added, nullable record field (and a schema migration on the server).
- [x] The core reaches line state only through its existing traits (the line is a workspace: its `ws/<id>` head and
      record, `IWorkspaceIndex` with a `kind` column, state migration 6); remote clones land and deliver through the
      server API (`POST /land`, `POST /lines/deliver`). Lines work in a local monorepo and on `bassia-server`.
- [x] Unit tests in `Bassia.Tests` and a `Lines` scenario in `Bassia.Scenarios` cover: read-only boundary, landing
      into a line without moving `main`, concurrent landings into two lines, delivery, ownership rejection, line sync,
      and export.

## Approach

1. **Read-only rules in `ContextSpec`.** Add a `ReadOnly` flag per rule (`~` prefix) and split the spec's predicate
   into `Contains` (visible: any non-excluded match) and `IsWritable` (last matching rule is writable). Checkout and
   lazy folders use `Contains`; the snapshot boundary uses `IsWritable`. Stored as the same rule strings, so the
   record format does not change.
2. **Lines as workspaces.** A line is a `WorkspaceRecord` with `Kind = "line"` (new nullable field) whose writable
   rules are its subtree. Its head is its workspace head; landings into it are operations in its own log with a `line_seq`, and each
   writes a commit (the child's commit with the line's merged tree, parent the line's previous working commit).
   `LandingService` gains a landing target: mainline (today) or a line. `LinePlanner` merges the child's change onto
   the line's tree (three-way, from the child's base) and CASes the line's head - no change to `main`, the path index,
   or mainline reconciliation. Children of a line get no mainline candidates; the conflict overview plans them
   against the line.
3. **Delivery** is an ordinary mainline landing of the line with `-keep`, plus the ownership check (subtree touched by
   a non-line workspace -> `rejected`) and a delivery record listing the line seqs it carried (for export and Studio).
4. **Line sync** rebases the line's working commit onto mainline's head; since only the line writes its subtree,
   the rebase changes only read-only paths and cannot conflict.
5. **CLI, server API, Studio.** `line` command group; `/api/v1/lines` endpoints mirroring the workspace endpoints;
   Studio Lines page, line page, and markers on the workspace page, tree and conflict overview.
6. **Docs.** `docs/reference.md`: read-only rules under Context-specs, a new "Subtree lines" section, the API and
   Studio sections.

## Decisions

- **Lines are special workspaces** (kind `line`), not a new first-class object: they reuse context-specs, stacking,
  the operation log, sync, reconciliation and Studio's workspace pages. Rejected: a separate line entity with its own
  registry and API (more surface for the same behaviour).
- **A line owns its subtree exclusively.** While it is open, a mainline landing from a workspace not on the line that
  touches the line's writable subtree is `rejected`, naming the line; delivery therefore never conflicts on its own
  paths. Rejected: advisory ownership resolved by conflict policy at delivery.
- **Delivery is manual, with optional automatic delivery**: `bassia line deliver` and Studio's **Deliver**, plus
  `.bassia.toml` `[lines] deliver_after_landings = <n>` and/or `deliver_after_minutes = <t>` (off by default), checked
  after each landing into a line (and by the server's background loop for the time threshold).
- **Read-only rules use a `~` prefix inside the context-spec** (`api/,~libs/shared/,~*`), so specs, profiles and stored
  records stay one list of strings. Rejected: a separate `-read` option and a second stored list.
- **Read-only files are not write-protected on disk.** The snapshot boundary enforces read-only; sync and context
  changes must rewrite those files, which a missing write permission would make fragile (and Windows has no matching
  mode bit).

## Progress

- [x] Spec agreed; open questions resolved.
- [x] Read-only context rules.
- [x] Lines: record, landing target, delivery, sync, ownership, automatic delivery (`LineTests`, 10 tests).
- [x] CLI (`line` group) and server API (`POST /lines/deliver`, `line-landed` watch event, delivery loop).
- [x] Studio: Lines and line pages, workspace, files, workspaces and conflicts markers (`StudioTests`).
- [x] Git export of delivered line landings (`GitInteropTests`).
- [x] Docs (`docs/reference.md`), unit tests, `Lines` scenarios (3).

## Validation

- `dotnet build Bassia.slnx`
- `dotnet test Bassia.Tests` with `BASSIA_TEST_POSTGRES` set (read-only boundary, line landing, delivery, ownership,
  sync, export).
- `dotnet test Bassia.Scenarios --filter Scenario=Lines`
- Manual: `/bassia-dev`, create a line in Studio, land two runs into it, check `main` did not move, deliver, check one
  mainline seq and the line page's history.
