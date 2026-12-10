#!/usr/bin/env bash
# Hardening of the test environment: budget, Event Grid provider, 2-week certificates in a protected folder.
set -uo pipefail
cd "$(dirname "$0")"
export AZURE_CORE_ONLY_SHOW_ERRORS=true MSYS_NO_PATHCONV=1
source state.env
SECRETS_DIR="${SECRETS_DIR:-$(cygpath -m "$USERPROFILE/.secrets/test")}"
mkdir -p "$SECRETS_DIR"

echo "== tags"
az group update -n "$RG" --tags purpose=appsettings-test delete=yes owner=example expires=2026-12-26 -o none && echo "  ok"

echo "== budget USD 10 on the group (alerts to subscription Owners)"
cat > budget.json <<EOF
{ "properties": { "category": "Cost", "amount": 10, "timeGrain": "Monthly",
  "timePeriod": { "startDate": "2026-12-01T00:00:00Z", "endDate": "2027-02-28T00:00:00Z" },
  "notifications": {
    "actual80":   { "enabled": true, "operator": "GreaterThan", "threshold": 80,  "thresholdType": "Actual",     "contactRoles": ["Owner"], "contactEmails": [] },
    "forecast100":{ "enabled": true, "operator": "GreaterThan", "threshold": 100, "thresholdType": "Forecasted", "contactRoles": ["Owner"], "contactEmails": [] } } } }
EOF
az rest --method PUT --url "https://management.azure.com/subscriptions/$SUB/resourceGroups/$RG/providers/Microsoft.Consumption/budgets/budget-appsettings-test?api-version=2023-05-01" --body @budget.json -o none && echo "  ok"

echo "== Event Grid provider"
az provider register -n Microsoft.EventGrid -o none && echo "  registration requested"

echo "== certificates: replace with 2-week ones in $SECRETS_DIR"
for label in reader settings webcontrib; do
  appid=$(node -p "require('./certs/$label.json').appId")
  az ad app credential reset --id "$appid" --create-cert --end-date 2026-12-19 -o json > "$SECRETS_DIR/$label.reset.json" 2> "$SECRETS_DIR/$label.err" || { echo "  $label: FAILED"; continue; }
  node -e "const fs=require('fs');const j=JSON.parse(fs.readFileSync(process.argv[1],'utf8'));fs.copyFileSync(j.fileWithCertAndPrivateKey,process.argv[2]);fs.unlinkSync(j.fileWithCertAndPrivateKey);fs.unlinkSync(process.argv[1])" "$SECRETS_DIR/$label.reset.json" "$SECRETS_DIR/$label.pem"
  cp "certs/$label.json" "$SECRETS_DIR/$label.json"; rm -f "certs/$label.pem" "$SECRETS_DIR/$label.err"
  echo "  $label: new certificate until 2026-12-19, old one revoked"
done
rm -rf cfg
