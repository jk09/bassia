# UX journal, round 1

Tested on Linux as a first-time user, at da91b50. The CLI was built from this checkout and installed from its package. Studio was the
dev stack (127.0.0.1:5280), plus a server and Studio of my own on 18080 and 18280 for local runs and the stopped server.

## Summary

| Scenario | Verdict |
| --- | --- |
| 1. Install | **blocked** for the current version; friction for the release; the package installer is smooth |
| 2. Help | friction: `help <command>` fails for every one-word command and every group |
| 3. Create a monorepo | friction: two dead ends around PostgreSQL; import and reading are smooth |
| 4. Connect to a server | friction: the token message names a command that cannot work yet |
| 5. Work by hand | friction: the folder of a landed workspace; the rest is smooth |
| 6. Agentic runs in the CLI | smooth, apart from the missing-agent message |
| 7. Conflicts | friction: conflict markers can land; `lease release` reports false success; replay is smooth |
| 8. Studio, reading | friction: rewritten files show no content, no navigation in a narrow window, blank "not found" page |
| 9. Studio, working | friction: double clicks, replay lands unasked, failures without a reason; **blocked** for runs on the dev stack |
| 10. Across both | friction: a CLI command silently overwrites a Studio edit; the rest is smooth |
| 11. Export and clean up | friction: the exported folder looks as if every file was deleted |

| Id | Severity | Finding |
| --- | --- | --- |
| R1-01 | blocker | The current version cannot be installed or built from the documented steps: the submodule is missing |
| R1-02 | major | `bassia help <command>` fails for one-word commands and for groups |
| R1-03 | major | A failed `init` leaves a half-made monorepo that blocks the retry |
| R1-04 | major | `init` with `BASSIA_POSTGRES` does not store the connection, and the advised `config set` fails the same way |
| R1-05 | major | `clone` without a valid token advises a command that needs a clone |
| R1-06 | major | A file with its conflict markers still in counts as resolved and lands |
| R1-07 | major | `lease release` says "Released" for a wrong token or an unknown id |
| R1-08 | major | Edits in a landed workspace's folder are silently ignored, and its name cannot be reused |
| R1-09 | major | The default install is v1.1.0, which the README does not describe |
| R1-10 | major | Studio on the dev stack cannot start runs, and nothing says how to choose Studio's agent |
| R1-11 | major | An exported git repository shows every file as deleted |
| R1-12 | major | Double clicks in Studio start two runs and show a successful landing as "rejected" |
| R1-13 | major | A CLI command silently overwrites what Studio saved in the same workspace |
| R1-14 | major | "Replay on mainline" lands without saying so, under the old run's red "needs-replay" banner |
| R1-15 | major | A "rewritten" file shows no content in any diff view |
| R1-16 | major | Studio: saving a new file as `../evil` does nothing and says nothing |
| R1-17 | major | Studio: a failed run can show no reason |
| R1-18 | major | Studio has no navigation at 700 px or narrower |
| R1-19 | minor | An unknown Studio URL is a blank page |
| R1-20 | minor | `bassia-versions.ps1`: errors as exception dumps; a bare call waits at a prompt |
| R1-21 | minor | No suggestion for a mistyped command; `--version` is unknown |
| R1-22 | minor | `-human` text is full of backslashes; the help workflow lists the removed `web` |
| R1-23 | minor | Raw errors for a bad URL, a bad connection string, a wrong server and a stopped server |
| R1-24 | minor | `config set <key> <value>` fails; bad values are stored; `agent list -status bogus` is ok |
| R1-25 | minor | A taken or empty workspace name is reported as a folder that "is not empty" |
| R1-26 | minor | A missing agent program is not explained |
| R1-29 | minor | Refused landings give advice that does not fit |
| R1-30 | minor | Landings without an intent are blank rows; the log shows workspace ids, not names |
| R1-31 | minor | Studio: leases accept -5 minutes and pile up; unsaved text is lost without a question |
| R1-33 | minor | Nothing says how to get `bassia-server` and `bassia-studio` programs outside the scripts |
| R1-27 | polish | Texts name a setting and a command that do not exist |
| R1-28 | polish | Repeated undo reads "undo undo undo undo snapshot" |
| R1-32 | polish | Studio: small texts and links on empty and missing items |

