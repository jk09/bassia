# UX journal, round 4

A short, targeted round on Linux, with copies of the build in the working tree. "dev" is the given dev stack (5280, 8180), "own" a server (18181) and a Studio
(18280) of my own, "twin" a server (18182) whose mainline got its twins (`A/x` and `a/x`) through round 3's build and was then served by the new one.
Every Studio of mine had `-agent` set to the stand-in, and a blocking `claude` was first on the PATH. The paid agent did not run. The given `bassia` wrapper pointed to
`bassia.dll` where the build has `Bassia.dll`; I corrected it in the work folder.

## Summary

| Scenario | Verdict |
| --- | --- |
| Newcomer path on the dev stack | smooth: clone, import, workspace, land, Studio run that lands, conflict, replay and land; the same in CLI and Studio |
| Names that not every machine can hold | mainline is guarded on every way tried; **a run that makes such a name loses its work** (R4-02), an import with history stops half-way (R4-05) |
| A repository that already has twins | works, except for context-specs that take one twin (R4-04) and some restores (R4-08) |
| Checkouts moving about | friction: one stale folder is left, and it is the one an error message leads to (R4-01) |
| `undo`, `revert`, `close -remove` | smooth, small rests (R4-06, R4-07) |
| Export | smooth in the exported folder; a clone of it is not protected (R4-03) |

| Id | Severity | Finding |
| --- | --- | --- |
| R4-01 | major | After "checkout -path" as the error advises, the old folder still acts for the new one; `revert -all` there deletes the new folder's edits |
| R4-02 | major | A run that creates one clashing name ends as "lost", without a reason in the CLI, and all its work is missing in Studio |
| R4-03 | major | `export` does not notice an amended commit in a clone of an export, and continues another monorepo's export |
| R4-04 | major | With twins on mainline, a workspace whose context takes one of them is unusable from the start |
| R4-05 | major | `import -history` that meets twins stops half-way; the advice does not fit, and a second try is refused |
| R4-06 | minor | In a folder with a clash, `revert`, `undo` and `close -remove` all refuse with the same words, without a way out |
| R4-07 | minor | `undo` after a refused landing undoes the refusal; the edit is out of its reach |
| R4-08 | minor | A refused or empty `mainline restore` leaves an open workspace; its message asks to rename |
| R4-09 | minor | Studio's rename: wrong words for a taken or empty name, Enter does nothing |
| R4-10 | minor | `.git `, `.git.`, `GIT~1` still break the export's checkout; other names Windows refuses land |
| R4-11 | minor | A file with a backslash in its name is never recorded, silently; a name that is not UTF-8 blocks the workspace |
| R4-12 | minor | `bassia-server` on a database with another data folder prints a stack trace |
| R4-13 | minor | Export to a branch checked out in a linked git worktree leaves its files behind |
| R4-14 | polish | Small texts |

## Findings of round 3 re-checked

| Id | Verdict | Observed |
| --- | --- | --- |
| R3-01 | fixed | Refused with the path and the reason in Studio's save and rename, `import`, `land`, `check`, stacked work, landing into a line, delivery, replay, sync then land, `restore`, and in 3 of 3 races of two landings. Mainline never got a new twin. Rests: R4-02, R4-04, R4-05 |
| R3-02 | fixed | 304 characters, 256 bytes and 130 two-byte letters are refused at save and rename; 255 bytes work |
| R3-03 | fixed | `agent start -workspace` and `checkout` refuse and list the edits, deletions and new files included; nothing is touched. The advice leads to R4-01 |
| R3-04 | fixed | Deleted folder, file for folder, folder for file, moved folder, symlinks, mode, and in `api/,~web/` |
| R3-05 | **partly** | In the exported folder: amend, amend of author or message, rebase, squash are all refused with a commit to go back to. In a clone of it, not: R4-03 |
| R3-06 | **partly** | Moving within one client: fixed, the old folder is no workspace and a warning says so. After a detour through another client: not fixed, R4-01 |
| R3-07 | fixed | `undo` skips the move, `undo` again redoes the edit, in both clients. The same trap after a refused landing: R4-07 |
| R3-08 | fixed | "Undid 'snapshot: api/calc.py'" |
| R3-09 | fixed | A missing path, `/etc/passwd`, a file that is not executable and a quoted path are refused, attached and detached, and leave nothing. `./nope` as agreed; a path in single quotes also gets through (exit code 127) |
| R3-10 | fixed | Unknown path: an error that says where paths start. "Removed 1 new file(s)" is told apart from "Put ... back"; empty folders go |
| R3-11 | fixed | One sentence for server and Studio, exit code 1 |
| R3-12 | fixed | `.Git/config`, `api/.GIT/x`, `.BASSIA-WORKSPACE` are refused, still only at Save, with the text kept. Other spellings: R4-10 |
| R3-13 | fixed | "belongs to another client or is gone: nothing was removed here"; "abandoned" stays; the message no longer claims when the edit was made |
| R3-14 | fixed | Sentence start, "by" after a restart, `@@ -0,0 +1,1 @@`, bad branch name, no lines in the leases form |

