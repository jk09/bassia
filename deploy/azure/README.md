# Bassia on Azure

The reference deployment of Bassia in Azure (feature record `bassia-681e8902`): **bassia-server**, **Bassia Studio**
(the web client, signed in with Microsoft Entra ID) and **agentic runs** as Azure Container Apps job executions, from
versioned Terraform in one command.

```
                       Microsoft Entra ID (sign-in, app roles Reader / Contributor / Admin)
                                   |
  browser ── HTTPS ──> Bassia Studio (Container App, 1 replica) ── start/stop executions ──┐
                           |   ^ live output (per-run token)                                v
  bassia CLI ── HTTPS ──> bassia-server (Container App, 1-3 replicas) <── clone, land ── run job (Container Apps job,
                           |                 |                                           one execution per run:
                Blob Storage (objects)   PostgreSQL (heads, path index, leases)         bassia agent job + Claude Code)
                                   Key Vault: server and Studio tokens, PostgreSQL connection, agent API key, Studio's client secret
```

| Resource | Purpose |
|---|---|
| Container Apps environment + Log Analytics | Hosts the apps and the job; logs |
| `bassia-server` container app | The monorepo's Web API and landing service; Blob Storage and PostgreSQL behind it |
| `bassia-studio` container app | The web client; starts runs as job executions with its managed identity |
| `bassia-runs` container app job | One execution per agentic run (image `bassia-worker`: bassia + git + Claude Code) |
| Storage account (ZRS, Entra ID only) | Objects: chunks, trees, commits, operations, views |
| Azure Database for PostgreSQL flexible server | Heads, the path index and leases |
| Key Vault (RBAC) | `server-token`, `studio-token`, `postgres-connection`, `anthropic-api-key`, `studio-entra-client-secret` |
| Container Registry | `bassia-server`, `bassia-studio`, `bassia-worker` images |
| Managed identities (server, studio, worker) | Least privilege: blobs for the server, the job for Studio, secrets and image pulls for each |
| Entra ID app registration | Studio's sign-in and its app roles |

## Deploy

Prerequisites: an Azure subscription where you may create resources and role assignments, permission to create an
Entra ID app registration, the Azure CLI (`az login`) and Terraform 1.6 or later.

```sh
cp deploy/azure/terraform/terraform.tfvars.example deploy/azure/terraform/terraform.tfvars   # fill it in
deploy/azure/deploy.sh                 # or deploy/azure/deploy.ps1 on Windows
```

The script:

1. applies the foundation (the first time only);
2. builds the three images in the registry with ACR Tasks (no local Docker);
3. applies the server, waits until it answers, and has it issue Studio's token (below);
4. applies Studio, the run job and whatever else changed, and prints the outputs: `studio_url`, `server_url` and the
   command that prints the server token.

Without `-auto-approve`, Terraform asks before each apply: three times on a first deployment, twice after. Its warning
about `-target` in step 3 is expected. Re-run the script to deploy a new version (images are tagged with the commit);
the apps stay up meanwhile.

After the first deployment:

1. Set the agent's key, unless you passed `anthropic_api_key`:
   `az keyvault secret set --vault-name <key_vault> --name anthropic-api-key --value <key>`.
2. Give people Studio roles: `studio_admins` / `studio_contributors` in `terraform.tfvars`, or in the Entra admin
   center under Enterprise applications > Bassia Studio > Users and groups. Signed-in people without a role are readers.
3. Clone the server from a laptop: `bassia clone -from <server_url> -token "$(<server_token_command>)"`. That is the
   shared admin token; from the clone, give each person their own: `bassia token issue -user <name> -role contributor`,
   with the name they sign in to Studio with.

## Tokens

| Key Vault secret | Held by | What it is |
|---|---|---|
| `server-token` | the server, admins, the run job | The shared token: full access, whatever name the client gives |
| `studio-token` | Studio | A per-user token (`studio`, role `service`, no expiry): Studio acts for its signed-in person with it, and the server enforces their name and role |

Only a running server can issue `studio-token`. Terraform therefore creates the secret as `set-me` and leaves its value
alone, and `studio-token.sh` (`studio-token.ps1`), which the deploy script runs, fills it in. It keeps a token that
works and replaces one that is a placeholder, revoked or not a service token, so re-running is safe. After a plain
`terraform apply` instead of the script, the server refuses Studio until you run
`deploy/azure/studio-token.sh <server_url> <key_vault>`.

An existing deployment whose Studio used `server-token` moves to `studio-token` when the script is next run.

To rotate Studio's token without an interruption:

1. note its id: `bassia token list`;
2. `az keyvault secret set --vault-name <key_vault> --name studio-token --value set-me`, and right after it
   `deploy/azure/studio-token.sh <server_url> <key_vault>`, which stores a new one;
3. Container Apps takes up the new value and restarts Studio within 30 minutes (or restart its revision:
   `az containerapp revision restart`);
4. then revoke the old one: `bassia token revoke <id>`.

If the token has leaked, revoke it first; Studio is refused until it has the new one.

A run started from Studio gets a day-long token of its user's own, which Studio issues with its service token and
revokes when the run ends. The job's `server-token` is used only by executions started by hand
(`az containerapp job start`).

## Choices and limits of the reference deployment

- Studio runs one replica: live run output and its sign-in keys are held in memory. Several replicas need a shared
  Data Protection key ring and sticky sessions (Blazor Server circuits).
- PostgreSQL authenticates with a password from Key Vault and accepts connections from Azure services; for production,
  put the environment and PostgreSQL in a virtual network with private endpoints (and Blob Storage and Key Vault too).
- A run's container gets 2 vCPU and 4 GiB (`run_cpu`, `run_memory`) for up to two hours (`run_timeout_seconds`).
- The server enforces who acts for Studio's people and for holders of per-user tokens, not for holders of
  `server-token`: keep that one to admins.
- The three managed identities may read every secret in the vault, `server-token` and `studio-token` included, and an
  agentic run executes under the worker's. Scope the role assignments (`read_secrets`) to single secrets to close that.

## Check without Azure

```sh
cd deploy/azure/terraform && terraform fmt -check && terraform init -backend=false && terraform validate
for image in server studio worker; do docker build -f deploy/docker/$image.Dockerfile -t bassia-$image:test .; done
TAG=test deploy/docker/smoke.sh        # server, Studio (on a token from studio-token.sh) and a run in the worker image, on this machine
```

CI runs the same checks (job "Azure deployment").
