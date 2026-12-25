# UX journal, round 2

Tested on Linux as a first-time user. The CLI was the working tree's build (da91b50 plus the uncommitted changes); the installer
was tested with HEAD and v1.1.0. Studio was the dev stack (5280, started with `dev-up -Agent`), plus a server (18181) and Studios
of my own from the same build: admin with local runs (18280), the same bound to 0.0.0.0 (18281), and two on a service token, as a reader
(18282) and a contributor (18283).

## Summary

| Scenario | Verdict |
| --- | --- |
| 1. Install | smooth |
| 2. Help | smooth |
| 3. Create a monorepo | smooth |
| 4. Connect to a server | smooth with a right, wrong or missing token; friction when starting `bassia-server` on a bad database |
| 5. Work by hand | friction: `close -remove` deletes edits that were never recorded |
| 6. Agentic runs in the CLI | smooth, apart from an agent named by a path that does not exist |
| 7. Conflicts | smooth |
| 8. Studio, reading | smooth, including narrow windows and a stopped server |
| 9. Studio, working | **blocked** for following and controlling runs on the dev stack; smooth on a Studio bound to 127.0.0.1; friction when saving a new file |
| 10. Across both | **blocked** with per-user tokens (`workspace checkout`); smooth with the shared token |
| 11. Export and clean up | friction: an export over someone's git commit is not mainline's tree |
| Extra: lines, contexts, roles | smooth from creation to delivery in both; minor findings |

| Id | Severity | Finding |
| --- | --- | --- |
| R2-01 | blocker | On the dev stack a run stays "starting" for ever: no output, and Land, Replay and Discard stay off |
| R2-02 | blocker | `workspace checkout` in another client always fails with a per-user token |
| R2-03 | major | Studio: saving a new file asks "Your text is not saved. Leave and lose it?" |
| R2-04 | major | `workspace close -remove` on a landed workspace deletes unrecorded edits without a word |
| R2-05 | major | `export -git` onto a branch with someone's commit says ok, but the result is not mainline's tree |
| R2-06 | minor | A missing agent named by a path still fails with exit code 127 and leaves a workspace open |
| R2-07 | minor | Studio: after landing into a line, the "seq 3" link opens mainline's seq 3, an unrelated landing |
| R2-08 | minor | Studio: Runs does not show new runs until reloaded; a run never says that it landed or was replaced |
| R2-09 | minor | `bassia-server` on an unusable PostgreSQL prints a stack trace, or hangs without a word |
| R2-10 | minor | An edit to a read-only file blocks every command, also `undo`; Studio refuses it only at Save |
| R2-11 | minor | Studio's Leases page says an exclusive lease keeps others from landing; it only warns |
| R2-12 | minor | Refusals by role or token show REST paths, or advice for a clone inside Studio |
| R2-13 | minor | Studio saves `.bassia-workspace` and `.git/config` as files of the workspace |
| R2-14 | minor | A landing refused because of a line does not name the line and has no `next` |
| R2-15 | minor | Importing an empty git repository prints git's own error or its whole usage text |
| R2-16 | minor | Studio: a long prompt in New run is lost without a question when leaving the page |
| R2-17 | polish | Small texts, missing spaces, Enter in forms, ids in place of names |

## Round 1 re-checked

