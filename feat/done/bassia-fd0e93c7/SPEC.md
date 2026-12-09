# Contexts page: every line's and workspace's context-spec, and where they overlap

Status: done

## Outcome

Bassia Studio gets a **Contexts** page that keeps track of every open line and every open workspace with a
context-spec in one place: what each may write, what it may only read, and how many of mainline's files that covers.
It shows where context-specs **overlap** on mainline's files, pair by pair: paths that both may write (they may
conflict when they land), paths one writes and the other only reads (the reader's view may go stale), paths a line owns
that a workspace off the line may write (mainline will reject that workspace's landing there), and paths two lines both
own. A path lookup answers "who may write or read this path". The command line reports the same with
`bassia workspace overlaps`.

## Context

- Subtree lines and read-only (`~`) rules (`feat/done/bassia-f4e993e8`) made context-specs the way teams divide the
  monorepo; Studio shows a line's or a workspace's spec on its own page, but nothing shows all of them together or
  where they collide. `LineService.CheckOverlapAsync` already refuses overlapping *lines* at creation, by mainline's
  files.
- Context-spec predicates: `ContextSpec.Contains`, `IsWritable`, `IsReadOnly`, `Owns`, `MayContainUnder`.
- `docs/reference.md` says everything Studio shows has a command.

## Acceptance criteria

- [x] A core `ContextOverview` computes, at mainline's head: one entry per open line and per open workspace (name,
      kind, line it is on, owner, writable and read-only rules, writable and read-only file counts on mainline), and
      the overlaps between every pair of narrowed specs: write/write and write/read file counts with up to 5 example
      paths each, and a kind: `lines` (two lines own the same files), `blocked` (a workspace not on a line may write
      files that line owns), `write` (both may write) or `read` (only one writes, the other reads).
- [x] A workspace and the line or workspace it is stacked on are not reported as overlapping (it inherits their spec);
      workspaces on the same line are. Workspaces whose spec is the whole monorepo are listed but left out of the
      overlaps (they would overlap everything); the page and the result say how many there are.
- [x] Studio's **Contexts** page (nav link, live refresh) shows the specs table, the overlaps table (kind badge, the
      two sides linked, counts, example paths) and a **path lookup** listing who may write and who may read a path.
- [x] `bassia workspace overlaps [-path <p>]` reports the same as TOML (`[[context]]`, `[[overlap]]`, and with
      `-path` `[[access]]`), with a `-human` table.
- [x] Unit tests cover the overlap kinds, the stacked-workspace exclusion and the path lookup; a Studio test renders the
      page; docs describe the page and the command.

## Approach

1. `Bassia.Core/Version/ContextOverview.cs`: list open workspaces (registry), read their states, enumerate mainline's
   files once (descending only where some narrowed spec may contain something), and classify each file per spec.
   Pairs are compared on those per-spec file sets.
2. CLI command `workspace overlaps` in `WorkspaceCommands`, declared in `CommandTable`.
3. Studio `Contexts.razor` over the core class; nav link after Lines; CSS badges for the kinds.
4. Docs: Studio section and command table in `docs/reference.md`.

## Decisions

- Overlap is measured on **mainline's files at its head**, like line creation's check: rules alone (globs, `!`, `~`)
  cannot be intersected reliably, and files are what landings collide on. Directories with nothing yet are not counted.
- Whole-monorepo workspaces are counted but not paired, so the overlap list stays about deliberate divisions.
- Parent/child pairs (a workspace and the line or workspace it stacks on) are not overlaps.

## Progress

- [x] Core overview and tests (`ContextOverviewTests`, 2).
- [x] CLI command `workspace overlaps` (`Lines` scenario `TheOverlapsReport_ListsEverySpec_AndWhereTheyCollide`).
- [x] Studio **Contexts** page (`StudioTests.Contexts_ListsEverySpec_AndTheirOverlaps`; checked by screenshot against a
      demo server with two lines, a line member and workspaces off the lines).
- [x] Docs (`docs/reference.md`: Subtree lines, Studio, command table).

## Validation

- `dotnet build Bassia.slnx`
- `dotnet test Bassia.Tests` with `BASSIA_TEST_POSTGRES` set.
- Manual: the page against a demo server with two lines and workspaces on and off them.
