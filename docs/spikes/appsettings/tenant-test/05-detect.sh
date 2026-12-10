#!/usr/bin/env bash
# Phase 5 (run by the owner): detection, slot swap, full-list and site deploys, backup, basic auth. Statuses and PASS/FAIL only.
source "$(dirname "$0")/lib.sh"
ARM=https://management.azure.com
OUT=out/detect; rm -rf "$OUT"; mkdir -p "$OUT"
unset AZURE_CONFIG_DIR
settings_snapshot() { local slot=${2:-}; az rest --method POST --url "$ARM$SITE${slot:+/slots/$slot}/config/appsettings/list?api-version=$API" > "$OUT/$1.txt" 2>/dev/null; }

echo "== simulated portal edit (adds PORTAL_ADDED)"
az webapp config appsettings set -g "$RG" -n "$APP" --settings PORTAL_ADDED=yes -o none && echo "  done"

echo "== site deploy without appSettings"
settings_snapshot before-site
PLAN_ID=$(az appservice plan show -g "$RG" -n "$PLAN" --query id -o tsv); PLAN_LOC=$(az appservice plan show -g "$RG" -n "$PLAN" --query location -o tsv)
cat > "$OUT/site-only.bicep" <<EOF
param appName string
param planId string
param location string
resource site 'Microsoft.Web/sites@2024-04-01' = {
  name: appName
  location: location
  kind: 'app,linux'
  identity: { type: 'SystemAssigned' }
  properties: {
    serverFarmId: planId
    siteConfig: { linuxFxVersion: 'NODE|22-lts', alwaysOn: false }
  }
}
EOF
az deployment group create -g "$RG" -n site-only -f "$OUT/site-only.bicep" -p appName="$APP" planId="$PLAN_ID" location="$PLAN_LOC" > "$OUT/site-only.deploy.txt" 2> "$OUT/site-only.deploy.err" && echo "  deploy site-only: ok" || echo "  deploy site-only: FAILED"
settings_snapshot after-site
node check.js "$OUT/after-site.txt" canaries.env "{\"sameNamesAs\":\"$OUT/before-site.txt\",\"canary\":{\"PLAIN_SECRET\":\"CANARY_PLAIN\"}}"

echo "== slot swap (staging -> production)"
az webapp deployment slot swap -g "$RG" -n "$APP" --slot staging --target-slot production -o none && echo "  swap: ok"
settings_snapshot after-swap-prod; settings_snapshot after-swap-staging staging
echo "  production:"; node check.js "$OUT/after-swap-prod.txt" canaries.env '{"equals":{"STICKY_X":"prod-sticky","ORDINARY_A":"alpha-staging"}}'
echo "  staging:";    node check.js "$OUT/after-swap-staging.txt" canaries.env '{"canary":{"STICKY_X":"CANARY_SLOT","PLAIN_SECRET":"CANARY_PLAIN"}}'
az webapp deployment slot swap -g "$RG" -n "$APP" --slot staging --target-slot production -o none && echo "  swapped back"

echo "== full-list deploy (template declares the whole list)"
az deployment group create -g "$RG" -n full-list -f bicep/full-list-kvref.bicep -p appName="$APP" kvName="$KV" featureNewInvoiceEngine=true pdfEndpoint=https://pdf.example.invalid > "$OUT/full-list.deploy.txt" 2> "$OUT/full-list.deploy.err" && echo "  deploy full-list: ok" || echo "  deploy full-list: FAILED"
settings_snapshot after-full-list
node check.js "$OUT/after-full-list.txt" canaries.env '{"absent":["PORTAL_ADDED","PLAIN_SECRET","ORDINARY_A"],"present":["ExternalApi__Key"]}'

echo "== who and what: Activity log (last 3 hours)"
az monitor activity-log list -g "$RG" --offset 3h -o json > "$OUT/activity.json" 2>/dev/null
node -e "
const l=JSON.parse(require('fs').readFileSync('$OUT/activity.json','utf8'));
const ids={}; for (const n of ['reader','settings','webcontrib']) ids[require('${SECRETS_DIR:?set SECRETS_DIR}/'+n+'.json').appId]=n;
const rows={}; for (const e of l) { const op=(e.operationName&&e.operationName.value)||''; if(!/Web\/sites/i.test(op)) continue;
  const who=ids[e.caller]||(/@/.test(e.caller||'')?'owner user':(e.caller||'?').slice(0,8)); const k=op+' | '+who+' | '+((e.status&&e.status.value)||'');
  rows[k]=(rows[k]||0)+1; }
for (const [k,n] of Object.entries(rows).sort()) console.log('  '+n+'x '+k);"