## Findings

### R4-01 major: the advised way back leaves a folder that acts for another one

Workspace `v1` made in client 1, checked out in client 2, then taken back into client 1 with a new folder, as the refusal of R3-03 advises:

```
c1$ bassia workspace create v1
c2$ bassia workspace checkout v1
c1$ bassia workspace checkout v1 -path workspaces/v1-new      # no warning about workspaces/v1
c1$ echo precious > workspaces/v1-new/p2.txt
c1$ cd workspaces/v1 && bassia workspace revert -all
Put 1 file(s) of workspace 'v1' back as last recorded: api/calc.py. Removed 1 new file(s) that were not recorded: p2.txt.
```

`p2.txt` and the edit are gone from `v1-new`; no operation holds them. 2 of 2. In the old folder, `status` says "no changes" although it holds edits (2 of 2), and `land`
lands the other folder's work (2 of 2). The old folder keeps its `.bassia-workspace`; when a workspace moves within one client, the marker is removed and a warning is given. This person has just been
told that the old folder holds unrecorded edits and to copy them, so they work in both folders. Fix: treat every former folder of this client the same way, or refuse a command run in a folder that is not the workspace's.

### R4-02 major: one clashing name costs the whole run

A run that writes `good/work.txt` and `DUO/z.txt`, where mainline has `duo/`:

- Studio: "job-failed", "why it failed: Paths that differ only by case cannot be snapshotted (Windows cannot hold both): DUO and duo.", "(no output)", "0 changed files". Land says "has no changes
  against its base". `good/work.txt` exists only in the run host's temporary folder. Replay repeats the task and fails the same way. 5 of 5 runs.
- CLI, attached: the same sentence, without the run or the workspace. `agent list` says "lost".
- CLI, detached: `agent wait`: "Run ... was lost: its process ended without recording a result." `agent logs` shows the agent's output and no reason.

A change outside the context-spec is handled well: "failed", and the log names the paths and the way out. In the CLI the folder remains, and after `rm -r DUO` the rest
lands. Fix: record the run as failed with the reason in its log, keep the output, and in Studio keep the other files, or say where they are.

### R4-03 major: export believes any commit with its trailers

```
$ git clone exb exc2 && cd exc2                       # exb was written by bassia export
$ echo evil > evil.txt && git add . && git commit --amend --no-edit
$ bassia export -git ../exc2      -> is up to date with mainline (seq 35)
  (one landing)
$ bassia export -git ../exc2      -> Exported seq 36..36 as 1 commit(s)
$ git ls-files | grep evil        -> evil.txt
```

A rewritten older commit passes too (once each). A clone is an ordinary target: an export kept on a git host is cloned to go on elsewhere. The same cause: exporting monorepo B into
the export of monorepo A gives "Exported seq 7..63 as 59 commit(s)" on top of A's six (2 of 2), or "up to date with mainline (seq 35)" when B is only at 14. The reference
promises that "the branch is always mainline and nothing else". Fix: compare the head's tree and change id with mainline's landing at that seq.

### R4-04 major, only with twins on mainline: a context with one twin

```
$ bassia workspace create dx1 -context tw/A/         # ok; the folder shows tw/A/x and an empty tw/a
$ bassia workspace status dx1
Paths that differ only by case cannot be snapshotted (Windows cannot hold both): tw/A and tw/a.
```

