# Loop invariants and variants in Bassia.Core

## Outcome

A few loops of `Bassia.Core` state their correctness and termination arguments as Eiffel loop contracts (loop
invariants and a loop variant, ContractCheck's `Dbc.Loop`), checked on every iteration when contract checking is on
(`BASSIA_CONTRACTS`) and never evaluated when it is off. Each clause carries an `LP-*` identifier in
`docs/contracts.md`.

## Context

ContractCheck (submodule `external/ContractExpressions`) gained loop contracts in
jk09/ContractExpressions#7 (spec `lantern-meadow-q7k2zp`): `Dbc.Loop().Invariant(…).Variant(…).Start()` before a loop
and `loop.Step()` at the end of each iteration, with `Dbc.Loop(bool check)` to switch one loop's checks, and tags on
invariants and variants. Bassia keeps contract checks off by default (`ContractChecks.Enabled`), so its loops follow
the same switch. The owner asked (2026-12-13) for the feature in the submodule, applied to its tests and to a few
cases in Bassia; the C# shape was left to the implementer.

## Acceptance criteria

- [x] AC1: `ContractChecks.Loop()` returns a ContractCheck loop contract that is checked exactly when
      `ContractChecks.Enabled` or `ContractChecks.Sequential` is on.
- [x] AC2: `Chunker.Split` (LP-1, LP-2), `PathNameRules.Ancestors` (LP-3, LP-4, LP-9) and the common prefix and suffix
      loops of `LineDiff.Matches` (LP-5 to LP-8, LP-10, LP-11) carry loop contracts whose tags start with their
      identifier; `docs/contracts.md` lists them.
- [x] AC3: With checking off (the default) the loops behave as before and `dotnet test Bassia.Tests` passes.
- [x] AC4: `Bassia.Core.PropertyTests` holds properties that drive the three loops with checking on
      (`LoopProperties`) and passes on three runs with fresh seeds.
- [x] AC5: `dotnet test Bassia.Tests` with `BASSIA_CONTRACTS=1` reports no contract violation other than the known
      ones in `docs/contracts.md`.
- [x] AC6: The submodule points at the merged `main` of jk09/ContractExpressions that contains loop contracts.

## Approach

`ContractChecks.Loop()` wraps `Dbc.Loop(Enabled || Sequential, …)` and forwards the caller's member, file and line.
The chosen loops are ones whose termination or bounds an earlier bug could break: a chunk cut of length 0 would make
`Split` loop forever (LP-2 catches it); the ancestors and the common prefix/suffix scans index arrays by a running
counter (LP-3, LP-5, LP-7 bound it). Loops are restructured minimally (`for` to `while` where `Step` must follow the
increment); per-byte hot loops (the gear hash in `Chunker.Cut`) get none.

## Decisions

- Loop clauses are *always* clauses (they read only local state), checked with `BASSIA_CONTRACTS=1`; the property tests
  turn them on through `Sequential`.
- Identifiers: one new area `LP` for all loops, since loops belong to no storage trait.

## Progress

- [x] ContractCheck loop contracts (submodule PR jk09/ContractExpressions#7).
- [x] `ContractChecks.Loop()` and the three loops.
- [x] Property tests and catalog.
- [x] Validation and submodule bump to the merged commit.

## Validation

- `dotnet test Bassia.Core.PropertyTests` three times.
- `dotnet test Bassia.Tests` with checking off and with `BASSIA_CONTRACTS=1` (`BASSIA_TEST_POSTGRES` set).