| Id | Verdict | Observed |
| --- | --- | --- |
| R1-01 | fixed | `install HEAD` fetches the submodules and installs; a fresh clone with the README's `git submodule update --init` builds |
| R1-02 | fixed | `help init`, `status`, `workspace`, `agent`, `lease`, `import` all answer |
| R1-03 | fixed | A wrong password or a bad connection string leaves nothing behind; the retry works |
| R1-04 | fixed | `init` says that the connection is not stored; the advised `config set` works |
| R1-05 | fixed | "needs a token: pass -token" and "refused this token" are told apart |
| R1-06 | fixed | Markers left in a file: status `conflict`, `land` refused, `-allow-markers` works; Studio refuses "Save merged" |
| R1-07 | fixed | Wrong token, unknown id and second release fail, exit 1 |
| R1-08 | fixed | Landing, `status`, `snapshot`, `create` and `undo` say what is going on. But see R2-04 |
| R1-09 | fixed as agreed | No new tag; the README names `install HEAD`, and `install` says "v1.1.0 is 96 commits behind this checkout" |
| R1-10 | **partly** | New run is offered and the agent can be set, but on the dev stack its state never reaches Studio (R2-01) |
| R1-11 | fixed | Files are checked out, `git status` is clean; a dirty tree is refused |
| R1-12 | fixed | Double clicks on Start the run, Yes, Save, Create, Deliver, Acquire: done once, right message |
| R1-13 | fixed | A warning names the path and the operation with the other version; the reverse direction follows Studio |
| R1-14 | fixed | Replay and "Replay and land" are separate, each question says what happens; no stale banner; the task is the original one |
| R1-15 | fixed | Rewritten files show both versions, unified and side by side |
| R1-16 | fixed | `../evil`, `api`, an empty and an existing name are each refused with the reason |
| R1-17 | fixed | "why it failed" gives exit code, context violation, taken name |
| R1-18 | fixed | At 700 and 390 px the links are a row at the top; wide tables scroll by themselves. Only a file's toolbar still overflows at 390 px |
| R1-19 | fixed | "Not found" inside the layout, status 404 |
| R1-20 | fixed | One line per error; a bare call prints the usage, exit 2 |
| R1-21 | fixed | Suggestions for commands and switches; `--version` works |
| R1-22 | fixed | No backslashes; the patch prints on its own; `web` is gone |
| R1-23 | fixed | Each case names the address or the value. `bassia-server` itself: R2-09 |
| R1-24 | fixed | Key and value as arguments; bad values and `-status bogus` are refused |
| R1-25 | fixed | "already open", "needs a name" |
| R1-26 | **partly** | Fixed for a name on the PATH (`nope-agent`), not for a path (`/nope/agent`): R2-06 |
| R1-27 | fixed | Neither name appears any more |
| R1-28 | fixed | "undo snapshot: a1.txt", "redo snapshot: a1.txt" |
| R1-29 | fixed | Advice fits hand-edited and agent workspaces, leases, export; `next` is there. One refusal still lacks it: R2-14 |
| R1-30 | **partly** | Mainline says "land noint". Studio's log links the workspace but still shows `w81fa5e5f4c`; line logs still say "(no intent)" |
| R1-31 | **partly** | Lease checks and renewal are right, and leaving an edited file asks. The question also comes at a wrong moment (R2-03) and is missing in New run (R2-16) |
| R1-32 | **partly** | First steps on the empty overview, run and line not-found texts are good. "allthe paths this workspace contains" still lacks its space |
| R1-33 | fixed | README and reference say how to publish or run both; `dotnet publish Bassia.Studio` as documented works |

## Findings

### R2-01 blocker: runs on the dev stack never leave "starting"

Dev stack with runs on. New run, a prompt, Start. The run page stays at "starting", "Output live (waiting for the first output)", with
Land, Replay and Discard disabled. The CLI shows the same run as `succeeded` within a second, and with land-when-done it has landed. 2 of 2
finished runs were still "starting" many minutes later. A stopped run said "starting / Stopping…" for a while and then "stopped".

Cause: the job is told `BASSIA_REPORT_URL=http://0.0.0.0:5280/runs/report/<run>`, the address Studio *listens* on. Reproduced outside
Docker: a Studio with `-url http://0.0.0.0:18281` shows the same; adding `-public-url http://127.0.0.1:18281` cures it, and so does `-url
http://127.0.0.1:...`. Nothing in the job's or Studio's log says that reports fail. A way round: the workspace's page has a working Land.
Fix: for a wildcard address, report to 127.0.0.1 (or set the public URL in `compose.dev.yml`); log failed reports; let the page fall back
on the run's record, which the CLI reads correctly.

### R2-02 blocker: `workspace checkout` with a per-user token

Alice (contributor) creates `al2` in one clone and runs `workspace checkout al2` in her second one:

```
The server answered 403: The operation names 'no one' as its agent, but the token is 'alice's: set user.id (bassia config set -key user.id -value alice) or BASSIA_USER to 'alice'.
```

`user.id` is already `alice`, so the advice leads nowhere. The same for `agent start -workspace <hers>` in the second clone, for an
admin, and for a workspace that Carl made in Studio and wants in his clone. With the shared token it works, and the log then shows an operation
"move" by "-". Fix: record the acting user as the agent of the move.

### R2-03 major: a false alarm when saving a new file

In a workspace's Files: New file `web/s1.txt`, Create…, type, Save (one click). A dialog asks "Your text is not saved. Leave and lose
it?". 7 of 7, also on the dev stack. The file *is* saved, whichever button is pressed; with Cancel the page stays on the folder. Saving
an existing file does not ask. Fix: clear the unsaved state before moving to the new file's address.

### R2-04 major: `close -remove` deletes work

