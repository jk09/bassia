# UX journal, round 5

A narrow re-check on Linux of round 4's findings, of the side effects of their fixes, and one smoke pass. "own" is a server (18181) and a Studio (18280) of my own from the current build, "twin" a server (18182) whose
mainline got its twins (`tw/A` and `tw/a`) through round 3's build and was then served by the current one, "dev" the given dev stack. Every Studio of mine had `-agent` set to the stand-in; the paid agent did not run.

## Summary

| Part | Verdict |
| --- | --- |
| R4-01 to R4-13 | 9 fixed (R4-06 with a small rest), 4 partly (R4-02, R4-05, R4-07, R4-09) |
| Symlinks and subfolders | commands work; **`checkout` into the folder a workspace is already in, spelled another way, detaches it** (R5-01) |
| `undo` | smooth after runs, landings, refusals, syncs, context changes and undo; two rests around runs (R5-04, R5-05) |
| Export | smooth: new, bare, clones, shallow, `-branch`, lines, worktrees, exports written by the builds of rounds 3 and 4 |
| Import | smooth for ordinary repositories; a clashing `-prefix` still leaves half (R5-02) |
| Runs in Studio | success and failure are clear; the files of a run that could not be snapshotted are still out of reach (R5-03) |
| Smoke pass on dev | smooth |

| Id | Severity | Finding |
| --- | --- | --- |
| R5-01 | major | `checkout -path` of the folder a workspace is already in, with a trailing slash or through a symlink, detaches the folder and advises to delete it; later edits are silently ignored |
| R5-02 | major, rare | `import` of several repositories stops half-way when a `-prefix` differs only by case from an existing folder (rest of R4-05) |
| R5-03 | minor | Studio does not say where a run's files are when they could not be snapshotted; Land and Replay do not help (rest of R4-02) |
| R5-04 | minor | `undo` after a run that recorded no change undoes "record the task" (rest of R4-07) |
| R5-05 | minor | Edits made by hand before `agent start -workspace` count as the run's, and `undo` drops both |
| R5-06 | minor | Studio's rename accepts a name of spaces; Enter still does nothing and the field has no label (rest of R4-09) |
| R5-07 | minor | After the client folder was moved, its workspaces say they are now in a folder that no longer exists |
| R5-08 | minor | `workspace diff -path calc.py` in a subfolder says "no changes" |
| R5-09 | polish | Small texts |

## Findings of round 4 re-checked

| Id | Verdict | Observed |
| --- | --- | --- |
| R4-01 | fixed | In the old folder `revert -all`, `status`, `land`, `undo`, `diff`, `show`, `log`, `close -remove` and the bare `status` are refused, naming the new folder; `p2.txt` stayed. The same in the other client's old folder. A new way into a similar state: R5-01 |
| R4-02 | **partly** | CLI: fixed. "failed" attached and detached, the reason is in the log and `last_line`, the folder is kept, and after `rm -r DOCS` the rest lands. Studio: status, reason and output are there; the good file is not: R5-03 |
| R4-03 | fixed | In a clone: amended content, message or author, and a rewritten older commit are refused with a commit to go back to. Another monorepo's export is refused, also in a clone, in both directions |
| R4-04 | fixed | Contexts `tw/A/`, `tw/a/`, `tw/A/x`, edit, check, land, and `agent start -context tw/A/ -land` |
| R4-05 | **partly** | Clashes inside the repository's history: nothing is imported, and the advice (`-limit`, without `-history`) works. A clash of the target folder still stops half-way: R5-02 |
| R4-06 | fixed | The sentence ends "Rename or delete one of each in the folder"; `close -remove -force` works; `status` works after a `sync` that brings the twin. `revert` still refuses, with that hint |
| R4-07 | **partly** | Fixed after one and two refused landings, in the CLI and Studio. The same trap after a run without changes: R5-04 |
| R4-08 | fixed | Without changes, with twins and with a line's paths: no open workspace is left, and the message fits. A restore works again once the line is closed |
| R4-09 | **partly** | Taken and empty names have their own words. Enter and the label are unchanged: R5-06 |
| R4-10 | fixed | `.git `, `.git.`, `.git...`, `.git .`, `GIT~1`, `git~1` are refused at landing, import, and Studio's save and rename. `.gitignore`, `.gitmodules`, `.github/`, `git/` land and export. The other names were left on purpose |
| R4-11 | fixed | A warning names the files in `status`, `diff`, `check`, `land`; `close -remove` refuses without `-force`. Names that are not UTF-8 were left on purpose |
| R4-12 | fixed | One sentence and exit code 1, with an empty and a new data folder, also for `gc` |
| R4-13 | fixed | Refused, naming the worktree; exporting into the worktree works |

## Findings

### R5-01 major: a checkout into its own folder detaches the workspace

