# Design-by-Contract for the storage traits and rule classes

## Outcome

The behaviour that `docs/reference.md` and the trait docstrings specify for Bassia's storage traits and rule classes is
written down as runtime-checked contracts (`System.Diagnostics.Contracts` clauses checked by ContractCheck's
`DispatchProxy`). Each clause carries a stable identifier (`VS-2`, `LR-4`, ...) and a short spec text, so a violation
names the rule it broke. FsCheck property tests (ContractCheck.FsCheck) use the contracts as their oracle and run in
CI. Production code reaches the rule classes through interfaces and can turn on contract checking with
`BASSIA_CONTRACTS=1`.

## Context

The traits (`IObjectStore`, `IViewStore`, `IPathIndex`, `ILeaseStore`, `IObjectStoreMaintenance`) and the rule
classes (`LeaseRules`, `PathNames`, `Chunker`) carry the guarantees everything else relies on: content addressing,
compare-and-swap heads, versions by seq, hierarchical leases with fencing tokens, canonical paths, content-defined
chunk bounds. Today those guarantees live in prose and in example-based tests (`StoreContractTests`,
`PathIndexContract`). ContractCheck (jk09/ContractExpressions) checks such contracts at run time on interface calls
and turns them into property tests; it is not on nuget.org yet.

## Acceptance criteria

- [x] AC1: Every clause of the contract catalog (`docs/contracts.md`) is defined with `Dbc.Def` in a
      `[ContractClassFor]` class next to its interface, and its message starts with its identifier, e.g.
      `"VS-2: a successful swap moves the head to next"`.
- [x] AC2: `LeaseRules`, `PathNames` and `Chunker` are reached through new interfaces (`ILeaseRules`, `IPathNames`,
      `IChunker`) with instance implementations; the static `LeaseRules` and `PathNames` keep their API and forward to
      the (possibly checked) instance, so callers do not change.
- [x] AC3: `ContractChecks.Wrap<T>` returns a ContractCheck proxy when `BASSIA_CONTRACTS=1` (or
      `ContractChecks.Enabled = true`) and the target itself otherwise; `Repository` wraps the four stores and
      `ObjectAccess` the chunker. Capability probes (`IObjectBatchWriter`, `IObjectPrefetcher`, ...) still find the
      wrapped store's capabilities.
- [x] AC4: With checking off (the default) behaviour and the existing test results are unchanged.
- [x] AC5: `Bassia.Core.PropertyTests` holds FsCheck properties for every contract interface - single calls and call
      sequences over the memory stores and the rule implementations - and passes; findings that contradict the spec
      are reported, not hidden.
- [x] AC7: `IWorkspaceIndex` (contracts `WI-*`), `ITreeStore` (`TS-*`) and `ITreeStoreMaintenance` (`TM-*`) carry
      contracts from their docs and "Workspace registry" / "Trees" in the reference; `Repository` wraps the registry
      and `ObjectAccess` the tree store, and the garbage collector still finds the tree store's maintenance.
- [x] AC8: Property tests drive `MemoryWorkspaceIndex`, `MemoryTreeStore` and `ObjectBackedTreeStore` with call
      sequences; `Bassia.Tests` with `BASSIA_CONTRACTS=1` adds no failure.
- [x] AC6: ContractCheck comes from a git submodule (`external/ContractExpressions`, pinned) referenced as projects;
      CI checks out submodules and runs the property tests.

## Approach

- Contracts live in Bassia.Core beside the interfaces (`Storage/*.Contracts.cs`, `Model/*.Contracts.cs`), with
  `#define CONTRACTS_FULL` per file. Clauses that need state call the implementation they run against through small
  pure helpers (`ContractFacts`), which wait on the store's `ValueTask`s - cheap on memory stores, a round trip on
  remote ones, which is why checking is opt-in.
- `ContractChecks` (Bassia.Core) owns the switch and the proxy-to-target table used by capability probes.
- Members returning `IAsyncEnumerable` (lazy streams) and callbacks (`SplitAsync`) get no clauses; span-taking
  members are not on the interfaces (a `DispatchProxy` cannot pass a `ref struct`).
- Property tests in `Bassia.Core.PropertyTests` (xUnit v3, FsCheck 3), separate from `Bassia.Tests`; no PostgreSQL.

## Decisions

