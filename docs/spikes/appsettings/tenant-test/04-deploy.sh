#!/usr/bin/env bash
# Phase 4 (run by the owner): what-if and the ARM-side merge module. Prints statuses and PASS/FAIL only.
source "$(dirname "$0")/lib.sh"
ARM=https://management.azure.com
OUT=out/deploy; rm -rf "$OUT"; mkdir -p "$OUT" bicep
cp ~/source/repos/DevopsApp/docs/spikes/appsettings/{merge-module,settings-merge,full-list-kvref}.bicep bicep/

settings_snapshot() { unset AZURE_CONFIG_DIR; az rest --method POST --url "$ARM$SITE/config/appsettings/list?api-version=$API" > "$OUT/$1.txt" 2>/dev/null; }
count_container_starts() {
  unset AZURE_CONFIG_DIR
  curl -s -o /dev/null "https://$APP.azurewebsites.net" --max-time 120 || true
  sleep 60
  local bearer; bearer=$(az account get-access-token --query accessToken -o tsv)
  curl -s -H "Authorization: Bearer $bearer" "https://$APP.scm.azurewebsites.net/api/logs/docker" > "$OUT/dockerlogs-$1.json"
  node -e "const l=JSON.parse(require('fs').readFileSync('$OUT/dockerlogs-$1.json','utf8')||'[]');console.log(l.map(x=>x.href).join('\n'))" 2>/dev/null | while read -r href; do curl -s -H "Authorization: Bearer $bearer" "$href"; done > "$OUT/docker-$1.log"
  printf '  container start lines (%s): %s\n' "$1" "$(grep -c -i -E 'starting container|container .* (started|initialized)|site started' "$OUT/docker-$1.log")"
}
merge_deploy() {
  local name=$1 managed=$2 remove=$3
  unset AZURE_CONFIG_DIR
  echo "$managed" > "$OUT/$name-managed.json"; echo "$remove" > "$OUT/$name-remove.json"
  if az deployment group create -g "$RG" -n "$name" -f bicep/merge-module.bicep -p appName="$APP" -p managedSettings=@"$OUT/$name-managed.json" -p removeSettings=@"$OUT/$name-remove.json" > "$OUT/$name.deploy.txt" 2> "$OUT/$name.deploy.err"
  then echo "  deploy $name: ok"; else echo "  deploy $name: FAILED ($(grep -o -m1 -E '"code": ?"[A-Za-z]+"|Code: [A-Za-z]+' "$OUT/$name.deploy.err" | head -1))"; fi
}

echo "== baseline"
settings_snapshot before
node check.js "$OUT/before.txt" canaries.env '{"canary":{"PLAIN_SECRET":"CANARY_PLAIN"},"equals":{"ORDINARY_A":"alpha","ORDINARY_B":"bravo"}}'
count_container_starts baseline

echo "== what-if (merge module)"
for who in reader settings owner; do
  signin_identity "$who"
  if az deployment group what-if -g "$RG" -f bicep/merge-module.bicep -p appName="$APP" -p managedSettings='{"ORDINARY_A":"alpha2","NEW_ONE":"n1"}' -p removeSettings='["ORDINARY_B"]' --validation-level ProviderNoRbac --no-pretty-print > "$OUT/whatif-$who.txt" 2> "$OUT/whatif-$who.err"
  then echo "  what-if as $who (ProviderNoRbac): ok"; else echo "  what-if as $who (ProviderNoRbac): FAILED ($(grep -o -m1 -E 'AuthorizationFailed|InvalidTemplate|[A-Z][A-Za-z]+Failed|Forbidden' "$OUT/whatif-$who.err" | head -1))"; fi
done
unset AZURE_CONFIG_DIR

echo "== merge 1: change ORDINARY_A, add NEW_ONE, remove ORDINARY_B"
merge_deploy merge1 '{"ORDINARY_A":"alpha2","NEW_ONE":"n1"}' '["ORDINARY_B"]'
settings_snapshot after-merge1
node check.js "$OUT/after-merge1.txt" canaries.env '{"equals":{"ORDINARY_A":"alpha2","NEW_ONE":"n1"},"absent":["ORDINARY_B"],"canary":{"PLAIN_SECRET":"CANARY_PLAIN"},"present":["KV_REF","STICKY_X"]}'
count_container_starts after-merge1

echo "== merge 2: same parameters again (no real change)"
merge_deploy merge2 '{"ORDINARY_A":"alpha2","NEW_ONE":"n1"}' '["ORDINARY_B"]'
count_container_starts after-merge2

echo "== merge 3: letter case (remove 'ordinary_a', manage 'new_one')"
merge_deploy merge3 '{"new_one":"lower"}' '["ordinary_a"]'
settings_snapshot after-merge3
node check.js "$OUT/after-merge3.txt" canaries.env '{"present":["ORDINARY_A"],"canary":{"PLAIN_SECRET":"CANARY_PLAIN"}}'

echo "== merge 4: provoke an error after the read (object instead of text)"
merge_deploy merge4 '{"BROKEN":{"nested":1}}' '[]'
settings_snapshot after-merge4
node check.js "$OUT/after-merge4.txt" canaries.env '{"canary":{"PLAIN_SECRET":"CANARY_PLAIN"},"absent":["BROKEN"]}'

echo "== deployment history and operations"
az rest --method GET --url "$ARM/subscriptions/$SUB/resourceGroups/$RG/providers/Microsoft.Resources/deployments?api-version=2024-03-01" > "$OUT/history-list.txt"
for dep in $(node -p "JSON.parse(require('fs').readFileSync('$OUT/history-list.txt','utf8')).value.map(d=>d.name).join(' ')"); do
  az rest --method GET --url "$ARM/subscriptions/$SUB/resourceGroups/$RG/providers/Microsoft.Resources/deployments/$dep?api-version=2024-03-01" > "$OUT/history-$dep.txt" 2>&1
  az rest --method GET --url "$ARM/subscriptions/$SUB/resourceGroups/$RG/providers/Microsoft.Resources/deployments/$dep/operations?api-version=2024-03-01" > "$OUT/history-$dep-ops.txt" 2>&1
  az deployment group export -g "$RG" -n "$dep" > "$OUT/history-$dep-template.txt" 2>&1
done
echo "  deployments: $(node -p "JSON.parse(require('fs').readFileSync('$OUT/history-list.txt','utf8')).value.map(d=>d.name+'='+d.properties.provisioningState).join(', ')")"

echo "== canary scan (everything except the owner's own settings snapshots)"
mkdir -p "$OUT/scan"; cp "$OUT"/whatif-* "$OUT"/merge*.deploy.* "$OUT"/history-* "$OUT/scan/" 2>/dev/null
scan_canaries "$OUT/scan"
echo "  per file:"; for f in "$OUT"/scan/*; do r=$(scan_canaries "$f" | grep HIT); [ -n "$r" ] && echo "  $r"; done; true
