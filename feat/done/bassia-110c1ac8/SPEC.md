# More loop contracts in Bassia.Core

## Outcome

Five more loops of `Bassia.Core` state their invariants and termination argument as loop contracts
(`ContractChecks.Loop()`, identifiers `LP-12` to `LP-24` in `docs/contracts.md`): the tree lookup and the tree
constructor's duplicate check, the merge walk of the tree diff, and the two walks back along mainline's operation log.
They are checked when `BASSIA_CONTRACTS` is on and never evaluated when it is off.

## Context

Continues `feat/done/bassia-5ca91b9a` (LP-1 to LP-11 on `Chunker.Split`, `PathNameRules.Ancestors` and
`LineDiff.Matches`). The owner asked (2026-12-15) to apply loop contracts to more Bassia loops.

The loops were chosen where a broken assumption would give a wrong answer or no answer:
- a binary search over an unsorted tree returns a wrong entry;
- a merge walk that stops advancing never ends;
- a mainline log whose seqs skip makes "mainline at seq" return the wrong landing;
- a mainline log that cycles walks forever.

Mainline seqs are contiguous: only `initialize` (seq 0) and a landing (`parent seq + 1`) write the `main` head, which
gives the walk-backs an exact variant.

## Acceptance criteria

- [x] AC1: `Tree.Find` carries LP-12 to LP-15:
      - the bounds stay in the entries;
      - entries below `low` sort before the name;
      - entries above `high` sort after it;
      - the variant is the size of the range left.
- [x] AC2: `Tree.Of` carries LP-16 and LP-17: the names checked so far are strictly increasing, and the variant is the
      entries left. `Tree.Find` and `Tree.Of` build no loop contract at all when checking is off (no allocation on the
      lookup path).
- [x] AC3: The merge walk of `Trees.DiffLevelAsync` carries LP-18 to LP-20:
      - both cursors stay in their lists;
      - the names consumed so far sort before the names still to come;
      - the variant is the entries left on both sides.
- [x] AC4: `Repository.MainAtSeqAsync`'s walk back carries LP-21 and LP-22: it never passes the seq asked for, and the
      variant is the seqs left.
- [x] AC5: `Repository.EnsureIndexedAsync`'s walk back carries LP-23 and LP-24: one pending state per seq walked, never
      below the indexed seq, and the variant is the seqs left.
- [x] AC6: `docs/contracts.md` lists LP-12 to LP-24. `Bassia.Core.PropertyTests` drives the new loops with checking on
      and passes on three runs.
- [x] AC7: `dotnet test Bassia.Tests` passes with checking off. With `BASSIA_CONTRACTS=1` it reports no violation
      other than the known ones in `docs/contracts.md`.

## Approach

- Same helper as before: `ContractChecks.Loop()`. A new `ContractChecks.LoopsChecked` lets hot paths skip building the
  contract: `Tree.Find` runs for every path name looked up.
- `Step()` goes right after the statements that change the loop's state. In the diff's merge walk that is before its
  `continue`.
- The ContractExpressions submodule moves to the current `main`. It adds the opt-in decidability analyzer (CCK0009);
  Bassia does not opt in, so nothing changes for it.

## Decisions

- Loop clauses stay *always* clauses: they read only local state, and the stores already serve the reads the walks make.
- The invariants that quantify over a range (`Tree.Find`, `Tree.Of`, the merge walk) cost O(n) per iteration with
  checking on. That is acceptable for a diagnostic mode, and they cost nothing with it off.

## Progress

- [x] Loop contracts on the five loops.
- [x] Property tests and catalog.
- [x] Validation.

## Validation

Results (2026-12-15):
- `dotnet test Bassia.Core.PropertyTests` passed all three runs (37 each).
- Sabotage check: flipping LP-13 and LP-21 made `Find_keeps_its_loop_contract` and
  `Mainline_walks_keep_their_loop_contracts` fail, so the properties do reach the clauses.
- `dotnet test Bassia.Tests` with checking off: 448 passed.
- `dotnet test Bassia.Tests` with `BASSIA_CONTRACTS=1`: 447 passed and 1 failed, the known OS-7 case.

Commands:

- `dotnet test Bassia.Core.PropertyTests` three times.
- `dotnet test Bassia.Tests` with checking off and with `BASSIA_CONTRACTS=1` (`BASSIA_TEST_POSTGRES` set).
