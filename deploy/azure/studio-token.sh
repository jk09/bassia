#!/usr/bin/env bash
# Gives Bassia Studio a service token of its own, in Key Vault (secret studio-token): deploy.sh runs it once the server
# is up and before Studio is created.
#   deploy/azure/studio-token.sh <server_url> <key_vault>
# Does nothing while the stored token still works. Needs az (signed in, may read and write the vault's secrets) and curl.
set -euo pipefail
server="${1:?usage: studio-token.sh <server_url> <key_vault>}"
vault="${2:?usage: studio-token.sh <server_url> <key_vault>}"

fail() { echo "studio-token: $*" >&2; exit 1; }
secret() { az keyvault secret show --vault-name "$vault" --name "$1" --query value -o tsv | tr -d '\r'; }

# api <token> <path> [curl options]: sets $status (000: no answer) and $body. The token goes to curl on its standard
# input, not on its command line, where other processes could read it.
api() {
  local token="$1" path="$2" reply
  shift 2
  reply="$(printf 'header = "Authorization: Bearer %s"\n' "$token" \
    | curl -sS --max-time 30 --config - -w '\n%{http_code}' "$@" "$server/api/v1/$path" 2>/dev/null)" || true
  status="${reply##*$'\n'}"
  body="${reply%$'\n'*}"
}

admin="$(secret server-token)"
stored="$(secret studio-token)"

# A server just created or updated takes a while to answer.
deadline=$((SECONDS + ${STUDIO_TOKEN_WAIT:-600}))
until api "$admin" whoami && [ "$status" = 200 ]; do
  [ "$SECONDS" -lt "$deadline" ] || fail "$server does not answer with the token in server-token (last status: $status)"
  sleep 5
done

if [[ "$stored" =~ ^bst_[0-9a-f]+_[0-9a-f]+$ ]]; then
  api "$stored" whoami
  case "$status" in
    200)
      if grep -Eq '"role": *"service"' <<<"$body"; then
        echo "studio-token: the stored token works; kept"
        exit 0
      fi
      echo "studio-token: the stored token is not a service token; replacing it" ;;
    401) echo "studio-token: the stored token is revoked or unknown to the server; replacing it" ;;
    *) fail "cannot tell whether the stored token works (status $status); nothing was changed" ;;
  esac
fi

file="$(mktemp)" # readable by this user only
id=""
cleanup() {
  rm -f "$file"
  if [ -n "$id" ]; then
    api "$admin" tokens/revoke -H 'Content-Type: application/json' -d "{\"id\":\"$id\"}"
    if [ "$status" = 200 ]; then
      echo "studio-token: token $id was not stored, so it was revoked" >&2
    else
      echo "studio-token: token $id was not stored and could not be revoked (status $status): run 'bassia token revoke $id'" >&2
    fi
  fi
}
trap cleanup EXIT

api "$admin" tokens/issue -H 'Content-Type: application/json' \
  -d '{"user":"studio","role":"service","label":"Bassia Studio (deploy/azure)","expires_days":0}'
[ "$status" = 200 ] || fail "the server did not issue a token (status $status)"
token="$(grep -Eo 'bst_[0-9a-f]+_[0-9a-f]+' <<<"$body" | head -n 1)" || fail "the server's reply holds no token"
id="${token#bst_}"
id="${id%%_*}"

printf %s "$token" >"$file"
az keyvault secret set --vault-name "$vault" --name studio-token --file "$file" --encoding utf-8 -o none \
  || fail "Key Vault did not take the token"
echo "studio-token: issued token $id for Studio and stored it in $vault"
id=""
