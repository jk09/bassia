# User experience, tested by a dedicated agent

## Outcome

A newcomer can install Bassia, learn it from its help, create or join a monorepo, run agents and land their work, from
the command line and in Bassia Studio, without reading the source or asking anyone. A repeatable agent
(`.claude/agents/bassia-ux-tester.md`) plays that newcomer and records what it did and what got in the way.

## Context

The scenario tests (`Bassia.Scenarios`) prove that documented commands give documented results. They do not say whether
a person finds the command, understands the error or gets out of a dead end, and they do not touch the installers or
Studio's pages in a browser.

## Acceptance criteria

- [x] The agent definition covers install, help, monorepo creation, cloning, manual work, agentic runs, conflicts,
      Studio and export, and works as a black box: product and docs only.
- [x] Every round leaves a journal beside this file with each action, its result and the findings.
- [x] Every blocker and major finding is fixed and re-checked by the agent, or listed under **Decisions** with a reason.
- [x] Rounds repeat until one finds no blocker or major finding that Bassia can fix.
- [x] The documented result contract (TOML keys, exit codes) stays compatible; existing tests and contracts pass.

## Approach

Run the agent against an installed CLI and the dev stack (`scripts/bassia-local-cloud.ps1 dev-up`), triage its
findings, fix the causes with tests, rebuild, and run it again on the result.

## Decisions

- The agent runs use the stand-in agent, not Claude Code: deterministic, free, and Bassia's part is the same.
- `lease release` of a lease that is gone, or with a token that is not its own, now fails (exit 1) instead of answering
  `ok` for nothing. The storage contract is unchanged: `ILeaseStore.ReleaseAsync` still does nothing then.
- A file that was a conflict stays one while a marker line is left in it: `land` refuses it, `-allow-markers` overrides.
  The rule is `IConflictMarkers` (contracts CM-1 to CM-5).
- `HumanOutputTests` expected every Markdown character escaped. `-human` is read in terminals, so only what would change
  the rendered meaning is escaped; that expectation was updated (R1-22).
- A folder's edit still wins over an edit saved in Studio meanwhile, as before: nothing is lost, and the result now warns
  and names the operation that holds the other version. Refusing would block unattended agents.
- A workspace keeps one folder. A client whose workspace was checked out elsewhere warns instead of touching the other
  client's folder.
- What not every machine can hold does not land, wherever it came from: twins that differ only by case, names over 255
  bytes, `.git` (`ITreeNames`, contracts TN-1 to TN-5). Only names a landing adds are checked, so a mainline that holds
  such names already can be repaired. Studio refuses them at save, with the names Bassia never records (`IRecordedPaths`,
  contracts RP-1 to RP-8).
- Left as minor: importing several repositories still stops half-way when an open line owns one of the target folders; the
  message names the line. Closed by [bassia-5497c6b3](../bassia-5497c6b3/SPEC.md).
- Names only Windows or macOS refuse (`con.txt`, `a:b.txt`, two Unicode forms of one name) still land: refusing them would
  shut out repositories used on Linux alone, and no Windows client was available to see what happens. Open for the maintainer.
- `workspace revert` is new: before it, an edit to a read-only path blocked every command, `undo` included.
- `workspace close -remove` refuses while the folder of a landed or closed workspace holds unrecorded edits; `-force`
  deletes them. Closing a workspace that is closed already no longer changes how it ended.
- An export refuses a branch with foreign or rewritten commits instead of continuing on top of them.
- Left as they are: a relative agent command (`./agent`) is not checked beforehand, since it is looked up in the
  workspace's folder; line logs say "(no intent)" for a landing without one.
- The tester of round 3 started seven one-line runs with the real Claude Code by mistake: its own Studio had no
  `-agent`, and `claude` is the default. Round 4 ran with a blocking `claude` first on the `PATH`.
- Not fixed here: tagging a release. The newest tag (v1.1.0) is older than the README; releases are the maintainer's
  call. `install` says how far the tag is behind, and the README installs the checkout (`install HEAD`).

## Progress

- [x] Agent definition
- [x] Round 1: 33 findings (1 blocker, 17 major, 12 minor, 3 polish); fixed, but for the release tag
- [x] Round 2: 17 findings (2 blocker, 3 major); fixed
- [x] Round 3: 14 findings (1 blocker, 5 major); fixed but for the ones left above
- [x] Round 4, targeted: 14 findings (0 blocker, 5 major); fixed but for names only Windows or macOS refuse and small texts
- [x] Round 5, narrow: 9 findings (0 blocker, 2 major); both majors fixed
- [x] Round 5 re-checked on the fixed build: no blocker or major left

## Validation

`dotnet test Bassia.Tests` (contracts off and on), `dotnet test Bassia.Core.PropertyTests` three times,
`dotnet test Bassia.Scenarios`, and the journals.