Land a workspace, create `new.txt` in its folder, `workspace close l3 -remove`: "Workspace 'l3' is landed and its folder is removed. Its
operations stay recoverable until retention ends." The file is gone and in no operation. Twice. The landing message and the error of
`workspace create l3` both recommend this command. Fix: when the folder differs from what was landed, refuse and list the paths, with a
switch to go ahead.

### R2-05 major: an export that is not mainline

Export to a new folder, commit a change to `z.txt` there, land something else, export again: "Exported seq 11..11 as 1 commit(s) ... Its
files are checked out." `git show HEAD:z.txt` is `stray`; mainline has `z`. Twice. For uncommitted changes the refusal even advises "Commit
or stash them", which leads here. The first export onto a foreign branch is refused rightly. Fix: refuse when the branch's head is not the
last exported commit, and drop "Commit" from the advice.

### R2-06 minor: a missing agent named by a path (R1-26)

`agent.command` = `/nope/agent`: "Run ... failed (exit code 127) in workspace 'hi-v4ru6k': 0 path(s) changed. 'bassia workspace check ...'
tells whether it can land.", and an empty workspace stays open. The reference says the program is checked before anything is created. 4 of
4, attached and detached. Fix: check paths as well as names.

### R2-07 minor: the link after landing into a line

"Landed workspace 'lt-3' into line 'api-team' at line seq 3 (...) seq 3" links to `/log/3`, which is "web: first page". Fix: link the line.

### R2-08 minor: Runs is not live, and a run does not say what became of it

Overview, Workspaces and Leases showed a new CLI run or workspace at once; `/runs`, open in a tab, showed neither a CLI run after 20 s nor a run
started in another tab after 10 s; a reload did. After a run landed by hand, or was replaced by a replay, its page (reloaded) says "succeeded" with every
button disabled and no reason, and the Runs table has no such column; `agent list` has LANDED. Fix: refresh on workspace
events; show "landed at seq 5" or "replaced by cf-b-replay...".

### R2-09 minor: `bassia-server` on an unusable database

A missing database, wrong password or closed port: "Unhandled exception. Npgsql.PostgresException ..." with 20 lines of stack and exit 134. A
connection string whose `Search Path` names a schema that does not exist: no output at all, and nothing is served (over a minute, then 40 s in
a second try); `bassia init` accepts the same string. Fix: the CLI's own sentences for these cases; create or refuse the schema.

### R2-10 minor: no way back from an edit to a read-only file

Context `api/,~web/`, then a change to `web/style.css` in the folder. `status`, `sync`, `undo` and `restore -op 0` all answer "... Make them
writable (...) or undo those changes." `workspace undo` is the obvious way to do that and refuses too, and `checkout` says the folder is not empty.
What is left is widening the context or copying the file from `mainline cat`. In Studio such a file is marked read-only, yet has Edit, Rename and
Delete; the refusal comes at Save. Fix: name a command that puts the files back; disable the buttons.

### R2-11 minor: what Studio says about leases

"Exclusive leases keep other workspaces from landing there." With `web/` leased exclusively by `lv1`, four other workspaces landed changes
there, each with only a warning ("leased exclusively by workspace w7f46e79b63", an id, not the name). The reference has it right: advisory unless
`.bassia.toml` requires them. Fix: say that.

### R2-12 minor: refusals that speak REST

- A reader's `workspace create`: "The server answered 403: 'rita' is a reader: PUT /api/v1/objects/5cfed856... changes the monorepo and
  needs the contributor role."
- Studio started with a wrong token: "this clone's token is wrong, expired or revoked. Set server.token ('bassia config set ...')". It is
  Studio's `-token`.
- Carl reading Alice's workspace: "Another client checked workspace 'al1' out ... brings it back here", though it never was there.

### R2-13 minor: reserved names in Studio

New file `.bassia-workspace` and `.git/config` are saved as files. In a checkout the first is replaced by the marker and leaves the workspace at the
next command; the second is written to the folder and listed as a change to land. The reference says neither is ever snapshotted. Fix: refuse them.

### R2-14 minor: refused because of a line

"Workspace 'c2' changes 1 path(s) that open lines own (web/c2.txt); only a line lands its subtree on mainline: make the change in a
workspace on the line." The reference promises the line's name. There is no `next`. Fix: name it and add `bassia workspace create <name> -on <line>`.

### R2-15 minor: an empty repository

`import -git <empty repo>`: "git log -1 --format=commit %H ... failed: fatal: your current branch 'main' does not have any commits yet".
With `-history`: the 40-line usage of `git rev-list`. Fix: "'x' has no commits to import".

### R2-16 minor: a prompt is lost

