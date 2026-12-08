# Local dev stack in containers: Azurite, PostgreSQL, bassia-server and Bassia Studio in one command

## Outcome

One command, run from a checkout, builds this checkout's `bassia-server` and Bassia Studio images and starts them in
containers next to Azurite and PostgreSQL. It waits until every service is healthy, then prints a clickable Studio URL
(plus the server's API URL, token and a `bassia clone` line) and opens it in the browser. That gives a developer a
running, browsable Bassia on their own changes as a normal step of the development loop. The same command rebuilds
the stack, and companion commands report, stop and purge it.

## Context

- `scripts/bassia-local-cloud.ps1` already ran Azurite and PostgreSQL in Docker (`up`), but its `serve` runs
  `bassia-server` as a host process, never starts Studio, and prints only the API URL, which has no UI.
- `deploy/docker/smoke.sh` runs server + Studio + PostgreSQL, but as a throwaway CI test, with blobs on local disk
  rather than Azurite.
- Related: `bassia-681e8902` (Studio, images, Azure deployment), and the `/bassia-local-cloud` and
  `/bassia-cloud-server` skills.

## Acceptance criteria

- [x] One command (`bassia-local-cloud.ps1 dev-up`) starts Azurite, PostgreSQL, bassia-server (built from this
      checkout, `-storage azure` on Azurite, state in PostgreSQL) and Bassia Studio (built from this checkout, pointed
      at that server with its token).
- [x] It waits for `/healthz` of the server and Studio, then prints the Studio URL, the server API URL and the token,
      opens Studio in the browser (unless `-NoBrowser`, CI or no display), and exits 0.
- [x] Running it again is idempotent. After a source change it rebuilds and recreates only the changed containers,
      and the data survives.
- [x] `dev-down` keeps the data in named volumes. `dev-down -Purge` deletes it.
- [x] Ports are published on 127.0.0.1 only and can be overridden. A taken port fails with a message naming the port
      and the switch.
- [x] Without a running Docker daemon, it fails fast with a clear message.
- [x] Clients on the host can clone the stack's server and move large chunks through Azurite's SAS URLs.
- [x] A Claude Code skill (`/bassia-dev`), the README, `docs/reference.md` and CLAUDE.md describe it.
- [x] CI exercises it: the `Dev stack` job runs `dev-up`, checks Studio's pages and purges.

## Approach

- `deploy/docker/compose.dev.yml` (Compose project `bassia-dev`) has the `azurite`, `postgres`, `server` and `studio`
  services, healthchecks for Azurite and PostgreSQL, named volumes, and `build:` from the existing Dockerfiles.
- The server and Studio join Azurite's network namespace (`network_mode: service:azurite`), and each port is the same
  inside and outside. The SAS URLs that the server signs for Azurite (`http://127.0.0.1:<blob port>`) then work from
  inside the stack and from host clients alike, on Linux and on Docker Desktop.
- `bassia-local-cloud.ps1` gets `dev-up`, `dev-status`, `dev-token`, `dev-logs` and `dev-down` commands wrapping
  `docker compose`. They generate and remember the token and ports in `<state>/dev.json`.
- `server.Dockerfile` creates `/data` owned by the app user, so a named volume mounted there is writable.

## Decisions

- The stack runs on Docker Compose, wrapped by the PowerShell script, which handles the token, the waiting, the URLs
  and the browser. Rejected: compose only (no token handling or URL), and plain `docker run` in the script (more code
  for what Compose does).
- It is a separate stack from `up`/`serve`: its own containers, volumes and default ports (Studio 5280, server 8180,
  Azurite 10100, PostgreSQL 55433), so both can run at once.
- Included extras: opening the browser, a `/bassia-dev` skill, and a CI job. Not included: importing git repositories
  in `dev-up`. Clone the stack and run `bassia import` instead.
- The shared network namespace is used, not `network_mode: host`, which does not behave alike on Docker Desktop.

## Progress

- [x] Open questions answered.
- [x] Compose stack and `dev-*` commands, verified locally in Docker.
- [x] Skill, README, reference docs and CLAUDE.md.
- [x] CI job green (PR #96: `Dev stack (compose)` passed with the full build).

## Validation

Verified locally (Docker 29, Compose v5, PowerShell 7.5):

- `dev-up -NoBuild` (the images built beforehand): four containers became healthy in about 5 s, and the URLs were
  printed.
- A host `bassia clone`: it landed a 930 KB file and a small file. Studio's `/log` showed the landing, and Studio's
  `/raw?path=big.txt` was byte-identical. A second clone read `big.txt` back identically. PostgreSQL's
  `bassia_mainline` held the landing, and the blobs were in Azurite's volume.
- `dev-up` again: every container stayed `Running`. After a rebuild of the server image, only `server` was recreated,
  and the landing was still there.
- `dev-down`: `dev-status` exited 1. `dev-up` again: the landing was still there.
- A taken `-StudioPort 5281`: "Port 5281 is taken by another program. Pick another with -StudioPort <port>."
- `dev-down -Purge` left no `bassia-dev` volumes. With no daemon: "The dev stack runs in Docker, and its daemon does
  not answer."
- The CI job `Dev stack (compose)` covers the full build (`dev-up` with `--build`).
