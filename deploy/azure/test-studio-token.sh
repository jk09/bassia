#!/usr/bin/env bash
# Tests studio-token.sh, and studio-token.ps1 where pwsh is installed, against a running bassia-server, with a folder
# standing in for Key Vault. Leaves a working service token in <folder>/studio-token.
#   deploy/azure/test-studio-token.sh <server_url> <server_token> <folder>
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
server="$1"
admin="$2"
export FAKE_VAULT="$3"
mkdir -p "$FAKE_VAULT"
bin="$(mktemp -d)"
trap 'rm -rf "$bin"' EXIT

# az keyvault secret show|set, on files.
cat >"$bin/az" <<'AZ'
#!/usr/bin/env bash
set -euo pipefail
action="$3"
while [ $# -gt 0 ]; do
  case "$1" in --name) name="$2" ;; --file) file="$2" ;; esac
  shift
done
case "$action" in
  show) cat "$FAKE_VAULT/$name"; echo ;;
  set) [ -z "${FAKE_VAULT_READONLY:-}" ] || { echo "the vault is read-only" >&2; exit 1; }
       cp "$file" "$FAKE_VAULT/$name" ;;
esac
AZ
chmod +x "$bin/az"
export PATH="$bin:$PATH"

fail() { echo "test-studio-token: FAILED: $*" >&2; exit 1; }
call() { curl -sS -H "Authorization: Bearer $1" -H 'Content-Type: application/json' "${@:3}" "$server/api/v1/$2"; }
stored() { cat "$FAKE_VAULT/studio-token"; }
id_of() { sed -E 's/^bst_([0-9a-f]+)_.*/\1/' <<<"$1"; }
live() { call "$admin" tokens | jq '[.[] | select(.user == "studio" and .revoked == null)] | length'; }

try() { # <name> <command that takes the server and the vault>
  local name="$1" before first
  shift
  echo "== $name"
  printf %s "$admin" >"$FAKE_VAULT/server-token"
  printf set-me >"$FAKE_VAULT/studio-token"

  before="$(live)"
  "$@" "$server" vault
  first="$(stored)"
  call "$first" whoami | jq -e '.user == "studio" and .role == "service" and .shared == false' >/dev/null || fail "the first token is not Studio's service token"
  call "$admin" tokens | jq -e --arg id "$(id_of "$first")" '.[] | select(.id == $id) | .expires == null' >/dev/null || fail "the token expires"

  "$@" "$server" vault
  [ "$(stored)" = "$first" ] && [ "$(live)" = $((before + 1)) ] || fail "a re-run issued another token"

  call "$admin" tokens/revoke -d "{\"id\":\"$(id_of "$first")\"}" >/dev/null
  if FAKE_VAULT_READONLY=1 "$@" "$server" vault; then fail "a token that was not stored went unnoticed"; fi
  [ "$(stored)" = "$first" ] && [ "$(live)" = "$before" ] || fail "a token that was not stored stayed live"

  "$@" "$server" vault
  [ "$(stored)" != "$first" ] && [ "$(live)" = $((before + 1)) ] || fail "a revoked token was not replaced"

  call "$admin" tokens/issue -d '{"user":"studio","role":"reader","expires_days":1}' | jq -j .token >"$FAKE_VAULT/studio-token"
  "$@" "$server" vault
  call "$(stored)" whoami | jq -e '.role == "service"' >/dev/null || fail "a reader's token was kept"
}

pwsh_token() { pwsh -NoProfile -File "$here/studio-token.ps1" -Server "$1" -Vault "$2"; }

for _ in $(seq 1 60); do # the server may just have been started
  curl -sf "$server/healthz" >/dev/null && break
  sleep 1
done

try studio-token.sh "$here/studio-token.sh"
if command -v pwsh >/dev/null; then
  try studio-token.ps1 pwsh_token
else
  echo "== studio-token.ps1 skipped: no pwsh"
fi

# What the token is for: the server takes Studio's word on who acts, and holds them to their role.
acting="$(call "$(stored)" whoami -H 'X-Bassia-Act-As: rita' -H 'X-Bassia-Act-As-Role: reader')"
jq -e '.user == "rita" and .role == "reader" and .via == "studio"' <<<"$acting" >/dev/null || fail "Studio does not act for its people: $acting"
refused="$(call "$(stored)" tokens/issue -H 'X-Bassia-Act-As: rita' -H 'X-Bassia-Act-As-Role: reader' -d '{"user":"rita","role":"admin"}' -o /dev/null -w '%{http_code}')"
[ "$refused" = 403 ] || fail "a reader in Studio is not a reader on the server ($refused)"
echo "test-studio-token: passed"