New run, type a prompt, click any link: the page changes, no question. Files and merged text do ask. Fix: guard this form too.

### R2-17 polish

- "allthe paths this workspace contains", "~web/ read-onlythe paths ..."; "pre-reconciled).seq 5"; no space between a run's id and its badge.
- Studio's logs show workspace ids, not names; line logs say "(no intent)" where mainline says "land <name>".
- Enter does nothing in New workspace, New line and New file.
- New line quotes a CLI switch (`-context "api/,~*"`) and answers an empty context with "not 'all'". Start the run without a prompt:
  "Give the run exactly one of a prompt and a command."
- A closed line's page still says "only this line lands these paths on mainline"; a delivery reads "Landed workspace 'api-team'".
- `ws list` suggests `mainline ls`. `/log/99` links to a seq 98 that does not exist. "stopped (exit code -)". `devdrive status` ends in "..".
- A reader sees New workspace, Stack on this and Clone, which then refuse.

## Actions

`$W` is the work folder. "own" is my server and Studio.

### 1. Install

| # | Action | Expected | Observed | Finding |
| --- | --- | --- | --- | --- |
| 1 | `bassia-versions.ps1` bare, `bogus`, `install v9.9.9`, `use nope`, `uninstall`, `check` | usage or one line | As expected | |
| 2 | `install HEAD`, `install` | the checkout; the release, and how old it is | Both work; the second notes 96 commits | |
| 3 | login shell, `list`, `use`, `uninstall` of the default, `uninstall -All` | switches; refuses; cleans | Good; the profile line is gone | |
| 4 | fresh clone, submodule step, `dotnet build`, `dotnet publish Bassia.Studio` | builds | 0 errors; the program is there | |

### 2. Help

| # | Action | Expected | Observed | Finding |
| --- | --- | --- | --- | --- |
| 1 | `help`, `help -all`, `help <command>` and `<group>`, `help -human`, `--version` | help | Good | |
| 2 | `wrkspace`, `workspace lst`, `land`, `diff`, `stauts`, `ws list`, `land -kep` | a suggestion | Good, `ws` aside | R2-17 |

### 3. Create a monorepo

| # | Action | Expected | Observed | Finding |
| --- | --- | --- | --- | --- |
| 1 | `init` with a wrong password, garbage, nothing, `BASSIA_POSTGRES`; then `config set` in a new shell | clear; can retry | Good | |
| 2 | `import` one from GitHub, two local with `-history`, a missing path | imports; an error | Good | |
| 3 | `import` a repository without commits | says so | git's text | R2-15 |

### 4. Connect to a server

| # | Action | Expected | Observed | Finding |
| --- | --- | --- | --- | --- |
| 1 | `clone` with no, wrong and right token; `nonsense`; Studio's address; a closed port | clear | Good | |
| 2 | own `bassia-server` on a good, a missing and a misconfigured database | starts, or says why | Starts; stack trace; hangs | R2-09 |
| 3 | `token issue` for four roles, bad role, no user, negative days; `list` | tokens; clear errors | Good | |
| 4 | clones for alice, carl (contributors), ada (admin), rita (reader); `whoami` | who I am | Good; `user.id` is set | |
| 5 | carl lands, undoes, closes, leases for alice's workspace; issues a token; poses as alice | refused | Refused, clearly | |
| 6 | rita creates, lands, starts a run | refused | Refused, with a REST path | R2-12 |
| 7 | ada lands alice's workspace | lands | Good, by alice | |

### 5. Work by hand

| # | Action | Expected | Observed | Finding |
| --- | --- | --- | --- | --- |
| 1 | create, edit, status, diff, check, land, log | works | Good | |
| 2 | edit after landing; `status`, `snapshot`, `create` again, `undo` | explained | Good; `undo` keeps the late edit | |
| 3 | edit after landing; `close -remove` | a warning | Deleted silently (2 of 2) | R2-04 |
| 4 | four `undo`s, `restore -op 0` | back and forth | Good | |
| 5 | context: unknown profile, `@api`, outside edit, `-add`, `-set` that drops a change, bad rules | as documented | Good | |
| 6 | context with `~web/`, edit there, get back | a way back | None but widening | R2-10 |
| 7 | lazy folder by switch, setting and run | refused: no FUSE here | "libfuse 3 is not installed (apt install fuse3 ...)" | not tested further |

### 6. Agentic runs in the CLI