echo "== Resource Graph change history for the site"
az rest --method POST --url "$ARM/providers/Microsoft.ResourceGraph/resources?api-version=2022-10-01" --body "{\"subscriptions\":[\"$SUB\"],\"query\":\"resourcechanges | where tostring(properties.targetResourceId) contains '$APP' | project t=tostring(properties.targetResourceId), c=tostring(properties.changeType), p=properties.changes\"}" > "$OUT/rg-changes.txt" 2>&1
node -e "const j=JSON.parse(require('fs').readFileSync('$OUT/rg-changes.txt','utf8'));const d=j.data||[];console.log('  changes recorded: '+d.length);const s=JSON.stringify(d);console.log('  mentions appSettings: '+/appsettings/i.test(s)+' · targets: '+[...new Set(d.map(r=>r.t.split('/').slice(-2).join('/')))].join(', '))" 2>/dev/null || echo "  could not read change history"

echo "== snapshots and custom backup"
az rest --method GET --url "$ARM$SITE/config/web/snapshots?api-version=$API" > "$OUT/snapshots.txt" 2>&1 && node -p "'  snapshots listed: '+((JSON.parse(require('fs').readFileSync('$OUT/snapshots.txt','utf8')).value||[]).length)" || echo "  snapshots: not available"
KEY=$(az storage account keys list -g "$RG" -n "$ST" --query "[0].value" -o tsv)
az storage container create --account-name "$ST" --account-key "$KEY" -n backups -o none
EXP=$(date -u -d '+1 day' '+%Y-%m-%dT%H:%MZ')
SAS=$(az storage container generate-sas --account-name "$ST" --account-key "$KEY" -n backups --permissions rwdl --expiry "$EXP" -o tsv)
az webapp config backup create -g "$RG" --webapp-name "$APP" --backup-name b1 --container-url "https://$ST.blob.core.windows.net/backups?$SAS" -o none 2> "$OUT/backup.err" && echo "  backup requested" || echo "  backup: FAILED ($(head -c 120 "$OUT/backup.err" | tr -d '\n'))"
for i in $(seq 1 30); do st=$(az webapp config backup list -g "$RG" --webapp-name "$APP" --query "[0].status" -o tsv 2>/dev/null); [ "$st" = Succeeded ] || [ "$st" = Failed ] && break; sleep 20; done
echo "  backup status: ${st:-unknown}"
mkdir -p "$OUT/backup"
for blob in $(az storage blob list --account-name "$ST" --account-key "$KEY" -c backups --query "[].name" -o tsv); do
  az storage blob download --account-name "$ST" --account-key "$KEY" -c backups -n "$blob" -f "$OUT/backup/$(basename "$blob")" -o none
done
for z in "$OUT"/backup/*.zip; do [ -f "$z" ] && (mkdir -p "$z.d" && cd "$z.d" && /c/Windows/System32/tar.exe -xf "$z" 2>/dev/null); done
echo "  backup files: $(find "$OUT/backup" -type f | sed 's#.*/##' | grep -v -E '\.zip$' | head -12 | tr '\n' ' ')"
scan_canaries "$OUT/backup" | sed 's/^/  /'
unset KEY SAS

echo "== basic auth off, then publishing credentials and Kudu"
for kind in scm ftp; do az resource update -g "$RG" --namespace Microsoft.Web --resource-type basicPublishingCredentialsPolicies --parent "sites/$APP" -n $kind --set properties.allow=false -o none && echo "  basic auth $kind: off"; done
signin_identity settings
az rest --method POST --url "$ARM$SITE/config/publishingcredentials/list?api-version=$API" > "$OUT/pubcreds.txt" 2>/dev/null && echo "  settings role can list publishing credentials: yes" || echo "  settings role can list publishing credentials: no"
PUBUSER=$(node -p "JSON.parse(require('fs').readFileSync('$OUT/pubcreds.txt','utf8')).properties.publishingUserName" 2>/dev/null)
PUBPASS=$(node -p "JSON.parse(require('fs').readFileSync('$OUT/pubcreds.txt','utf8')).properties.publishingPassword" 2>/dev/null)
echo "  Kudu with publishing credentials: HTTP $(curl -s -o /dev/null -w '%{http_code}' -u "$PUBUSER:$PUBPASS" "https://$APP.scm.azurewebsites.net/api/settings")"
unset PUBUSER PUBPASS; rm -f "$OUT/pubcreds.txt"
signin_identity webcontrib
bearer=$(az account get-access-token --query accessToken -o tsv)
echo "  Kudu with Entra sign-in as Website Contributor: HTTP $(curl -s -o "$OUT/kudu-webcontrib.txt" -w '%{http_code}' -H "Authorization: Bearer $bearer" "https://$APP.scm.azurewebsites.net/api/settings")"
unset bearer
scan_canaries "$OUT/kudu-webcontrib.txt" | sed 's/^/  /'
unset AZURE_CONFIG_DIR