Another round will find more than polish: several paths behind these findings (runs on the dev stack, per-user tokens in
Studio, line delivery, lazy folders) were not reached or only touched.

Not Bassia's fault: the refused telemetry host `dc.services.visualstudio.com` (proxy). Not tested: Windows, macOS, Azure,
Entra sign-in, a real coding agent, `feedback send` (it would file an issue), prompt runs that succeed in Studio (its
only agent is Claude Code, R1-10; successful runs used "a command").

## Findings

### R1-01 blocker: the current version cannot be installed or built

Steps: `pwsh scripts/bassia-versions.ps1 install main` (also `HEAD`); or a fresh clone and the README's `dotnet build`.
Expected: an installed CLI. Observed, both times:

```
warning MSB9008: The referenced project ../external/ContractExpressions/ContractCheck/ContractCheck.csproj does not exist.
error CS0246: The type or namespace name 'ContractCheck' could not be found
```

`git submodule update --init` helps a clone; only the reference's "Build" section says so. It cannot help the installer,
which builds in its own worktree. Fix: initialize submodules in that worktree; add the step to the README; have the build
stop with one line that names the command.

### R1-02 major: `bassia help <command>`

`bassia help init`, `help status`, `help workspace`, `help agent`, `help lease` and other groups, all exit 2:

```
error = "'bassia init' has no subcommand 'init'; it has ."
error = "'bassia workspace' has no subcommand 'workspace'; it has create, clone, checkout, ..."
```

The help itself, usage errors ("Run 'bassia help workspace'") and the README recommend this form. `init -help` and a bare
`workspace` work. Fix: resolve the topic without repeating its first word.

### R1-03 major: a failed `init` blocks the retry

`init -path x -postgres <wrong port, password or database>` fails with a clear reason, but leaves `x/.bassia/` with
`config.toml` and `repo.toml`. The corrected command then says "'x' is already inside the Bassia monorepo at 'x'", and
`config set` in it fails with the connection error. Only deleting `.bassia` helps. Fix: connect before writing, or
remove what was written.

### R1-04 major: `BASSIA_POSTGRES` and the circular advice

`BASSIA_POSTGRES=... bassia init` succeeds. In a new shell every command, also `config list`, says:

```
No local PostgreSQL is configured: set postgres.connection ('bassia config set -key postgres.connection -value <connection string>') or BASSIA_POSTGRES.
```

Running that very command gives the same error. Fix: let `config` work without a database; have `init` store the
connection, or say that it did not.

### R1-05 major: `clone` with a missing or wrong token

```
The server refused the request: set server.token (bassia config set -key server.token -value <token>) or BASSIA_SERVER_TOKEN.
```

There is no clone yet, so `config set` answers "not inside a Bassia monorepo". A missing and a wrong token read the same.
Fix, for `clone`: "The server needs a token: pass -token <token>", or "refused this token".

### R1-06 major: conflict markers land

`workspace sync` writes markers. Append any line, leave the markers, `workspace land`: "Landed workspace 'm2' at seq 20",
and `mainline cat hello.txt` shows `<<<<<<< workspace`. In Studio, "Edit merged..." then "Save merged" with nothing
changed says "Resolved api/src/calc.py (merged)." Seen three times. The reference says that editing resolves, but it is a
trap. Fix: while the marker lines Bassia wrote are still in the file, keep the conflict; offer an explicit override.

### R1-07 major: `lease release` reports false success

With a live lease of token 3: `lease release -id <id> -token 9`, `-token 1` and `-id bogus` all answer ok, "Released the
lease.", exit 0. `lease list` still shows it. Fix: say whether a lease was released, and why not.

### R1-08 major: the folder of a landed workspace

