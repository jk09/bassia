#!/usr/bin/env bash
# Deploys Bassia to Azure in one command: bassia-server, Bassia Studio and the agentic run job (README.md).
#   deploy/azure/deploy.sh [terraform apply options, e.g. -auto-approve]
# Needs: az (signed in: az login), terraform, curl, and deploy/azure/terraform/terraform.tfvars. Images are built in the
# registry by ACR Tasks, so no local Docker is needed.
set -euo pipefail
root="$(cd "$(dirname "$0")/../.." && pwd)"
cd "$root/deploy/azure/terraform"
tag="${IMAGE_TAG:-$(git -C "$root" rev-parse --short HEAD)}"

terraform init -input=false
# 1. The first time, everything but the apps: their images are not in the registry yet. Not on a re-run, where
# deploy_apps=false would destroy the running apps.
if ! grep -q '^azurerm_container_app\.server' <<<"$(terraform state list 2>/dev/null || true)"; then
  terraform apply -input=false -var "image_tag=$tag" -var deploy_apps=false "$@"
fi
registry="$(terraform output -raw registry)"

# 2. The images, built from this checkout in the registry.
for image in server studio worker; do
  az acr build --registry "$registry" --image "bassia-$image:$tag" --file "$root/deploy/docker/$image.Dockerfile" "$root"
done

# 3. The server alone, then Studio's own token, which only a running server can issue (kept while it works).
terraform apply -input=false -var "image_tag=$tag" \
  -target=azurerm_container_app.server -target=azurerm_key_vault_secret.studio_token "$@"
"$root/deploy/azure/studio-token.sh" "$(terraform output -raw server_url)" "$(terraform output -raw key_vault)"

# 4. Studio, the run job and whatever else changed.
terraform apply -input=false -var "image_tag=$tag" "$@"
terraform output