- Scope (user, 2026-12-13): the storage traits and the rule classes `LeaseRules`, `PathNames`, `Chunker`; version
  services (`Trees`, `WorkspaceService`, `LandingService`) are a later record. Extended (user, same day) to the
  derived traits `IWorkspaceIndex` and `ITreeStore` (with `ITreeStoreMaintenance`, its sibling as `OM` is `OS`'s).
- Runtime use (user): opt-in with `BASSIA_CONTRACTS=1`; production default stays unwrapped.
- Dependency (user): git submodule of jk09/ContractExpressions with project references, until ContractCheck is on
  nuget.org. Rejected: committed `.nupkg` feed (binaries in git), waiting for nuget.org (no build until then).
- Checking levels (from triage of `Bassia.Tests` with checking on): clauses that ask the store again are *sequential*
  and checked only with `BASSIA_CONTRACTS=sequential` or in the property tests (`ContractChecks.Sequential`). They
  assume a single writer (concurrent landings and the server's reconciler moved other heads: VS-3, VS-6 false alarms)
  and block a thread per round trip (the PI-1 invariant, checked at `Dbc.Make`, starved Studio's in-process server).
  `BASSIA_CONTRACTS=1` checks only clauses over a call's arguments and result.
- Rejected inferences: PI-2 (at most one landing per seq applied) and PI-14 (a backfill records only applied seqs) -
  a rebuilding or bare path index legitimately holds landings above its indexed seq. Retired, numbers not reused.
- Finding fixed (user, 2026-12-13): `DiskObjectStore.DeleteAsync` threw `DirectoryNotFoundException` for an object
  never stored; it is now a no-op, like the memory store (OM-2).
- Kept as is: `LandingTests.GarbageCollection_SweepsUnreachableOldBlobs_AndPrunesClosedWorkspaces` corrupts a blob on
  purpose, so with checking on OS-7 reports the corrupt store before the scrubber does - the contract is right there.
- Tree state in clauses is read with `GetMany`, never `Has`: `Has` counts as use and would delay garbage collection,
  so a clause calling it would change what a delete with a cutoff keeps.
- Registry repairs (`Record`, `Prune`) are property-tested in sequences of their own: a recorded row describes no head,
  and the swap clause WI-5 assumes the registry describes its heads.
- Open conflict (reported, tests unchanged): `WorkspaceIndexTests.ARepositoryOnTheRegistry_AnswersWhatReadingEveryHeadAnswers`
  and `WorkspaceRegistryServerTests.AnOlderClient_ThatListsHeads_StillWorks_AndTheServerRecordsWhatItMoves` assert
  `IsType<ScanningWorkspaceIndex>(repo.Workspaces)`, which is the checking proxy when `BASSIA_CONTRACTS` is set. They
  pass with checking off (the default, and CI).
- Identifiers: `<area>-<n>` per interface (`OS`, `OM`, `VS`, `PI`, `LS`, `WI`, `TS`, `TM`, `LR`, `PN`, `CH`), never reused; the catalog
  in `docs/contracts.md` maps each to its spec source.

## Progress

- [x] Submodule (ContractExpressions 4d1f7a0) and project references
- [x] Interfaces and forwarding facades for the rule classes; `ContractChecks`
- [x] Contract classes for the traits and rule interfaces: 91 live clauses, 2 retired (catalog generated from the clause messages)
- [x] Property tests: 25 properties; a throwaway mutation check confirmed three seeded store/rule bugs are caught
- [x] Triage: DiskObjectStore.DeleteAsync fixed; PI-2/PI-14 retired; state-reading clauses made sequential; a capability probe (`is not IObjectPrefetcher`) routed through `ContractChecks.Capability`
- [x] Docs (catalog, reference, CLAUDE.md), CI checks out submodules
- [x] Workspace registry and tree store contracts: 44 clauses (WI 25, TS 14, TM 5), 135 live in all; 4 more
      properties (29); a throwaway mutation check (walk too deep, path stopped short, find without prefixes) is caught
      by TS-9, TS-12 and WI-20

## Validation

- `dotnet build Bassia.slnx`
- `dotnet test Bassia.Core.PropertyTests` (three runs, fresh seeds)
- `dotnet test Bassia.Tests` with and without `BASSIA_CONTRACTS=1` (needs `BASSIA_TEST_POSTGRES`): all pass without;
  with it, all but the deliberate corruption in the scrub test (OS-7) and the two registry type assertions (above)