After `workspace land`, the folder stays. A new file there: `workspace status` is ok and never mentions it; `snapshot`
says "has no folder on this machine", which is untrue. `workspace create` under the same name fails with "is not empty",
though the reference says that landing frees the name. `undo` there reopens the workspace, saying only "Undid 'landed at
seq 10'". Fix: say after landing that the folder is no longer tracked and how to go on (`-keep`, `close -remove`, a new
workspace); warn in `status` when the folder differs; name `close <name> -remove` in the create error.

### R1-09 major: the default install is an old release

`/bassia-install` and `install -Prerelease` give v1.1.0 (2026-11-06). It has no `-context`, `line`, `workspace conflicts`,
`token` or `whoami`, which the README and reference use, and it still has `web`. Fix: tag a release; until then say in the
README which version it describes; have `install` say how far the tag is behind the checkout.

### R1-10 major: no agentic runs in the dev stack's Studio

The README offers "Studio one click away". Its **New run** opens a page that says only "Runs are not configured: start
Studio with -run-host local or -run-host aca.", which a dev-stack user cannot do: `dev-up` documents no such switch.
With my own Studio and `-run-host local`, a prompt ran the default agent: "/bin/sh: 1: claude: not found". Each run makes
a fresh clone, so no client's `agent.command` applies, and no document says how to set it for Studio. Fix: a `dev-up`
switch for local runs and the agent; a documented agent setting for Studio; hide or disable **New run** without a host.

### R1-11 major: the exported repository looks destroyed

After `export -git <new dir>` the folder has a full history and no files; `git status` lists every file as "deleted",
staged. A commit there would delete everything. Fix: check the branch out (or make it bare), or say what to run.

### R1-12 major: double clicks

- **Start the run**: two runs start, each time (2 of 2). With a paid agent this costs twice. With a workspace name given, the
  page shows the second one: "job-failed", "(no output)", while the first ran.
- **Land, Yes**: the landing succeeds, the page shows a red "rejected Workspace 'dbl1' is landed; only an open workspace
  can land." (3 of 3), and the operation log is listed twice (2 of 3).
- **Save** a new file: saved, then "'notes.txt' was created in workspace 'web-edit' since you opened it; your text is kept".

**Create** a workspace is fine. Fix: disable a button from its first click until the action ends.

### R1-13 major: the CLI overwrites Studio's edit

One file, changed in Studio (saved) and in the CLI folder (not yet snapshotted). The next `workspace status` snapshots the
folder over Studio's version, with ok and no warning. Seen twice. `workspace log` still holds it. Studio guards the other
direction. Fix: when the workspace moved elsewhere since the folder's last snapshot and both changed a path, stop or warn.

### R1-14 major: replay in Studio

The question is "Run the same task again on the newest mainline (same change)?". After Yes the result is landed at once
("Landed workspace 'rb-replay205826' at seq 9"), though the first run did not have land-when-done. Seen twice. The new
run's page keeps the first run's red banner "needs-replay 1 path(s) changed on mainline since seq 7". Its task reads "replay
of w3bc29faa9b". Fix: say or ask about landing; clear the banner; show the original task.

### R1-15 major: rewritten files cannot be reviewed

A one-line file changed from `p1` to `A`: Studio, unified and side by side, shows only "rewritten: 0% of lines kept, 1 -> 1
lines". The README promises such files are "reviewed as rewritten, side by side". Fix: show both versions, at least for small
files.

### R1-16 major: a refused file name gives no message

In a workspace's files, New file `../evil`, Save: the editor stays, nothing is said. Seen with a single and a double
click. `api`, an existing folder, says "'api' was created in workspace 'single' since you opened it", which is untrue. Fix:
check the name when **Create...** is pressed.

### R1-17 major: failed runs without a reason

A run whose agent wrote outside its context: "failed", "The job's bassia command exited with 1.", exit code 0, "0 changed
files". The CLI's log has the reason ("1 path(s) outside the workspace's context-spec 'api/' ..."); Studio's output does not.
A run refused before it starts: "job-failed", "(no output)". A run stopped on request also says "exited with 1". Fix: send
the command's `error` with the final status and show it.

### R1-18 major: no navigation in a narrow window

