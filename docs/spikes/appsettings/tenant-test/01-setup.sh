#!/usr/bin/env bash
# App settings tenant test, phase 1: throwaway resources with dummy canary values. Writes only; never prints values.
set -euo pipefail
cd "$(dirname "$0")"
export AZURE_CORE_ONLY_SHOW_ERRORS=true MSYS_NO_PATHCONV=1
SUF=$(node -e "console.log(require('crypto').randomBytes(3).toString('hex'))")
LOC=eastus2
RG=rg-appsettings-test-$SUF
APP=app-ast-$SUF
cat > state.env <<EOF
SUF=$SUF
LOC=$LOC
RG=$RG
APP=$APP
PLAN=asp-ast-$SUF
KV=kv-ast-$SUF
ST=stast$SUF
SUB=$(az account show --query id -o tsv)
EOF
source state.env
node -e "const c=require('crypto');const r=()=>'CNRY'+c.randomBytes(12).toString('hex');console.log(['CANARY_PLAIN','CANARY_CONN','CANARY_KV','CANARY_SLOT'].map(k=>k+'='+r()).join('\n'))" > canaries.env
source canaries.env

echo "resource group $RG"
az group create -n "$RG" -l "$LOC" --tags purpose=appsettings-test delete=yes -o none
az appservice plan create -g "$RG" -n "$PLAN" --sku S1 --is-linux -o none
az webapp create -g "$RG" -p "$PLAN" -n "$APP" --runtime "NODE:22-lts" -o none
az webapp deployment slot create -g "$RG" -n "$APP" --slot staging -o none
az keyvault create -g "$RG" -n "$KV" -l "$LOC" --enable-rbac-authorization false -o none
az storage account create -g "$RG" -n "$ST" -l "$LOC" --sku Standard_LRS --min-tls-version TLS1_2 --allow-blob-public-access false -o none
echo "resources created"

PID=$(az webapp identity assign -g "$RG" -n "$APP" --query principalId -o tsv)
az keyvault set-policy -n "$KV" --object-id "$PID" --secret-permissions get -o none
az keyvault secret set --vault-name "$KV" -n external-api-key --value "$CANARY_KV" -o none

az webapp config appsettings set -g "$RG" -n "$APP" -o none --settings \
  ORDINARY_A=alpha ORDINARY_B=bravo "PLAIN_SECRET=$CANARY_PLAIN" \
  "KV_REF=@Microsoft.KeyVault(VaultName=$KV;SecretName=external-api-key)"
az webapp config appsettings set -g "$RG" -n "$APP" -o none --slot-settings STICKY_X=prod-sticky
az webapp config connection-string set -g "$RG" -n "$APP" -t SQLAzure -o none --settings "DB=Server=tcp:example.invalid;Database=x;User ID=u;Password=$CANARY_CONN"
az webapp config appsettings set -g "$RG" -n "$APP" --slot staging -o none --settings ORDINARY_A=alpha-staging
az webapp config appsettings set -g "$RG" -n "$APP" --slot staging -o none --slot-settings "STICKY_X=$CANARY_SLOT"
echo "settings written"
