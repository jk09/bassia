# Contracts

Bassia's storage traits and rule classes state their guarantees as Design-by-Contract clauses: preconditions,
postconditions and invariants written with `System.Diagnostics.Contracts` and checked at run time by
[ContractCheck](https://github.com/jk09/ContractExpressions) (`external/ContractExpressions`, a git submodule). Each
clause is registered with `Dbc.Def` in a `[ContractClassFor]` class next to its interface (`*.Contracts.cs` in
`Bassia.Core/Storage`, `Bassia.Core/Model`, `Bassia.Core/Text` and `Bassia.Core/Version`), and its message starts with the identifier below, so a violation names
the rule it broke:

```
ContractViolationException: Postcondition failed: ...  VS-3: a swap succeeds exactly when the head is where the caller expected (none for a new head) (in IViewStore.AdvanceHeadAsync)
```

Identifiers are `<area>-<n>`, one area per interface; a number is never reused for a different rule. When a rule
changes, it gets a new number and the old one is retired here.

## Checking

| Where | How |
| --- | --- |
| Property tests | `Bassia.Core.PropertyTests` wraps the memory stores, the disk store and the rule implementations with `Dbc.Make` and drives them with FsCheck: single calls and generated call sequences, every clause checked (`ContractChecks.Sequential` on). The contracts are the oracle: a postcondition or invariant that fails fails the property. |
| `BASSIA_CONTRACTS=1` | The stores a `Repository` is given, its chunker, and the `PathNames`, `LeaseRules` and `ConflictMarkers` rules go behind checking proxies (`ContractChecks.Wrap`). Only the clauses marked *always* are checked: they look at a call's arguments and result, cost no round trip and hold under any concurrency. |
| `BASSIA_CONTRACTS=sequential` | The *sequential* clauses too: those that ask the store again (the head before and after a swap, a second read, the live leases). Each costs a round trip that blocks a thread, and they compare with the state before the call, so they hold only while nothing else writes the store - for single-writer diagnostics, not a server. |

Off by default. `ContractChecks.Enabled` and `ContractChecks.Sequential` set the same in code, before the objects are
made.

A proxy implements only its contract interface. Optional capabilities of a store (`IObjectBatchReader`,
`IObjectBatchWriter`, `IObjectPrefetcher`) are looked up on the object behind it (`ContractChecks.Capability`).

`PathNames` and `LeaseRules` stay static facades with the same API; they forward to `PathNames.Rules`
(`IPathNames`, implemented by `PathNameRules`) and `LeaseRules.Rules` (`ILeaseRules`, `LeaseRuleSet`); `ConflictMarkers`
is one too (`IConflictMarkers`, `ConflictMarkerRules`). `ObjectAccess`
reaches the chunker as `IChunker`; `Chunker.Cut(ReadOnlySpan<byte>)` stays off the interface, since a proxy cannot pass
a `ref struct`, and `ObjectAccess.Identify` uses the chunker directly.

### Known failures with checking on

`dotnet test Bassia.Tests` with `BASSIA_CONTRACTS=1` reports these, and only these, as contract violations; any other
is one to report:

| Test | Clause | Why |
| --- | --- | --- |
| `LandingTests.GarbageCollection_SweepsUnreachableOldBlobs_AndPrunesClosedWorkspaces` | OS-7 | It corrupts a blob on purpose for the scrubber to find; the contract reports the corrupt store first. |

## Sources

| Area | Interface | Specified by |
| --- | --- | --- |
| OS | `IObjectStore` | its docs; `ObjectId` (the BLAKE3-256 hash of the stored bytes); "Architecture" in [reference.md](reference.md) |
| OM | `IObjectStoreMaintenance` | its docs; "Garbage collection and scrubbing" |
| VS | `IViewStore` | its docs (heads move by compare-and-swap alone); "Landing on mainline"; the all-or-none move of `proofs/` |
| PI | `IPathIndex` | its docs; "Landing on mainline"; "Mainline index" |
| LS | `ILeaseStore` | its docs, `Lease` (fencing tokens grow with every grant); "Leases" |
| LR | `ILeaseRules` | "Leases"; `LeaseRuleSet` (hierarchical X / IX locking) |
| PN | `IPathNames` | `PathNames` (canonical repository paths); "Concepts" |
| CM | `IConflictMarkers` | its docs; "Workspaces" (Sync): a conflict is resolved once its marker lines are gone |
| RP | `IRecordedPaths` | its docs; `RepoPolicy.DefaultIgnore`; "Workspaces": what a snapshot records |
| TN | `ITreeNames` | its docs; "Landing on mainline": names every machine can hold |
| LO | `ILineOwnership` | its docs; "Lines": what an open line owns, only it lands on mainline |
| CH | `IChunker` | `Chunker`, `ChunkParameters`; "Architecture" (FastCDC) |
| LP | loops (`ContractChecks.Loop`) | the loop's method: `Chunker.Split`, `PathNameRules.Ancestors`, `LineDiff.Matches`, `Tree.Find`, `Tree.Of`, `Trees.DiffAsync`, `Repository.MainAtSeqAsync`, `Repository.EnsureIndexedAsync` |

## Catalog

### OS - `IObjectStore`

| Id | Kind | Checked | Members | Spec |
| --- | --- | --- | --- | --- |
| OS-1 | pre, throws ArgumentNullException | always | `Has` | the ids asked about are given |
| OS-2 | pre | always | `Has`, `Stat`, `Read`, `BeginUpload` | an object id is a hash, never empty |
| OS-3 | post | always | `Has` | has answers once per id, in order |
| OS-4 | post | sequential | `Has` | has agrees with stat |
| OS-5 | post | sequential | `Stat` | stat finds exactly the objects read finds, with their id and length |
| OS-6 | post | sequential | `Read` | read returns null exactly for objects the store does not hold |
| OS-7 | post | always | `Read` | an object read whole hashes to its id (content addressing) |
| OS-8 | post | sequential | `Read` | a ranged read is that range of the object, clamped to its bounds |
| OS-9 | pre | always | `Put` | the id of a stored object is the hash of its bytes |
| OS-10 | post | sequential | `Put` | read-after-write: a put object is held |
| OS-11 | post | sequential | `Put` | objects are immutable: after a put, idempotent, the object's bytes hash to its id |
| OS-12 | pre | always | `BeginUpload` | an upload has a length |
| OS-13 | post | always | `BeginUpload` | an upload ticket is for the object asked about |

### OM - `IObjectStoreMaintenance`

| Id | Kind | Checked | Members | Spec |
| --- | --- | --- | --- | --- |
| OM-1 | pre | always | `Delete` | an object id is a hash, never empty |
| OM-2 | post | sequential | `Delete` | a deleted object is no longer held |

### VS - `IViewStore`

| Id | Kind | Checked | Members | Spec |
| --- | --- | --- | --- | --- |
| VS-1 | pre | always | `GetHead`, `AdvanceHead`, `DeleteHead` | a head has a name |
| VS-2 | pre | always | `AdvanceHead` | a head points at an object |
| VS-3 | post | sequential | `AdvanceHead` | a swap succeeds exactly when the head is where the caller expected (none for a new head) |
| VS-4 | post | always (the re-read head: sequential) | `AdvanceHead` | a successful swap moves the head to next and reports it |
| VS-5 | post | sequential | `AdvanceHead` | a stale swap leaves the head where it is and returns it instead of failing |
| VS-6 | post | sequential | `AdvanceHead`, `DeleteHead` | a swap or delete changes no other head |
| VS-7 | post | sequential | `DeleteHead` | a head is deleted exactly when it still points at the expected object |
| VS-8 | post | sequential | `DeleteHead` | a delete removes the head, or leaves it as it was |

### PI - `IPathIndex`

| Id | Kind | Checked | Members | Spec |
| --- | --- | --- | --- | --- |
| PI-1 | invariant | sequential | after every call | seqs start at 0 |
| PI-3 | pre, throws ArgumentNullException | always | `Get`, `GetMany`, `Apply`, `RecordEntries` | the arguments are given |
| PI-4 | post | always | `Get` | a lookup finds a version of that path from at or before the seq asked about |
| PI-5 | post | sequential | `GetMany` | a batched lookup answers like one lookup per path, in order |
| PI-6 | pre | always | `Apply` | the landing recorded with a seq's changes is that seq's |
| PI-7 | post | sequential | `Apply` | the indexed seq is the highest seq applied so far |
| PI-8 | post | sequential | `Apply` | applying a seq again is a no-op |
| PI-9 | post | sequential | `Apply` | from a new seq on, each changed path holds its last change there (a null leaf is a deletion) |
| PI-10 | post | sequential | `Apply` | a landing is recorded with its seq's changes |
| PI-11 | post | always | `GetEntry` | the landing found is the one at that seq |
| PI-12 | pre | always | `ListEntries` | a page has a size |
| PI-13 | post | always | `ListEntries` | a page of landings is at or below the seq asked about, newest first, at most the size asked for |
| PI-15 | post | sequential | `RecordEntries` | every seq recorded is held |
| PI-16 | post | sequential | `RecordEntries` | landings the index holds are left as they are |
| PI-17 | post | sequential | `RecordEntries` | a backfill loses no landing |

### LS - `ILeaseStore`

| Id | Kind | Checked | Members | Spec |
| --- | --- | --- | --- | --- |
| LS-1 | invariant | sequential | after every call | no two live leases conflict, and each holds its own fencing token |
| LS-2 | pre, throws ArgumentNullException | always | `Acquire` | a request is given |
| LS-3 | pre, throws ArgumentException | always | `Acquire` | a lease prefix is a valid repository path |
| LS-4 | post | always | `Acquire` | a granted lease has nothing in its way |
| LS-5 | post | always | `Acquire` | a lease is the one asked for, on the canonical prefix, for its time to live |
| LS-6 | post | sequential | `Acquire` | the fencing token grows with every grant |
| LS-7 | post | sequential | `Acquire` | an exclusive lease excludes every overlapping lease of another owner; intent leases coexist |
| LS-8 | post | always | `Acquire` | only conflicting leases are reported in the way |
| LS-9 | post | always | `Renew` | only the holder of the current token renews a lease |
| LS-10 | post | sequential | `Renew` | renewing a live lease moves only its expiry |
| LS-11 | post | sequential | `Release` | a released lease is no longer held by that token |
| LS-12 | post | always | `List` | a listing by prefix holds only leases overlapping it |
| LS-13 | post | always | `List` | leases are listed by prefix |
| LS-14 | post | always | `Get` | a lease is found by its id |

### WI - `IWorkspaceIndex`

| Id | Kind | Checked | Members | Spec |
| --- | --- | --- | --- | --- |
| WI-1 | invariant | sequential | after every call | a workspace is listed once, among the open or the closed ones by its status |
| WI-2 | pre, throws ArgumentNullException | always | `Advance`, `Get`, `Find`, `Stale`, `Record` | the arguments are given |
| WI-3 | pre | always | `Advance`, `AdvanceCandidate`, `Remove`, `Record` | a workspace has an id and its head points at an operation |
| WI-4 | post | always | `Advance` | a successful swap moves the workspace head to the summary's head and reports it |
| WI-5 | post | sequential | `Advance` | a swap succeeds exactly when the workspace head is where the caller expected |
| WI-6 | post | sequential | `Advance` | a head and its row change together: after a swap the row is the summary, keeping its candidate |
| WI-7 | post | sequential | `Advance` | a stale swap leaves the row as it was |
| WI-8 | pre | always | `AdvanceCandidate` | removing a candidate names the head it removes |
| WI-9 | pre | always | `AdvanceCandidate`, `Record` | a candidate has an id and its touched paths |
| WI-10 | post | always | `AdvanceCandidate` | a successful candidate swap reports the new candidate head, or none once removed |
| WI-11 | post | sequential | `AdvanceCandidate` | a head and its row change together: after a candidate swap the workspace's row names the new candidate |
| WI-12 | post | sequential | `Remove` | a removed workspace leaves no row; a refused removal changes nothing |
| WI-13 | post | sequential | `Remove` | a workspace is removed exactly when its head still points at the expected operation |
| WI-14 | pre | always | `List` | a page has a size |
| WI-15 | post | always | `List` | a listing holds at most the size asked for, of the status and age asked for |
| WI-16 | post | always | `List` | open workspaces are listed oldest first, closed ones newest first, each once |
| WI-17 | post | always | `Get` | a lookup by id returns only workspaces asked for, each once |
| WI-18 | post | sequential | `Get` | a lookup by id leaves out only unknown ids |
| WI-19 | post | always | `Find` | a reference means a workspace named so, or an open one whose id or name starts with it, oldest first |
| WI-20 | post | sequential | `Find` | every workspace a reference may mean is found |
| WI-21 | post | always | `Stale` | a stale workspace is reported once |
| WI-22 | post | sequential | `Stale` | stale workspaces are open ones, oldest first, and every open one without a candidate is stale |
| WI-23 | post | always | `Unindexed` | only workspace and candidate heads are reported unindexed |
| WI-24 | post | sequential | `Record` | a recorded row is the summary with its candidate |
| WI-25 | post | sequential | `Prune` | pruning only drops rows |

### TS - `ITreeStore`

| Id | Kind | Checked | Members | Spec |
| --- | --- | --- | --- | --- |
| TS-1 | pre, throws ArgumentNullException | always | `Has`, `GetMany`, `GetPath`, `PutMany` | the arguments are given |
| TS-2 | pre | always | `Has`, `GetMany`, `GetSubtrees`, `GetPath` | a tree id is a hash, never empty |
| TS-3 | post | always | `Has` | has answers once per id, in order |
| TS-4 | post | sequential | `Has` | has agrees with what a read finds |
| TS-5 | post | always | `GetMany` | a read returns only trees asked for |
| TS-6 | post | always | `GetMany`, `GetSubtrees`, `GetPath` | every tree returned hashes to its id (content addressing) |
| TS-7 | pre | always | `GetSubtrees` | a walk has a depth and a limit |
| TS-8 | post | always | `GetSubtrees` | a walk returns at most its limit of trees |
| TS-9 | post | always | `GetSubtrees` | a walk returns the root and trees below it, none deeper than asked |
| TS-10 | post | sequential | `GetSubtrees` | a walk below its limit leaves out no tree within its depth that the store holds |
| TS-11 | post | always | `GetPath` | a path lookup returns exactly the trees along the path, stopping where a name is absent or not a directory |
| TS-12 | post | sequential | `GetPath` | a path lookup stops short only of a tree the store does not hold |
| TS-13 | pre | always | `PutMany` | each id is the hash of its tree's canonical encoding |
| TS-14 | post | sequential | `PutMany` | read-after-write: every tree put is held |

### TM - `ITreeStoreMaintenance`

| Id | Kind | Checked | Members | Spec |
| --- | --- | --- | --- | --- |
| TM-1 | pre, throws ArgumentNullException | always | `Reach`, `Delete` | the arguments are given |
| TM-2 | post | sequential | `Reach` | the reach is every tree held below the roots (roots included) and every non-directory entry of them, each once |
| TM-3 | post | always | `Delete` | a delete counts at most the trees it was given |
| TM-4 | post | sequential | `Delete` | a delete returns how many of the trees went |
| TM-5 | post | sequential | `Delete` | a delete without a cutoff removes every tree it was given |

### LR - `ILeaseRules`

| Id | Kind | Checked | Members | Spec |
| --- | --- | --- | --- | --- |
| LR-1 | pre, throws ArgumentNullException | always | `Conflicts`, `Covers` | a lease prefix is a path |
| LR-2 | pre, throws ArgumentException | always | `Conflicts` | a lease prefix is a valid repository path |
| LR-3 | post | always | `Conflicts` | leases of the same owner never conflict |
| LR-4 | post | always | `Conflicts` | conflict is symmetric |
| LR-5 | post | always | `Conflicts` | intent leases coexist |
| LR-6 | post | always | `Conflicts` | leases on disjoint prefixes never block each other |
| LR-7 | post | always | `Conflicts` | an exclusive lease excludes every lease of another owner at or below its prefix, and nothing else does |
| LR-8 | pre, throws ArgumentNullException | always | `Conflicts`, `Blocking` | the requests and leases are given |
| LR-9 | post | always | `Conflicts` | two requests conflict when their prefixes, modes and owners do |
| LR-10 | post | always | `Blocking` | only held leases that conflict with the request block it |
| LR-11 | post | always | `Blocking` | every held lease that conflicts with the request blocks it |
| LR-12 | post | always | `Covers` | an exclusive lease covers its prefix and every path below it |

### PN - `IPathNames`

| Id | Kind | Checked | Members | Spec |
| --- | --- | --- | --- | --- |
| PN-1 | pre, throws ArgumentNullException | always | `IsValidName`, `Normalize`, `Split`, `Join`, `Parent`, `Name`, `IsUnder`, `Overlap`, `Prefix`, `Ancestors` | the arguments are strings |
| PN-2 | post | always | `IsValidName` | a valid name is not empty, not '.' or '..', and has no slash, backslash or NUL |
| PN-3 | pre, throws ArgumentException | always | `Normalize`, `Prefix` | only a path whose names are valid (after '.' and empty names go) can be normalized |
| PN-4 | post | always | `Normalize` | a normalized path is canonical: forward slashes, no leading, trailing or doubled slash, no '.' or '..' |
| PN-5 | post | always | `Normalize` | normalizing is idempotent |
| PN-6 | post | always | `Normalize` | normalizing keeps the names of the path, in order |
| PN-7 | post | always | `Split` | the names of a path joined by '/' are the path |
| PN-8 | post | always | `Split` | only the root has no names |
| PN-9 | post | always | `Join` | a joined path has the parent and name it was joined from |
| PN-10 | post | always | `Parent` | a canonical path is its parent joined with its name |
| PN-11 | post | always | `Name` | a name holds no slash |
| PN-12 | post | always | `IsUnder` | the root contains everything |
| PN-13 | post | always | `IsUnder` | a path is under itself |
| PN-14 | post | always | `IsUnder` | a path is under a prefix when it is the prefix or starts with the prefix and a slash |
| PN-15 | post | always | `Overlap` | two prefixes overlap when one contains the other |
| PN-16 | post | always | `Overlap` | overlap is symmetric |
| PN-17 | post | always | `Prefix` | a canonical prefix is the root or ends with '/' |
| PN-18 | post | always | `Prefix` | a canonical prefix is the normalized path |
| PN-19 | post | always | `Prefix` | making a prefix canonical is idempotent |
| PN-20 | post | always | `Ancestors` | the ancestors start at the root |
| PN-21 | post | always | `Ancestors` | the ancestors of a prefix other than the root are proper prefixes of it, each ending with '/' |
| PN-22 | post | always | `Ancestors` | a prefix has one ancestor per name above it, the root included |

### CM - `IConflictMarkers`

| Id | Kind | Checked | Members | Spec |
| --- | --- | --- | --- | --- |
| CM-1 | pre, throws ArgumentNullException | always | `HasMarkers` | the text is given |
| CM-2 | post | always | `HasMarkers` | a text has markers exactly when one of its lines starts with seven '<', '\|' or '>' and a space |
| CM-3 | pre, throws ArgumentException | always | `Materialize` | a conflict has at least two sides |
| CM-4 | post | always | `Materialize` | a conflict written into a folder is always recognized as unresolved |
| CM-5 | post | always | `Materialize` | the text of every side and of the base is in it, unchanged |

### RP - `IRecordedPaths`

| Id | Kind | Checked | Members | Spec |
| --- | --- | --- | --- | --- |
| RP-1 | pre, throws ArgumentNullException | always | `IsRecorded` | the path is given |
| RP-2 | pre, throws ArgumentException | always | `IsRecorded` | every name of the path is a valid name |
| RP-3 | post | always | `IsRecorded` | the marker of a workspace's folder is never recorded, in any case |
| RP-4 | post | always | `IsRecorded` | a file is recorded only in a folder that is recorded into |
| RP-5 | pre, throws ArgumentNullException | always | `IsRecordedInto` | the folder is given |
| RP-6 | pre, throws ArgumentException | always | `IsRecordedInto` | every name of the folder's path is a valid name |
| RP-7 | post | always | `IsRecordedInto` | nothing under a .git or .bassia folder is ever recorded, in any case |
| RP-8 | post | always | `IsRecordedInto` | the root is always recorded into |

### TN - `ITreeNames`

| Id | Kind | Checked | Members | Spec |
| --- | --- | --- | --- | --- |
| TN-1 | pre, throws ArgumentNullException | always | `Problem` | the name and its neighbours are given |
| TN-2 | post | always | `Problem` | a name longer than 255 bytes is refused |
| TN-3 | post | always | `Problem` | a name that differs only by case from a neighbour is refused |
| TN-4 | post | always | `Problem` | .git is refused in any case, and so are the names Windows takes for it |
| TN-5 | post | always | `Problem` | every other name is accepted |

### LO - `ILineOwnership`

| Id | Kind | Checked | Members | Spec |
| --- | --- | --- | --- | --- |
| LO-1 | pre, throws ArgumentNullException | always | `Owned` | the lines and paths are given |
| LO-2 | post | always | `Owned` | exactly the paths a line owns are reported, in order |
| LO-3 | post | always | `Owned` | the line reported for a path is an open one that owns it |
| LO-4 | post | always | `Owned` | no line owns the root's `.bassia.toml` |

### CH - `IChunker`

| Id | Kind | Checked | Members | Spec |
| --- | --- | --- | --- | --- |
| CH-1 | invariant | always | after every call | chunk parameters keep 64 <= min < average < max, with a power-of-two average |
| CH-2 | post | always | `Cut` | data no longer than the smallest chunk is one chunk |
| CH-3 | post | always | `Cut` | a cut falls after the smallest chunk and at or before the largest chunk and the end of the data |
| CH-4 | post | always | `Split` | the chunks tile the buffer: from 0, contiguous, none empty, to its end |
| CH-5 | post | always | `Split` | every chunk is the cut at its offset: cut points depend only on the content from there |

### LP - loop invariants and variants

Eiffel loop contracts inside method bodies (ContractCheck `Dbc.Loop`, through `ContractChecks.Loop()`): the invariants
hold on entry and after every iteration, the variant stays non-negative and decreases with every iteration. Checked
when `BASSIA_CONTRACTS` is on (or `ContractChecks.Enabled` / `Sequential`), never evaluated otherwise; a failure is a
`ContractViolationException` of kind `Invariant` whose contract text starts with `loop invariant` or `loop variant`.

| Id | Kind | Checked | Loop | Spec |
| --- | --- | --- | --- | --- |
| LP-1 | loop invariant | always | `Chunker.Split` | the chunks so far tile the buffer up to the offset |
| LP-2 | loop variant | always | `Chunker.Split` | every cut moves the offset forward, so the split ends |
| LP-3 | loop invariant | always | `PathNameRules.Ancestors` | the ancestors so far are one per name above the prefix |
| LP-4 | loop invariant | always | `PathNameRules.Ancestors` | the last ancestor is the first names of the prefix, each with its slash |
| LP-5 | loop invariant | always | `LineDiff.Matches` (common prefix) | the common prefix fits both texts |
| LP-6 | loop invariant | always | `LineDiff.Matches` (common prefix) | the lines of the common prefix match |
| LP-7 | loop invariant | always | `LineDiff.Matches` (common suffix) | the common suffix fits both texts after the common prefix |
| LP-8 | loop invariant | always | `LineDiff.Matches` (common suffix) | the lines of the common suffix match |
| LP-9 | loop variant | always | `PathNameRules.Ancestors` | one ancestor per iteration until the prefix's parent |
| LP-10 | loop variant | always | `LineDiff.Matches` (common prefix) | the common prefix grows by one line per iteration |
| LP-11 | loop variant | always | `LineDiff.Matches` (common suffix) | the common suffix grows by one line per iteration |
| LP-12 | loop invariant | always | `Tree.Find` | the search range stays within the entries |
| LP-13 | loop invariant | always | `Tree.Find` | the entries below the range sort before the name |
| LP-14 | loop invariant | always | `Tree.Find` | the entries above the range sort after the name |
| LP-15 | loop variant | always | `Tree.Find` | every probe halves the search range |
| LP-16 | loop invariant | always | `Tree.Of` | the names checked so far are strictly increasing |
| LP-17 | loop variant | always | `Tree.Of` | one name checked per iteration |
| LP-18 | loop invariant | always | `Trees.DiffAsync` (merge walk of one level) | both cursors stay within their entries |
| LP-19 | loop invariant | always | `Trees.DiffAsync` (merge walk of one level) | the names consumed so far sort before the names still to come |
| LP-20 | loop variant | always | `Trees.DiffAsync` (merge walk of one level) | every step consumes an entry of one side or both |
| LP-21 | loop invariant | always | `Repository.MainAtSeqAsync` (walk back) | the walk back never passes the seq asked for (mainline seqs are contiguous) |
| LP-22 | loop variant | always | `Repository.MainAtSeqAsync` (walk back) | every parent is one landing earlier |
| LP-23 | loop invariant | always | `Repository.EnsureIndexedAsync` (walk back) | one pending landing per seq walked, never below the indexed seq |
| LP-24 | loop variant | always | `Repository.EnsureIndexedAsync` (walk back) | every parent is one landing earlier |

`Tree.Find` and `Tree.Of` test `ContractChecks.LoopsChecked` first and build no loop contract when checking is off:
they run for every path looked up.

### Retired

| Id | Was | Why |
| --- | --- | --- |
| PI-2 | invariant: the index holds at most one landing per seq applied | A path index being rebuilt (rows dropped, `indexed_seq` reset) keeps the mainline index, which then holds landings above the indexed seq. |
| PI-14 | pre of `RecordEntries`: a backfill records landings of seqs already applied | A backfill into a bare path index (a database from before the mainline index) records every seq while the indexed seq is still 0. |

## Not covered

- Members returning `IAsyncEnumerable` (`IViewStore.ListHeadsAsync`, `IPathIndex.ListAsync` and `ChangedSinceAsync`,
  `IObjectStoreMaintenance.ListAsync`): a postcondition cannot read a lazy stream without consuming it. The clauses
  use `ListHeadsAsync` to see the other heads (VS-6).
- `IChunker.SplitAsync` (a stream and a callback) and `Chunker.Cut(ReadOnlySpan<byte>)` (a `ref struct`).
- `IObjectBatchReader`, `IObjectBatchWriter`, `IObjectPrefetcher`, `IWorkspaceIndex` and `ITreeStore`, and the
  version services (`Trees`, `WorkspaceService`, `LandingService`): not in this record's scope
  (`feat/done/bassia-2e9e85d8`).
- Time: lease expiry is not observable through `ILeaseStore`, so no clause says when a lease stops being live.
