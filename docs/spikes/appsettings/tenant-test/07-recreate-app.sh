#!/usr/bin/env bash
# Recreates the deleted S1 plan, web app, staging slot and dummy settings in the existing test group.
# Usage: bash 07-recreate-app.sh [--with-webcontrib]   (the flag gives the test identity Website Contributor again)
set -euo pipefail
cd "$(dirname "$0")"
export AZURE_CORE_ONLY_SHOW_ERRORS=true MSYS_NO_PATHCONV=1
source state.env
SECRETS_DIR="${SECRETS_DIR:-$(cygpath -m "$USERPROFILE/.secrets/test")}"
source canaries.env
PLAN_LOC=westus2   # S1 had no quota in eastus2, eastus or centralus
az appservice plan create -g "$RG" -n "$PLAN" --sku S1 --is-linux -l "$PLAN_LOC" -o none
az webapp create -g "$RG" -p "$PLAN" -n "$APP" --runtime "NODE:22-lts" -o none
az webapp deployment slot create -g "$RG" -n "$APP" --slot staging -o none
PID=$(az webapp identity assign -g "$RG" -n "$APP" --query principalId -o tsv)
az keyvault set-policy -n "$KV" --object-id "$PID" --secret-permissions get -o none
az webapp config appsettings set -g "$RG" -n "$APP" -o none --settings \
  ORDINARY_A=alpha ORDINARY_B=bravo "PLAIN_SECRET=$CANARY_PLAIN" \
  "KV_REF=@Microsoft.KeyVault(VaultName=$KV;SecretName=external-api-key)"
az webapp config appsettings set -g "$RG" -n "$APP" -o none --slot-settings STICKY_X=prod-sticky
az webapp config connection-string set -g "$RG" -n "$APP" -t SQLAzure -o none --settings "DB=Server=tcp:example.invalid;Database=x;User ID=u;Password=$CANARY_CONN"
az webapp config appsettings set -g "$RG" -n "$APP" --slot staging -o none --settings ORDINARY_A=alpha-staging
az webapp config appsettings set -g "$RG" -n "$APP" --slot staging -o none --slot-settings "STICKY_X=$CANARY_SLOT"
echo "plan, app, slot and dummy settings recreated"
if [ "${1:-}" = "--with-webcontrib" ]; then
  WC=$(node -p "require('$SECRETS_DIR/webcontrib.json').appId")
  az role assignment create --assignee "$WC" --role "Website Contributor" --scope "/subscriptions/$SUB/resourceGroups/$RG" -o none
  echo "Website Contributor given back to the test identity"
fi
echo "Remember: delete the app and plan again when done (S1 bills while it exists)."