The same for `tw/a/`, `tw/A/x` and `agent start -context tw/A/`: 5 of 5. The empty folder is the one that stands for a directory outside the context. `rm -r tw/a` helps, which nothing says.
Without a context, or with both twins in it, everything works: edit, land, run, sync, conflict, restore, export, Studio's save and rename.

### R4-05 major, rare: an import stops in the middle

`cash` has `A/`, then for one commit `A/` and `a/`, then only `a/`.

```
$ bassia import -git ../src/cash -history
Importing a02be3a0e9 of ../src/cash did not land: Workspace 'import-20261225223538' adds 1 path(s) that not every machine can hold: 'cash/a' differs only by case from 'A', and Windows and
macOS cannot hold both. Rename them and land again.
$ bassia import -git ../src/cash -history
'cash' already exists on mainline; import into another folder with -prefix.
```

The first two commits stay on mainline, and so do repositories named before the bad one in one call. Nothing says so. One cannot rename in git's past, and the import workspace is closed. What
works: deleting `cash/` in a workspace, then importing without `-history`, or with a `-limit` that starts after the bad commit. Fix: check all commits before the first landing, and name these ways out.

### R4-06 minor: a clash in the folder

After `mkdir API` beside `api`: `status`, `land`, `undo`, `revert -path API`, `revert -all`, `close -remove` all answer "Paths that differ only by case cannot be snapshotted (Windows cannot hold both): API and api."
`revert` is the documented way out of edits that keep a workspace from being snapshotted. Deleting or renaming by hand works; the sentence should say so. `sync` can create the state itself: it writes both `Tools/` and `tools/` and
says only "Rebased", although `land` had just refused it.

### R4-07 minor: undo stops at "land refused"

Edit, `land` (needs-replay or rejected), `undo`: "Undid 'land refused: needs-replay' in workspace 'uy' (0 path(s) changed)"; `undo` again redoes that. The edit stays. 2 of 2, the same trap as R3-07. `restore -op` helps.

### R4-08 minor: mainline restore

- Refused (twins, or paths a line owns) or without changes, it leaves an open workspace `restore-<n>` behind each time (6 seen).
- When one twin was removed since, `mainline restore` of an earlier seq is refused with "Rename them and land again", which one cannot do with a restore. With the twins still there it works.

### R4-09 minor: renaming in Studio

To an existing file or folder: "'api/run.sh' was created in workspace 'su2' since you opened it; your text is kept - reload to see theirs." It was there before, and there is no text. An empty name gives the same with `''`. Enter in the field does
nothing (New file takes it), and the field has no label.

### R4-10 minor: more names

- `.git /x`, `.git./f` and `GIT~1/f` land; `export` then makes the commits but not the files ("error: invalid path 'GIT~1/f'"), and `git clone` of it fails at checkout (tried once). The export: 3 of 3. Unlikely names.
- `con.txt`, `a:b.txt`, `q?.txt`, `trail.` and `sp ` land without a word, and so do two files `ä.txt` in the two Unicode forms. Windows cannot hold the first five and macOS not the last pair. **Not tried there**; if a
  Windows client fails on them as Linux did in R3-01 and R3-02, this is a major finding. The rejection's own words are "that not every machine can hold".

### R4-11 minor: odd file names on Linux

- `back\slash.txt` appears in no status; `close -remove` deletes it without a word. 2 of 2.
- A name that is not UTF-8: "Could not find file '.../bad?.txt'." for `status`, `land` and `revert`; `close -remove -force` ends with "Directory not empty". 2 of 2. `import` takes such a file and changes its name silently.

### R4-12 minor: the wrong data folder

`bassia-server -data <new folder>` on a database in use: "Unhandled exception. Bassia.Core.Storage.MissingObjectException: Object b4d119de62dd is missing from the store." with the stack, exit code 134. Once.

### R4-13 minor: linked worktrees

With `main` checked out in a `git worktree` of the repository, `export` moves the branch and says nothing about the files there: `git status` lists the new files as deleted, and the next export into the worktree is refused for "uncommitted changes" (once). 2 of 2 for the first part.

### R4-14 polish

