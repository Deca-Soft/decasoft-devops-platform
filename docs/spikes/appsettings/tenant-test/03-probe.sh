#!/usr/bin/env bash
# Phase 3 (run by the owner): what each identity can call and whether any dummy secret comes back.
source "$(dirname "$0")/lib.sh"
ARM=https://management.azure.com
TAG=${1:-probe}
for who in owner reader settings webcontrib; do
  signin_identity "$who"
  dir="out/$TAG/$who"; rm -rf "$dir"
  echo "== $who"
  probe_endpoint "$dir" site                        GET  "$ARM$SITE?api-version=$API"
  probe_endpoint "$dir" config-web                  GET  "$ARM$SITE/config/web?api-version=$API"
  probe_endpoint "$dir" appsettings-get             GET  "$ARM$SITE/config/appsettings?api-version=$API"
  probe_endpoint "$dir" appsettings-list            POST "$ARM$SITE/config/appsettings/list?api-version=$API"
  probe_endpoint "$dir" appsettings-one             GET  "$ARM$SITE/config/appsettings/PLAIN_SECRET?api-version=$API"
  probe_endpoint "$dir" web-appsettings-one         GET  "$ARM$SITE/config/web/appsettings/PLAIN_SECRET?api-version=$API"
  probe_endpoint "$dir" connstrings-get             GET  "$ARM$SITE/config/connectionstrings?api-version=$API"
  probe_endpoint "$dir" connstrings-list            POST "$ARM$SITE/config/connectionstrings/list?api-version=$API"
  probe_endpoint "$dir" web-connstrings-one         GET  "$ARM$SITE/config/web/connectionstrings/DB?api-version=$API"
  probe_endpoint "$dir" kvref-appsettings           GET  "$ARM$SITE/config/configreferences/appsettings?api-version=$API"
  probe_endpoint "$dir" kvref-one                   GET  "$ARM$SITE/config/configreferences/appsettings/KV_REF?api-version=$API"
  probe_endpoint "$dir" kvref-connstrings           GET  "$ARM$SITE/config/configreferences/connectionstrings?api-version=$API"
  probe_endpoint "$dir" snapshots                   GET  "$ARM$SITE/config/web/snapshots?api-version=$API"
  probe_endpoint "$dir" slot-config-names           GET  "$ARM$SITE/config/slotConfigNames?api-version=$API"
  probe_endpoint "$dir" publishing-creds            POST "$ARM$SITE/config/publishingcredentials/list?api-version=$API"
  probe_endpoint "$dir" staging-config-web          GET  "$ARM$SITE/slots/staging/config/web?api-version=$API"
  probe_endpoint "$dir" staging-appsettings-get     GET  "$ARM$SITE/slots/staging/config/appsettings?api-version=$API"
  probe_endpoint "$dir" staging-appsettings-list    POST "$ARM$SITE/slots/staging/config/appsettings/list?api-version=$API"
  probe_endpoint "$dir" resource-graph              POST "$ARM/providers/Microsoft.ResourceGraph/resources?api-version=2022-10-01" "{\"subscriptions\":[\"$SUB\"],\"query\":\"resources | where resourceGroup =~ '$RG'\"}"
  probe_endpoint "$dir" resource-graph-appservice   POST "$ARM/providers/Microsoft.ResourceGraph/resources?api-version=2022-10-01" "{\"subscriptions\":[\"$SUB\"],\"query\":\"appserviceresources | where resourceGroup =~ '$RG'\"}"
  probe_endpoint "$dir" deployments                 GET  "$ARM/subscriptions/$SUB/resourceGroups/$RG/providers/Microsoft.Resources/deployments?api-version=2024-03-01"
  # Kudu with Entra sign-in (no basic auth): the token stays in a variable and is never printed.
  bearer=$(az account get-access-token --query accessToken -o tsv 2>/dev/null)
  for kudu in settings environment; do
    code=$(curl -s -o "$dir/kudu-$kudu.txt" -w '%{http_code}' -H "Authorization: Bearer $bearer" "https://$APP.scm.azurewebsites.net/api/$kudu")
    printf '  %-34s HTTP %s\n' "kudu-$kudu" "$code"
  done
  unset bearer
  scan_canaries "$dir" | sed 's/^/  /'
done
unset AZURE_CONFIG_DIR