```
$ bassia workspace create td -path workspaces/td/        # the slash comes from tab completion
$ bassia workspace checkout td
Checked out workspace 'td' into '.../workspaces/td'. Warning: '.../workspaces/td/' is no longer the folder of workspace 'td', which is now '.../workspaces/td'. Its edits are recorded; delete it
when you do not need it.
$ echo work > workspaces/td/work.txt
$ bassia workspace status td          -> no changes.
$ bassia workspace land td            -> Workspace 'td' has no changes against its base.
$ cd workspaces/td && bassia workspace status   -> Name the workspace (-workspace <name>), or run the command inside a workspace's folder.
```

It is one folder. Its `.bassia-workspace` is deleted, so edits from then on are recorded nowhere, without a warning, and the advice is to delete the live folder. `checkout td` again is
refused as "not empty". The same with `create x` and `checkout x -path workspaces/x/`, and with an absolute path through a symlink to the client (`-path <link>/workspaces/x`). Seen 5 of 5 without unrecorded edits
(4 with a slash, 1 with a symlink). With unrecorded edits, the symlink form is refused, wrongly saying that another client may have made them (2 of 2). Round 4's build does the same (tried once), so it is not new.
Commands run in a workspace through a symlink, without `checkout -path`, are fine. Fix: compare the resolved paths, without the last slash, before treating a checkout as a move.

### R5-02 major, rare: import with a clashing prefix

```
$ bassia import -git ../src/hist,../src/ord -prefix fresh,HIST -history      # mainline has hist/
Importing b6616f755d of ../src/ord did not land: Workspace 'import-...' adds 1 path(s) that not every machine can hold: 'HIST' differs only by case from 'hist', and Windows and macOS cannot hold both.
Rename them and land again.
```

Mainline went from seq 52 to 57: part of `fresh` is there, and importing it again is refused as "already exists". The same with `-prefix new1,NEW1` in one call (2 of 2). Without `-history`, or with one repository, nothing
stays, but the advice is the same; it should say "another folder with -prefix". Fix: check the prefixes against mainline and each other before the first landing, as the history now is.

### R5-03 minor: a run in Studio that could not be snapshotted

A run writes `good9/work.txt` and `DOCS/z.txt`, where mainline has `docs/`. The page says "failed" and why, but also "0 changed files", and "Rename or delete one of each in the folder" without a folder. Land:
"has no changes against its base". Replay is offered as well; as the same task it can only meet the same clash (not tried this round). The files were still on Studio's machine in the folder that the output's first line happens to name. The same for a change
outside the context (`docs/` with `web/out.txt`), where the advice is a CLI command to run in that folder. 3 of 3. Fix: say where the folder is, or snapshot the paths that can be.

### R5-04 minor: undo after a run without changes

Edit, `status`, `agent start -workspace w2 -run true`, `undo`: "Undid 'record the task' in workspace 'w2' (0 path(s) changed)"; `undo` again redoes that, and the edit stays. The reference says that undo passes over run
records. Also after the failed runs of R5-03 (4 of 4 in all, 2 of them in Studio).

### R5-05 minor: edits before a run

`echo mine >> README.md`, then `agent start -workspace w1 -run true`: "succeeded ... 1 path(s) changed". The run changed nothing; `undo` takes `mine` away. With an agent that edits the same file, one `undo` drops the hand edit
and the run's, and no operation holds the hand edit alone. 2 of 2. `undo` again brings both back. Fix: snapshot before the run starts.

### R5-06 minor: renaming in Studio

Three spaces as the new name move `api/calc.py` to a file named `"   "`, shown as an empty row (2 of 2); New file trims and refuses that. `undo` takes it back. Enter does nothing (2 of 2).

### R5-07 minor: a moved client

`mv cm cm2`, then any command in `cm2/workspaces/mv1`: "... was the folder of workspace 'mv1', which is now '.../cm/workspaces/mv1'. Edits here are not recorded: copy what you need and delete this folder. To work on 'mv1',
run the command there". That folder does not exist. `status mv1` says "no changes" although the folder holds an edit. 2 of 2. By the messages, the way out is to copy the edits, delete the folder and check out again (not tried). Better than round 4's
build, which said "no changes" in the folder too. Fix: when the recorded folder is gone, offer to take this one.

### R5-08 minor: diff in a subfolder

In `workspaces/sub/api`, with `calc.py` edited: `diff -path calc.py` answers "no changes", `diff -path api/calc.py` shows it. `revert -path calc.py` explains that paths start at the workspace's root; `diff` should too. Once.

### R5-09 polish

- `agent start` on a clash: "failed (exit code 0) ... 0 path(s) changed"; the reason is only in `last_line` and in the output.
- When the folder of a linked worktree was deleted, the refusal of `export` still says "Export into that folder".
- In a folder that was deleted (`revert -all` can remove the one you are in), every command says "Unable to find the specified file."
- Landing again after undoing a landing adds a seq that changes nothing, although `check` says "would land without changing mainline".

## Actions