At 700 and 390 px the side menu is gone and nothing replaces it; only the title links home. Tables scroll the whole page
sideways. Fix: a menu button or a row of links.

### R1-19 minor: blank page for an unknown URL

`/nonsense`, `/workspace/nope`, `/log/abc`: 404, white page, no title. Fix: a not-found page inside the layout.

### R1-20 minor: the version manager's errors

`install v9.9.9`, `use nope`, `uninstall` print the right sentence inside a PowerShell exception with source lines; a failed
build prints all compiler errors in one paragraph. A bare call waits at "Command:". Fix: print the message alone; show usage.

### R1-21 minor: typos and `--version`

`wrkspace`, `ws`, `land`, `diff`, `push`: "Unknown command 'land'. Run 'bassia help' for every command." Fix: name the
nearest command (`workspace land`); accept `--version`.

### R1-22 minor: `-human`

`- **usage:** bassia \[-C \<path\>\] \<command\>` on a terminal. `workspace diff -patch -human` puts a list of ids and sizes
before the patch. The workflow says "lease list, web: look at everything". Fix: code spans for usage; patch first; drop `web`.

### R1-23 minor: raw errors

- `clone -from nonsense`: "Bassia stopped unexpectedly (UriFormatException: Invalid URI: ...)"
- `init -postgres garbage`: "Bassia stopped unexpectedly (ArgumentException: Format of the initialization string ...)"
- `clone -from <Studio's URL>`: "The server answered 404: Not Found"
- any command with the server stopped: "Connection refused (127.0.0.1:18080)", without naming the bassia-server

Fix: validate the input; say "cannot reach the bassia-server at <url>".

### R1-24 minor: values that are not checked

`config set lease.ttl abc`: "Option '-key' is required". `config set -key lease.ttl -value abc`: stored. `agent list -status
bogus`: ok, "0 run(s) bogus". Fix: accept key and value as arguments; check values.

### R1-25 minor: workspace names

`create fix-calc` while it is open: "'.../workspaces/fix-calc' is not empty; a workspace needs a new or empty directory."
`create -name ""`: the same, about `workspaces`. Studio says it well: "A workspace named 'dup' is already open". Fix: check the
name first.

### R1-26 minor: a missing agent

"failed (exit code 127) ... 'bassia workspace check ...' tells whether it can land", and an empty workspace stays open. Fix:
"The agent '<program>' was not found; set agent.command".

### R1-27 polish: names that do not exist

`install.sh` mentions `merge.resolver` (the reference has `merge.semantic_driver`); `bassia-server --help` mentions 'bassia
server token' (it is `bassia token`).

### R1-28 polish: repeated undo

"undo undo undo undo snapshot: api/docs/manual.md, ...". Fix: "undo" and "redo" of the original operation.

### R1-29 minor: advice after a refused landing

