#!/usr/bin/env bash
# Phase 2: custom settings-reader role (assignable only in the test group) and three temporary service principals.
set -euo pipefail
cd "$(dirname "$0")"
export AZURE_CORE_ONLY_SHOW_ERRORS=true MSYS_NO_PATHCONV=1
source state.env
SCOPE=/subscriptions/$SUB/resourceGroups/$RG
ROLE="AppSettings Test Reader $SUF"
cat > role.json <<EOF
{
  "Name": "$ROLE",
  "Description": "Temporary role for the app settings test. Delete with the test resource group.",
  "Actions": [
    "Microsoft.Web/sites/read",
    "Microsoft.Web/sites/config/read",
    "Microsoft.Web/sites/config/list/action",
    "Microsoft.Web/sites/slots/read",
    "Microsoft.Web/sites/slots/config/read",
    "Microsoft.Web/sites/slots/config/list/action"
  ],
  "NotActions": [],
  "AssignableScopes": ["$SCOPE"]
}
EOF
az role definition list --custom-role-only true --query "[?roleName=='$ROLE'].roleName" -o tsv | grep -q . || az role definition create --role-definition @role.json -o none
grep -q "^ROLE=" state.env || echo "ROLE=\"$ROLE\"" >> state.env
mkdir -p certs
for pair in "reader:Reader" "settings:$ROLE" "webcontrib:Website Contributor"; do
  label=${pair%%:*}; role=${pair#*:}
  for attempt in 1 2 3 4 5 6; do
    if az ad sp create-for-rbac -n "ast-$label-$SUF" --role "$role" --scopes "$SCOPE" --create-cert -o json > "certs/$label.json" 2> "certs/$label.err"; then break; fi
    echo "  $label attempt $attempt failed, retrying"; sleep 20
  done
  node -e "const j=require('./certs/$label.json');const fs=require('fs');const dst='certs/$label.pem';fs.copyFileSync(j.fileWithCertAndPrivateKey,dst);fs.unlinkSync(j.fileWithCertAndPrivateKey);fs.writeFileSync('certs/$label.json',JSON.stringify({appId:j.appId,tenant:j.tenant}));console.log('$label created')"
done