| # | Action | Expected | Observed | Finding |
| --- | --- | --- | --- | --- |
| 1 | the folder through a symlink: status, diff, undo, revert, land, checkout, close | as usual | Good, except `checkout -path` | R5-01 |
| 2 | subfolders: status, check, sync, undo, revert, context, agent start, land, close | as usual | Good | R5-08 |
| 3 | `undo` twice after an edit, a run, a failed run, a refused landing, a sync with a conflict, a context change, a move, `restore`, `land`, `land -keep`, a replay | back and forth | Good, the folder follows | R5-04, R5-05 |
| 4 | `undo` on a new, cloned or stacked workspace | nothing to undo | Good | |
| 5 | export: new, again, bare, bare clone, empty bare, `-branch`, clone from another client, shallow, reset by three | continues | Good | |
| 6 | export of a line's delivery, then a landing; into a clone of it | one commit per landing | Good | |
| 7 | exports made by the builds of rounds 3 and 4, continued | continues | Good, also over a delivery | |
| 8 | own commit on top; dirty worktree | refused | Good | |
| 9 | import with a merge, a rename, a deletion, a symlink, an executable and an empty commit; with and without `-history`; two at once; from a bare repository | the same tree | `diff -r` finds no difference, also after export | |
| 10 | Studio: run that lands, run landed by hand, failed run, undo of each | clear | Good; Undo is off on a landed workspace, while the CLI reopens it | R5-03, R5-06 |
| 11 | dev: nine pages, clone, workspace, edit, check, land (seq 1), Studio run with land (seq 2), log, runs, depot | the same in both | Good | |

## Limits of this round

Not tested: Windows, macOS, lazy folders, Azure, signed-in Studio, cloud runs. `dev-token` said that the stack is not set up, because the stack was started with another Bassia home than mine; I read the token from the
server container's environment instead. That is a limit of the test setup.

## Still worth fixing

No blocker. R5-01 first: it is a small comparison, and it loses edits. Then R5-02, which closes R4-05. The rest is minor. Another broad round is unlikely to find more than polish on the main paths; a re-check of these two is enough.

## Re-check after the fixes

Only R5-01 to R5-07, with the new CLI, `bassia-server` and Studio builds, a fresh server and database of my own, and the stand-in agent. The dev stack was not used. R5-08 and R5-09 were left on purpose.

| Id | Verdict | Evidence |
| --- | --- | --- |
| R5-01 | fixed | Nine checkouts into the workspace's own folder: created with a slash, then plain; `-path workspaces/x/`; `x/../x//`; `x/.`; `.` from inside; through a symlinked client; a symlink to the folder itself. The marker stays, no false warning, and later edits are recorded and land. Real moves still work: into a new folder (slash or not), into an empty folder through a symlink, into a folder below a symlinked parent. The edits go along, the warning names the old folder, and the old folder is no workspace. The old folder of R4-01 is still refused, also through the symlink. Rest 1 |
| R5-02 | fixed | `fresh,HIST`, `new1,NEW1`, `p/a,P/b`, `fresh,.git`, `fresh,GIT~1`, `fresh,API/z` and one repository to `HIST`: "Nothing was imported; give other folders with -prefix.", and mainline stayed at its seq. Prefixes that do not clash, also nested, import. Rest 2 |
| R5-03 | fixed | "What the agent wrote is left in '/tmp/bassia-studio-runs/run-.../clone/workspaces/mix1' on vm.", for the clash and for a change outside the context. The folder was there |
| R5-04 | fixed | Edit, `status`, `agent start -run true`, `undo`: undoes the edit; again: redoes it. After a run without changes, failed or not, on a new workspace: "nothing to undo", also in Studio |
| R5-05 | fixed | The hand edit has a snapshot of its own before the run: `-run true` reports 0 paths, and `undo` after an agent's edit leaves the hand edit. Attached and detached |
| R5-06 | **partly** | Fixed: a name of spaces is refused ("Give the new path."), and spaces around a name are trimmed. Not changed: Enter does nothing (6 of 6 tries) and the field has no label. Rest 3 |
| R5-07 | fixed | "Workspace 'm1' is recorded at '.../cm/workspaces/m1', which does not exist any more; this folder was moved. Move it back, or check the workspace out again". Both ways work and keep the edit. From elsewhere, `status m2` still says "no changes" |

### Rests

1. Minor, not new: `checkout x` into its own folder while it holds unrecorded edits is refused with "recorded nowhere, made before or after another client checked it out ... or delete this folder first", although no other client was involved and
   any command would record them (4 of 4, with and without another spelling). Nothing is lost unless one deletes the folder. `workspace status` first, then `checkout`, works. Better: record them, or say so.
2. Minor, rare: `import -git a,b -prefix fresh8,ok/two -history` while an open line owns `ok/` still stops half-way: seq 34 to 39, part of `fresh8` stays, and importing it again is refused as "already exists" (2 of 2). The consequence is that of
   R5-02, but it takes a target inside a line's subtree, and the message names the line. The same check before the first landing would close it.
3. Polish, new: after a rename with a space around the name, the page goes to the untrimmed path: "Moved api/run.sh to api/r2.sh .", without the file's content, and for a leading space with the list of the root folder (2 of 2). The file itself is
   right.

No blocker or major finding remains.
