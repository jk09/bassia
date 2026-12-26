# Refuse an import into an open line's subtree before anything lands

## Outcome

`bassia import` of several repositories either lands all of them or, when an open line owns a path it would write, none:
it is refused before the first landing, and the message names the line. The same command with free folders then works.

## Context

Left open by [bassia-f2515ea9](../bassia-f2515ea9/SPEC.md) ("Left as minor", and `journal-round-5.md`, "Rests",
item 2). `import -git a,b -prefix fresh8,ok/two -history` while a line owns `ok/` landed commits of `a` until the first
commit of `b` was refused. Part of `fresh8` stayed on mainline, and importing again was refused as "already exists".

`GitImporter` already checks before the first landing that the folders are free and that every machine can hold the
names. Lines own paths by context rules, not only whole folders: a line over `**/*.proto` owns a single file of an
imported repository, perhaps only in an old commit.

## Acceptance criteria

- [x] An import with a target folder inside an open line's subtree fails, names the line, and leaves mainline's seq as it
      was; no folder of the import exists and no import workspace is left open.
- [x] The same holds when a line owns only some files of a repository, also when only an older commit has them.
- [x] The same import with a free `-prefix` for the refused folder succeeds, the other folder unchanged.
- [x] Landings are refused for the same paths, with the same message, as before.
- [x] Existing tests and contracts pass.

## Approach

One rule, `ILineOwnership` (contracts LO-1 to LO-4), says which paths open lines own. Landing on mainline uses it as
before; an import asks it about every path of every commit it is about to land, after fetching and before it creates its
workspace.

## Decisions

- The check is on the paths to import, not on the names of the target folders: a folder check would miss lines with
  globs, and would refuse a folder of which a line owns no file. It therefore runs after the repositories are fetched.
- Not covered: a line opened while the import is running. The landing of the next commit into its subtree is still
  refused, half-way. Closing that would need an import that lands as one step.

## Progress

- [x] Reproduced with scenario tests that failed (seq 0 to 3, and 0 to 1)
- [x] Rule, contracts, properties
- [x] Import check, documentation
- [x] Validation

## Validation

`dotnet test Bassia.Core.PropertyTests` three times, `dotnet test Bassia.Tests` with contracts off and with
`BASSIA_CONTRACTS=1`, `dotnet test Bassia.Scenarios`.