| # | Action | Expected | Observed | Finding |
| --- | --- | --- | --- | --- |
| 1 | agent missing by name; by path | "not found", nothing created | By name good; by path exit 127 and a workspace | R2-06 |
| 2 | run, `-land`, `-detach`, `logs`, `wait -timeout`, `stop` twice, failing run, `replay` of it, taken name | clear | Good | |

### 7. Conflicts

| # | Action | Expected | Observed | Finding |
| --- | --- | --- | --- | --- |
| 1 | two hand edits on one file: check, land, replay, sync, land with markers, `-allow-markers` | right advice; refused | Good | |
| 2 | `textmerge` and `conflict` policies together | one merged, one stored | Good | |
| 3 | required lease: land, follow `next`, land | lands | Good | |
| 4 | leases: wrong token, bogus, twice, `-ttl -5`, `0` | refused | Good | |

### 8. Studio, reading

| # | Action | Expected | Observed | Finding |
| --- | --- | --- | --- | --- |
| 1 | every page, empty and filled; unknown addresses | content or a message | Good | R2-17 |
| 2 | 700 and 390 px, eight pages | usable | Good; one toolbar overflows | |
| 3 | server stopped: five pages, a Save; started again | message; text kept | Good: the text stays and saves afterwards; the CLI names the server | |
| 4 | ten pages open while the CLI works | follow | Within seconds, up to 15 s for leases and lines, as documented; Runs does not | R2-08 |
| 5 | Tab through the overview | visible focus | Good | |
| 6 | as a reader, as a contributor on another's workspace | cannot change | Buttons off, with the reason | R2-17 |

### 9. Studio, working

| # | Action | Expected | Observed | Finding |
| --- | --- | --- | --- | --- |
| 1 | dev stack: prompt run with and without landing, stop | follow it | "starting" for ever; the stop did work | R2-01 |
| 2 | own Studio: land when done (double click), land by hand (double click), failing, out of context, taken name, stop | each clear | Good | |
| 3 | three runs on one file; Land refused; Replay then Land; Replay and land | replayed; landed only when asked | Good | |
| 4 | Discard | asks, abandons | Good | |
| 5 | the pages of runs that landed or were replaced | say so | They do not | R2-08 |
| 6 | edit a file; leave by link, by Back, by closing the tab, to another file | a question | Good, text kept | |
| 7 | New run: leave with a prompt | a question | Lost | R2-16 |
| 8 | new files: eleven names; Save by one and two clicks | checks; saved | Bad paths refused; a false alarm at each Save; reserved names taken | R2-03, R2-13 |
| 9 | conflict: Check, Land, Sync, save markers unchanged, resolve, Land | refused, then lands | Good | |
| 10 | leases: -5 minutes, twice, overlap, `../x`, release | checks | Good; the page's text is wrong | R2-11 |
| 11 | line: bad specs, overlap, create, workspace on it, read-only file, land, run on it, check, deliver, close | as documented | Good; one wrong link | R2-07, R2-10 |
| 12 | contexts: overlaps, path lookup; change a workspace's context, bad rules, undo | as documented | Good | |

### 10. Across both

| # | Action | Expected | Observed | Finding |
| --- | --- | --- | --- | --- |
| 1 | Studio workspace, `checkout`, edit on both sides, land in the CLI (shared token) | works, warns | Good | |
| 2 | the same workspace checked out in a second clone | the first one warns | Good | |
| 3 | `checkout` with a per-user token: own, Studio's, as admin | works | 403, 5 of 5 | R2-02 |
| 4 | Studio on a service token: carl's run lands under his own token, revoked afterwards | as documented | Good | |
| 5 | line from the CLI by two users: land, deliver by a non-owner, by the owner, close | as documented | Good | R2-14 |

### 11. Export and clean up

| # | Action | Expected | Observed | Finding |
| --- | --- | --- | --- | --- |
| 1 | `export` to a new folder, again, dirty, into an unrelated repository, from a clone with a line's delivery | files; refusals | Good | |
| 2 | commit in the exported repository, export again | refused | ok, with a tree that is not mainline's (2 of 2) | R2-05 |
| 3 | `gc -dry-run`, `scrub` in a clone; `mainline restore` | say where; restores | Good | |

## Limits of this round

Not Bassia's: `dc.services.visualstudio.com` refused by the proxy. Not tested: lazy folders beyond the refusal (no FUSE on this machine), Windows, macOS,
Azure, Entra sign-in, a real coding agent, `dev-up` itself (the stack was given), `feedback send`.

## Still worth fixing

R2-01 to R2-05 first; R2-06 to R2-16 are small. A third round should re-check those five and is then likely to find little more than
polish, except in lazy folders and Entra sign-in, which no round has reached.
