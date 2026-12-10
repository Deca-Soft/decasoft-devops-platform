# Shared helpers for the app settings test. Responses go to files under out/; only statuses are printed.
set -uo pipefail
TESTDIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
cd "$TESTDIR"
export AZURE_CORE_ONLY_SHOW_ERRORS=true MSYS_NO_PATHCONV=1
source state.env
SECRETS_DIR="${SECRETS_DIR:-$(cygpath -m "$USERPROFILE/.secrets/test")}"
source canaries.env
API=2024-04-01
SITE=/subscriptions/$SUB/resourceGroups/$RG/providers/Microsoft.Web/sites/$APP

# Signs a temporary identity in, in its own CLI folder, so the owner's session is untouched.
signin_identity() {
  local label=$1
  if [ "$label" = owner ]; then unset AZURE_CONFIG_DIR; return; fi
  export AZURE_CONFIG_DIR="$TESTDIR/cfg/$label"
  if ! az account show -o none 2>/dev/null; then
    mkdir -p "$AZURE_CONFIG_DIR"
    local appid tenant
    local dir="$SECRETS_DIR"
    appid=$(node -p "require('$dir/$label.json').appId"); tenant=$(node -p "require('$dir/$label.json').tenant")
    az login --service-principal -u "$appid" --certificate "$dir/$label.pem" --tenant "$tenant" -o none 2>/dev/null \
      || az login --service-principal -u "$appid" -p "$dir/$label.pem" --tenant "$tenant" -o none
    az account set -s "$SUB" -o none 2>/dev/null || true
  fi
}

# Calls one ARM endpoint and stores the raw answer. Prints "name: ok" or the HTTP error word.
probe_endpoint() {
  local folder=$1 name=$2 method=$3 url=$4 body=${5:-}
  mkdir -p "$folder"
  local file="$folder/$name.txt"
  if [ -n "$body" ]; then az rest --method "$method" --url "$url" --body "$body" > "$file" 2> "$file.err"; else az rest --method "$method" --url "$url" > "$file" 2> "$file.err"; fi
  local code=$?
  if [ $code -eq 0 ]; then printf '  %-34s ok\n' "$name"; else printf '  %-34s %s\n' "$name" "$(grep -o -m1 -E '(Bad Request|Unauthorized|Forbidden|Not Found|Conflict|AuthorizationFailed|ResourceNotFound|[A-Z][A-Za-z]+\()' "$file.err" | head -1 | tr -d '(')"; fi
}

# Tells which canary (if any) is inside the captured files, without printing values.
scan_canaries() { (cd "$TESTDIR" && node ./scan.js ./canaries.env "$@"); }