- `revert -path api/calc.py,nope.txt` does not mention `nope.txt`.
- The rejection gives a full path and a bare name: "'cas/A' differs only by case from 'a'", and lists the pair twice.
- `workspace undo` on a new line turns it into an ordinary workspace: "Undid 'line over API/'".
- `checkout -path` accepts a folder inside another workspace, whose status then lists all its files as added.
- `gui/` in a line and `GUI/` on mainline: the delivery is refused, renaming on mainline too (the line owns `gui/`); deleting `GUI/` on mainline helps, which no message says.

## Actions

### Names (own, twin)

| # | Action | Expected | Observed | Finding |
| --- | --- | --- | --- | --- |
| 1 | Studio: 22 names for a new file, 11 renames | bad ones refused | Good, a rename that only changes case works | R4-09, R4-10 |
| 2 | two workspaces, `tools/` and `Tools/`; files `readme.md` and `README.md` | second refused, way out | Good: check, land, sync, rename, land; in the CLI and in Studio | R4-06 |
| 3 | a folder renamed by case while another workspace adds to the old one | refused, way out | Good | |
| 4 | two landings at the same time, three times | one lands | One lands | |
| 5 | line: clash in it, with mainline, on delivery | refused | Good | R4-14 |
| 6 | stacked on, cloned, replayed | refused | Good | R4-02 |
| 7 | `import` with and without `-history`, clashing `-prefix`, two repositories | refused, nothing left | Refused; half stays | R4-05 |
| 8 | twin: edit, land, run, conflict, context, delete one, restore, export, Studio | works | Works, except for context and restore | R4-04, R4-08 |

### Checkouts, undo, revert, close

| # | Action | Expected | Observed | Finding |
| --- | --- | --- | --- | --- |
| 1 | back into a folder with edits, deletions, new files | refused, listed | Good | |
| 2 | the advice of that message | old folder is inert | It acts for the new one | R4-01 |
| 3 | back into a clean folder; with ignored files | brought up to date, ignored files kept | Good | |
| 4 | within one client with `-path`; into the folder it is in; into a full one | warning; ok; refused | Good | |
| 5 | after landing, with and without `-keep`, from the other client | no edit lost | Good | |
| 6 | `undo` after each of these | takes back the last edit | Good | R4-07 |
| 7 | folder deleted by hand, `status`, `checkout` | recorded work kept | Good | |
| 8 | `revert`: 15 odd cases, also on closed workspaces | clear | Good | R4-14 |
| 9 | `close -remove`: open and edited, abandoned and edited, elsewhere, inside the folder, twice | nothing lost silently | Good | R4-11 |

### Export (own)

| # | Action | Expected | Observed | Finding |
| --- | --- | --- | --- | --- |
| 1 | amend of content, message, author; rebase; squash; merge commit | refused | Refused, the advice works | |
| 2 | `reset` by three commits | continues | Good | |
| 3 | two branches, one after the other; detached head | both follow | Good | R4-13 |
| 4 | into a clone, a bare and a shallow clone, with a branch of one's own | works | Good | R4-03 |
| 5 | folder that is not an export; with files in the way | refused or said | Good | |

### Newcomer path (dev)

| # | Action | Expected | Observed | Finding |
| --- | --- | --- | --- | --- |
| 1 | nine pages, `clone`, `import -history`, `create`, edit, `status`, `check`, `land`, `close -remove` | seq 3 | Good | |
| 2 | Studio run with "Land when the agent succeeds" | seq 4 | Good | |
| 3 | Studio run, meanwhile a CLI run lands on the same file; Land | needs-replay | Good, says what to do | |
| 4 | Replay and land | seq 6, both lines | Good | |
| 5 | `agent list`, `mainline log`, `workspace list -all` against Studio's Runs and overview | the same | The same | |

## Limits of this round

Not tested: install, Windows, macOS, lazy folders, Azure. Findings with clashing names were not produced on the dev stack.

## Still worth fixing

No blocker. R4-01 first: it loses edits, and an error message leads there. Then R4-02, which loses an agent's work, and R4-03. R4-04 and R4-05 need twins to happen at all.
R4-10 deserves one look on Windows. Another broad round on Linux is unlikely to find more than polish on the main paths; a re-check of R4-01 to R4-05 is enough.
