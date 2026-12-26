# Bassia.Core.PropertyTests

Property-based tests for **Bassia.Core**: FsCheck generates inputs and call sequences, `Dbc.Make` proxies check the
ContractCheck contracts of [docs/contracts.md](../docs/contracts.md), and `DbcPropertyTest` turns the outcome into a
property (an entry-check failure discards a case or skips a step; a postcondition or invariant failure fails it).

- `RuleProperties.cs` - `IPathNames`, `ILeaseRules`, `ILineOwnership`, `IChunker`: single calls and `CheckCalls` over every member.
- `StoreProperties.cs` - call sequences over `MemoryObjectStore`, `DiskObjectStore`, `MemoryViewStore`,
  `MemoryPathIndex` and `MemoryLeaseStore` (on a hand-moved clock); a counterexample prints as a call log.
- `DerivedStoreProperties.cs` - call sequences over `MemoryWorkspaceIndex` (moves and queries; repairs on their own),
  `MemoryTreeStore` and `ObjectBackedTreeStore` over a pool of nested trees with repeated subtrees.
- `Generators.cs` - small pools of names, prefixes, heads and objects, so calls meet state that exists.

Run: `dotnet test Bassia.Core.PropertyTests`. No PostgreSQL or network needed.
