---
name: bassia-dev
description: Start, check, rebuild or stop the Bassia dev stack - Azurite (Azure Blob Storage), PostgreSQL, and bassia-server and Bassia Studio built from this checkout, all in Docker containers via Docker Compose - and give the user the clickable Bassia Studio URL. Use when asked to run, start, open, preview or try Bassia (or Bassia Studio, the web UI) locally, to see a change in the UI, to rebuild or restart the local stack, to get its URL or token, to show its logs, or to stop or wipe it. Accepts optional arguments - a step (`up` (default), `status`, `token`, `logs`, `down`) and the words `purge`, `no-build`, `no-browser`, `runs`, `port <n>`, `studio-port <n>`.
---

# bassia-dev

Drives the `dev-*` commands of `scripts/bassia-local-cloud.ps1`, which run `deploy/docker/compose.dev.yml` (Compose
project `bassia-dev`):

| Service | Container | Default on 127.0.0.1 |
| --- | --- | --- |
| Azurite (blob service) | `bassia-dev-azurite-1` | 10100 |
| PostgreSQL 16 (database `bassia`) | `bassia-dev-postgres-1` | 55433 |
| bassia-server (`-storage azure`, state in PostgreSQL) | `bassia-dev-server-1` | 8180 |
| Bassia Studio (the web UI) | `bassia-dev-studio-1` | 5280 |

This stack is separate from `/bassia-local-cloud` (containers `bassia-azurite`/`bassia-postgres`, ports 10000/55432)
and `/bassia-cloud-server` (a server process on 8080): all of them can run at once.

Run the script with PowerShell 7 from the root of this checkout: `pwsh -NoProfile -File scripts/bassia-local-cloud.ps1 <command> ...`.

## Arguments

| Skill argument | Script |
| --- | --- |
| `up` (default) | `dev-up`: build both images from this checkout, start or update the stack, wait until healthy, print the URLs, open Studio |
| `status` / `token` / `logs` | `dev-status` (exit 1 when a service is down) / `dev-token` / `dev-logs` (last 200 lines of each service) |
| `down` | `dev-down`: stop, keep the data in volumes |
| `purge` | `dev-down -Purge`: also delete the volumes, the token and the remembered ports |
| `no-build` | `-NoBuild`: start the images built last time |
| `runs` | `-Runs`: Studio starts agentic runs in its container, with Claude Code (needs `$env:ANTHROPIC_API_KEY`) or `-Agent <command>`. Remembered |
| `no-browser` | `-NoBrowser` (always the case when `$env:CI` is set or there is no display) |
| `port <n>`, `studio-port <n>` | `-Port <n>` (server), `-StudioPort <n>`; also `-BlobPort`, `-PostgresPort`. Remembered for later runs |

## Steps

1. **Up.** Run `dev-up` (with the mapped switches). It needs a running Docker daemon with Compose v2; if it says the
   daemon does not answer, ask the user to start Docker. The first run builds both images (a few minutes); later runs
   rebuild only what changed and recreate only the server and Studio containers, keeping the data. A token is
   generated on the first run and kept in `<root>/local-cloud/dev.json`.
2. **Report** the Studio URL as a Markdown link, e.g. [http://127.0.0.1:5280/](http://127.0.0.1:5280/), so the user
   can click it, together with the server API URL and the `bassia clone ... -token <t>` line the script prints. On a
   failure, the script prints the last lines of the server's and Studio's logs: report the cause. If a port is taken,
   pass on the switch it names.
3. **down / purge.** Ask the user before `purge`, saying that it deletes the monorepo the stack holds.

To fill the monorepo, clone it with the printed line and land work, or run `bassia import -git <urls>` in that clone.