A hand-edited workspace is told "replay the task ... ('bassia agent replay')"; that command then refuses: "has no replay
recipe". `land` lacks the `next` key that `check` has. "The landing does not hold the leases it needs." does not name `lease
acquire`. `export` into an unrelated repository prints `git fast-import` text. The conflicts page says "The workspace stores
conflicts: open it and keep a side" before any sync stored one. Studio quotes CLI commands where it has buttons. Fix: advise
by what the workspace is, and put `next` on every refusal.

### R1-30 minor: landings that say nothing

Landing without an intent gives no hint; the log then has blank rows and the export "(no intent)". Studio's log shows
`w284dff3e3e`, unlinked, for the workspace. Fix: default the intent to the workspace's name; show and link names.

### R1-31 minor: leases and unsaved text in Studio

Acquire with -5 minutes leases for one minute; acquiring again for the same workspace and prefix adds a second and a third
lease. Leaving a file being edited drops the text without a question. Fix: check the time; renew instead; ask before leaving.

### R1-32 polish: empty and missing items in Studio

An empty monorepo offers no next step (import, clone). "execute on no run host". `/runs/nope` shows action buttons and an
empty output. `/lines/x` is titled "Line x" with a workspace message. The newest seq links to a next one that does not
exist. "allthe paths this workspace contains" lacks a space.

### R1-33 minor: where the server and Studio come from

The README and reference show `bassia-server ...` and `bassia-studio ...` lines but not how to get the programs, nor how to
open Studio on the server of the local workflow (`bassia-local-cloud.ps1 import`). I published both projects from source.

## Actions

Paths are shortened: `$W` is the work folder. "CLI" is the current checkout's build (da91b50), installed from a package,
unless v1.1.0 is named.

### 1. Install

| # | Action | Expected | Observed | Finding |
| --- | --- | --- | --- | --- |
| 1 | `bassia-versions.ps1 check`, `available`, `list` | requirements, tags | Clear. The checkout had no tags; the script fetched them from origin and named v1.1.0 `latest` | |
| 2 | `install` | the version the README describes | Installs v1.1.0 (2026-11-06) in under a minute; its CLI lacks `-context`, `line`, `workspace conflicts`, `token`, `whoami` | R1-09 |
| 3 | `install -Prerelease` | the latest pre-release (README step 1) | "v1.1.0 is already installed": no newer pre-release exists | R1-09 |
| 4 | `install main -NoUse`, `install HEAD` | the current version | Build fails, about 40 lines of CS0246 `ContractCheck` in one exception | R1-01 |
| 5 | fresh `git clone`, `dotnet build` (README "build it yourself") | builds | Build FAILED, same cause | R1-01 |
| 6 | `git submodule update --init` (found in the reference, "Build"), `New-BassiaPackage.ps1 -Rid linux-x64` | a package | Works | |
| 7 | package `install.sh --check` with no git and no .NET on PATH | says what is missing | Names each, with the per-user install command; exit 1 | |
| 8 | `install.sh`, again, `--bogus` | installs, idempotent, usage | All good; prints the full path to use until a new terminal | R1-27 |
| 9 | login shell: `bassia version` | on PATH | Works | |
| 10 | bare script, `bogus`, `install v9.9.9`, `use nope`, `uninstall` | usage or a short error | Bare: waits at a `Command:` prompt. Others: right text inside a PowerShell exception with source lines | R1-20 |
| 11 | `install.sh --uninstall v1.1.0`, `nope` | removes; error | Good | |
| 12 | README local workflow: `bassia-local-cloud.ps1 up`, `import -History -Clone`, `server-status`, `down -Purge` | a server with the repositories | Works, 35 s once built; my first `import` was cut off by my own time limit | R1-33 |
| 13 | `install.sh --uninstall all` | nothing left | Good: the profile line and versions are gone | |

### 2. Help

| # | Action | Expected | Observed | Finding |
| --- | --- | --- | --- | --- |
| 1 | bare `bassia` at a terminal | short help | Good, three next commands | |
| 2 | `help`, `help -all`, `--help`, `-h`, `<command> -help` | help | Good | |
| 3 | `help init`, `help status`, `help workspace`, `help agent`, ... | that command or group | Fail, exit 2: "'bassia init' has no subcommand 'init'; it has ." | R1-02 |
| 4 | `help workspace land` | the command | Good, with examples | |
| 5 | `wrkspace list`, `workspace lst`, `land`, `diff`, `push`, `ws list` | a suggestion | "Unknown command" with no suggestion | R1-21 |
| 6 | `log`, `branch`, `commit`, `web` | what replaced it | Good | |
| 7 | `--version` | the version | Unknown command, exit 2 | R1-21 |
| 8 | unknown switch, missing value, `-limit abc` | usage | Good | |
| 9 | `help -human` | readable | Backslashes before every `[`, `<`, `*`; the workflow still lists the removed `web` | R1-22 |

### 3. Create a monorepo

| # | Action | Expected | Observed | Finding |
| --- | --- | --- | --- | --- |
| 1 | `status` outside a monorepo | says so | Good, exit 0 | |
| 2 | `init` with no PostgreSQL configured | what to do | Clear message with an example connection string | |
| 3 | `init -postgres` with a wrong port, password or database | error; can retry | Error is clear, but the folder is left half-made and the retry is refused | R1-03 |
| 4 | `init -postgres garbage` | "not a connection string" | "Bassia stopped unexpectedly (ArgumentException ...)" | R1-23 |
| 5 | `init` with `BASSIA_POSTGRES`, then a new shell | works | Every command fails; the command the message names fails the same way | R1-04 |
| 6 | twice; inside another; non-empty folder | refused | Good | |
| 7 | `import -git` one repo from GitHub, two local ones with `-history`, a repeat, a missing one | imports; clear errors | Good | |
| 8 | `mainline log`, `ls`, `cat`, `show`, `changed`, bad paths and seqs | results; clear errors | Good | |

### 4. Connect to a server

| # | Action | Expected | Observed | Finding |
| --- | --- | --- | --- | --- |
| 1 | `clone` with no token, with a wrong token | "pass -token" | Both: "set server.token (bassia config set ...)", which needs a clone first | R1-05 |
| 2 | port with no server; unknown host | cannot reach it | Clear enough | |
| 3 | `-from nonsense` | invalid URL | "Bassia stopped unexpectedly (UriFormatException ...)" | R1-23 |
| 4 | `-from` Studio's URL | "that is not a bassia-server" | "The server answered 404: Not Found" | R1-23 |
| 5 | non-empty folder; same folder twice; inside a clone | refused | Good; failed clones leave nothing behind | |
| 6 | `status`, `whoami`, `config list` | who and where | Good; the token is masked | |
| 7 | `config set lease.ttl abc`, `config set -key lease.ttl -value abc` | works or refuses the value | First: "Option '-key' is required". Second: stores `abc` | R1-24 |

### 5. Work by hand

| # | Action | Expected | Observed | Finding |
| --- | --- | --- | --- | --- |
| 1 | `workspace create`, edit, `status`, `diff -patch`, `describe`, `check` | works | Good | R1-22 |
| 2 | `undo` repeatedly, `log`, `restore -op` | back and forth | Works; entries read "undo undo undo undo snapshot" | R1-28 |
| 3 | `land` | next seq | Good | |
| 4 | edit the folder after landing; `status`, `check`, `snapshot` | told it is no longer tracked | `status` is ok and never mentions the new file; `snapshot` says the workspace "has no folder on this machine" | R1-08 |
| 5 | `create` under the landed name | works (docs: landing frees the name) | "is not empty" | R1-08 |
| 6 | `undo` in the landed workspace | refused or explained | Reopens it; the message does not say so | R1-08 |
| 7 | `create` with an open workspace's name; with an empty name | "name taken"; "name needed" | Both say a folder "is not empty" | R1-25 |
| 8 | land with no changes; `close -abandon -remove`; `mainline restore` | clear | Good | |

### 6. Agentic runs in the CLI

The first attempt at the missing-agent test would have used the default agent command. `claude` is on this machine's
PATH, so it would have started Claude Code, which this test must not do. The harness refused that command before it ran.
The case was tested with a path that does not exist instead.

| # | Action | Expected | Observed | Finding |
| --- | --- | --- | --- | --- |
| 1 | `agent start` with nothing to do | usage | Good | |
| 2 | `agent.command` naming a missing program, attached and detached | "agent not found, set agent.command" | "failed (exit code 127) ... 'workspace check' tells whether it can land"; an empty workspace stays open | R1-26 |
| 3 | attached, attached with `-land`, a failing run | result, landing, failure | Good | |
| 4 | detached; `list`, `show`, `logs`, `wait -timeout`, `stop`, `stop` again | follow it | Good | |
| 5 | `agent list -status bogus` | error | ok, "0 run(s) bogus" | R1-24 |

### 7. Conflicts

| # | Action | Expected | Observed | Finding |
| --- | --- | --- | --- | --- |
| 1 | two runs on one file; `check`, `land`, `conflicts`, `agent replay -land` | replay lands both | Good | |
| 2 | the same with a hand-edited workspace | "sync and resolve" | Told to replay first; `agent replay` then refuses, naming sync | R1-29 |
| 3 | `sync`, land while unresolved, resolve, land | refused, then lands | Good | |
| 4 | `sync`, append one line and leave the markers, `land` | still unresolved | Lands: `<<<<<<<` markers are on mainline at seq 20 | R1-06 |
| 5 | textmerge rule for `*.md`; policy `conflict` | merges; stores | Good | |
| 6 | required lease: land without, acquire, overlap, land with | refused, then lands | Works; the refusal does not say how to get a lease | R1-29 |
| 7 | `lease release` with a wrong token, with id `bogus` | refused | "Released the lease.", ok; the lease is still live | R1-07 |
| 8 | stack with `-on`, land top first, then in order | refused, then lands | Good | |

### 8. Studio, reading

| # | Action | Expected | Observed | Finding |
| --- | --- | --- | --- | --- |
| 1 | every navigation page, empty monorepo | what to do first | All load; clear explanations; no first step | R1-32 |
| 2 | every page with 24 landings | content | All load; titles are right; log rows without an intent are blank | R1-30 |
| 3 | a landing, unified and side by side | the change | Good, except files counted as rewritten | R1-15 |
| 4 | depot at a seq, a folder, a missing path, seq 99 | content or a message | Good messages | R1-32 |
| 5 | unknown URLs; missing run, line and workspace | a not-found page | Blank page for unknown URLs; messages for the others | R1-19, R1-32 |
| 6 | windows of 700 and 390 px | usable | No navigation | R1-18 |
| 7 | server stopped (my own) | a message | "The bassia-server is unreachable or refused the request: Connection refused" on each page; recovers when it is back | |

### 9. Studio, working

| # | Action | Expected | Observed | Finding |
| --- | --- | --- | --- | --- |
| 1 | new workspace: no name, `bad/name`, taken name, double click | messages; one workspace | Good | |
| 2 | edit and save a file; new file; delete asks first | works | Good | |
| 3 | new file named `../evil`, `api` | refused with a reason | Silence; a wrong reason | R1-16 |
| 4 | save, land, start a run with a double click | done once | See the finding | R1-12 |
| 5 | leave a file with unsaved text | a question | Text is gone | R1-31 |
| 6 | Check, Land, once each | lands | Good, links the seq | |
| 7 | New run on the dev stack | a run | "Runs are not configured" | R1-10 |
| 8 | prompt run on my Studio, no `claude` on its PATH | the reason | "claude: not found" in the output | R1-10 |
| 9 | command runs: succeed, land, live output, stop, fail | follow each | Good; stop within seconds | R1-17 |
| 10 | run with context `api/` that writes `web/bad.txt` | the reason | Failed without one | R1-17 |
| 11 | conflicting run: Land, Replay on mainline | replayed | Replayed and landed unasked, under a stale banner | R1-14 |
| 12 | Discard | abandons | Good, asks first | |
| 13 | lease: no workspace, -5 minutes, twice, release | checks | First is caught, the others not | R1-31 |
| 14 | new line without rules, then `api/`; contexts lookup | a message; a line | Good | |

### 10. Across both

| # | Action | Expected | Observed | Finding |
| --- | --- | --- | --- | --- |
| 1 | conflict made in the CLI; seen, synced and resolved in Studio; back in the CLI | carries over | Good: the CLI folder follows | R1-06 |
| 2 | Studio workspace: `checkout`, edit and land in the CLI | works | Good | |
| 3 | Studio run: `agent logs`, `agent list` in the CLI; CLI runs in Studio | visible | Good | |
| 4 | the same file changed on both sides | a warning | The CLI's version replaces Studio's silently | R1-13 |

### 11. Export and clean up

| # | Action | Expected | Observed | Finding |
| --- | --- | --- | --- | --- |
| 1 | `export -git` to a new folder, again | git history; up to date | History is right; the folder holds no files and `git status` stages every file as deleted | R1-11 |
| 2 | `export` into an unrelated repository | refused, clearly | Refused, with raw `git fast-import` text | R1-29 |
| 3 | `scrub`, `gc -dry-run`, `gc` locally and in a clone | work, or say where | Good | |
| 4 | `workspace close -abandon -remove` | discards | Good | |
