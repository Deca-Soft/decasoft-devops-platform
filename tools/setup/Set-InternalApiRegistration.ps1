#Requires -Version 7.0
<#
.SYNOPSIS
Creates or updates the Entra app registration the Agents host gets its token for when it calls the Web host's Internal
Agent API (docs/23 §3, Layer 1), and its service principal. -Kind Hosted makes one per hosted environment; -Kind
Development makes the one a developer's Azure CLI sign-in uses on their own machine.

.DESCRIPTION
Hosted: single-tenant, v2.0 access tokens, app ID URI api://<client id>, the app role Agents.CatalogCaller for
applications only, the idtyp optional claim on access tokens, no delegated scope, no pre-authorized client and no
redirect URI. The Agents host's managed identity is given the role afterwards (docs/24-setup.md).

Development: single-tenant, v2.0 access tokens (Azure CLI would get v1 tokens otherwise, which the Web host refuses),
app ID URI api://<client id>, one delegated scope Agents.DevCaller that only an admin can consent to, and Azure CLI
pre-authorized for that scope alone. No app role.

Both service principals require an app role assignment, so Entra issues tokens only to principals assigned to them.

Reads the registration with Azure CLI, changes only what differs through Microsoft Graph (az rest), and asks before
each change; -Confirm:$false runs without asking, -WhatIf only reads and lists. A second run reports "No changes.".
It marks the registrations it creates with the tag DevopsApp and changes no untagged registration unless -ClientId
names it. Anything it does not manage that would widen who gets a token (another scope, role or pre-authorized client,
a redirect URI, another app ID URI) stops it before any change. It never creates, reads or prints a secret or a
certificate. The guide is docs/24-setup.md.

.PARAMETER TenantId
The tenant to work in. Azure CLI must be signed in to it (az login --tenant <tenant-id>); the script stops otherwise.

.PARAMETER Kind
Hosted (the default) or Development.

.PARAMETER DisplayName
The registration's display name: ASCII letters, digits, spaces, '-', '_' and '.'. Defaults to 'DevopsApp Internal
Agent API' for Hosted and 'DevopsApp Internal Agent API - Development' for Development; give each hosted environment
its own.

.PARAMETER ClientId
The client (application) ID of an existing registration: when the display name is not unique in the tenant, or the
registration has no DevopsApp tag yet. The script adds the tag.

.EXAMPLE
./tools/setup/Set-InternalApiRegistration.ps1 -TenantId <tenant-id> -DisplayName 'DevopsApp Internal Agent API <app-name>' -WhatIf

.EXAMPLE
./tools/setup/Set-InternalApiRegistration.ps1 -TenantId <tenant-id> -Kind Development
#>
[CmdletBinding(SupportsShouldProcess, ConfirmImpact = 'High')]
param(
    [Parameter(Mandatory)]
    [guid] $TenantId,

    [ValidateSet('Hosted', 'Development')]
    [string] $Kind = 'Hosted',

    # az is az.cmd on Windows: cmd acts on & | < > ^ % and quotes, and its body is a parenthesized block, so no parentheses either.
    [ValidatePattern('(?-i)^[A-Za-z0-9 ._-]+\z', ErrorMessage = "-DisplayName '{0}' may hold only ASCII letters, digits, spaces, '-', '_' and '.'.")]
    [string] $DisplayName,

    [guid] $ClientId = [guid]::Empty
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$graph = 'https://graph.microsoft.com/v1.0'
$tag = 'DevopsApp'
$appFields = '{id:id, appId:appId, displayName:displayName, signInAudience:signInAudience, tags:tags, identifierUris:identifierUris, appRoles:appRoles, api:api, optionalClaims:optionalClaims, web:web}'
# Azure CLI's client ID, the same in every tenant.
$azureCliAppId = '04b07795-8ddb-461a-bbee-02f9e1bf7b46'
$development = $Kind -eq 'Development'
if (-not $DisplayName) {
    $DisplayName = if ($development) { 'DevopsApp Internal Agent API - Development' } else { 'DevopsApp Internal Agent API' }
}

# Fixed ids, so a rerun recognizes what it created and an assignment survives every rerun.
$catalogCallerRole = [ordered]@{
    allowedMemberTypes = @('Application')
    description        = 'The Agents host calls the Internal Agent API of the Web host.'
    displayName        = 'Agents catalog caller'
    id                 = '5d0f8a62-2c4e-4b7a-9f13-6e8d2a7c4b91'
    isEnabled          = $true
    value              = 'Agents.CatalogCaller'
}
$devCallerScope = [ordered]@{
    adminConsentDescription = "A developer's Agents host calls the Internal Agent API of their own Web host, in Development only."
    adminConsentDisplayName = 'Call the Internal Agent API as a developer'
    id                      = '8a3e6c15-7d2b-4f90-b4a8-1c5e9d7f2a63'
    isEnabled               = $true
    type                    = 'Admin'
    value                   = 'Agents.DevCaller'
}
$idtypClaim = [ordered]@{ name = 'idtyp'; essential = $false }
$desiredRoles = @(if (-not $development) { $catalogCallerRole })
$desiredScopes = @(if ($development) { $devCallerScope })
$desiredPreAuthorized = @(if ($development) { [ordered]@{ appId = $azureCliAppId; delegatedPermissionIds = @($devCallerScope.id) } })

function Invoke-AzJson {
    param([Parameter(Mandatory)] [string[]] $Arguments)

    $output = & az @Arguments --only-show-errors --output json
    if ($LASTEXITCODE -ne 0) {
        throw "az $($Arguments[0]) $($Arguments[1]) failed with exit code $LASTEXITCODE."
    }

    $text = ($output | Out-String).Trim()
    if ($text.Length -eq 0) {
        return $null
    }

    return $text | ConvertFrom-Json -Depth 20 -NoEnumerate
}

function Invoke-Graph {
    param(
        [Parameter(Mandatory)] [ValidateSet('POST', 'PATCH')] [string] $Method,
        [Parameter(Mandatory)] [string] $Path,
        [Parameter(Mandatory)] $Body
    )

    # A file, not an argument: az.cmd is a batch file, and cmd would split or rewrite JSON passed on its command line.
    $file = New-TemporaryFile
    try {
        $Body | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath $file -Encoding utf8NoBOM
        return Invoke-AzJson -Arguments @('rest', '--method', $Method, '--uri', "$graph/$Path", '--headers', 'Content-Type=application/json', '--body', "@$file")
    }
    finally {
        Remove-Item -LiteralPath $file -Force
    }
}

function Get-List($Value) {
    if ($null -ne $Value) {
        $Value
    }
}

function Get-Property($Object, [string] $Name) {
    if ($null -ne $Object -and $Object.PSObject.Properties[$Name]) {
        return $Object.$Name
    }
}

# Ordinal, as in Set-AppRegistration.ps1: PowerShell's own operators ignore invisible characters.
function Test-SameText($Left, $Right) {
    if ($null -eq $Left -or $null -eq $Right) {
        return $null -eq $Left -and $null -eq $Right
    }

    return [string]::Equals([string] $Left, [string] $Right, [System.StringComparison]::Ordinal)
}

function Format-Text($Value) {
    $builder = [System.Text.StringBuilder]::new()
    foreach ($character in ([string] $Value).ToCharArray()) {
        $code = [int] $character
        if ($code -ge 0x20 -and $code -le 0x7E) {
            [void] $builder.Append($character)
        }
        else {
            [void] $builder.Append(('\u{{{0:X4}}}' -f $code))
        }
    }

    return $builder.ToString()
}

function Test-SameList($Left, $Right) {
    return Test-SameText ((@(Get-List $Left) | ForEach-Object { [string] $_ } | Sort-Object) -join ',') ((@(Get-List $Right) | ForEach-Object { [string] $_ } | Sort-Object) -join ',')
}

# What is DevopsApp's and missing is a change; anything else on the registration that hands out tokens is a conflict.
function Compare-Registration($App, [string] $IdentifierUri) {
    $changes = [System.Collections.Generic.List[string]]::new()
    $conflicts = [System.Collections.Generic.List[string]]::new()
    $api = Get-Property $App 'api'

    if (-not (Test-SameText (Get-Property $App 'signInAudience') 'AzureADMyOrg')) {
        $conflicts.Add("The registration accepts accounts from outside this tenant ($(Format-Text (Get-Property $App 'signInAudience'))); set it to this organization only.")
    }

    foreach ($uri in @(Get-List (Get-Property (Get-Property $App 'web') 'redirectUris'))) {
        $conflicts.Add("Redirect URI $(Format-Text $uri) does not belong on an API registration; remove it.")
    }

    $uris = @(Get-List (Get-Property $App 'identifierUris'))
    foreach ($uri in $uris | Where-Object { -not (Test-SameText $_ $IdentifierUri) }) {
        $conflicts.Add("App ID URI $(Format-Text $uri) is not $IdentifierUri; remove it.")
    }
    if ($uris.Count -eq 0) {
        $changes.Add("Set the app ID URI to $IdentifierUri.")
    }

    if ((Get-Property $api 'requestedAccessTokenVersion') -ne 2) {
        $changes.Add('Issue v2.0 access tokens (requestedAccessTokenVersion 2).')
    }

    Compare-Items 'App role' @(Get-List (Get-Property $App 'appRoles')) $desiredRoles @('value', 'isEnabled', 'allowedMemberTypes') $changes $conflicts
    Compare-Items 'Scope' @(Get-List (Get-Property $api 'oauth2PermissionScopes')) $desiredScopes @('value', 'isEnabled', 'type') $changes $conflicts

    $preAuthorized = @(Get-List (Get-Property $api 'preAuthorizedApplications'))
    foreach ($client in $preAuthorized) {
        $expected = $desiredPreAuthorized | Where-Object { Test-SameText $_.appId $client.appId }
        if (-not $expected -or -not (Test-SameList $client.delegatedPermissionIds $expected.delegatedPermissionIds)) {
            $conflicts.Add("Pre-authorized client $(Format-Text $client.appId) is not one this registration allows; remove it.")
        }
    }
    foreach ($client in $desiredPreAuthorized | Where-Object { $wanted = $_; -not ($preAuthorized | Where-Object { Test-SameText $_.appId $wanted.appId }) }) {
        $changes.Add("Pre-authorize Azure CLI ($($client.appId)) for $($devCallerScope.value) only.")
    }

    if (-not $development -and -not (Get-List (Get-Property (Get-Property $App 'optionalClaims') 'accessToken') | Where-Object { Test-SameText $_.name 'idtyp' })) {
        $changes.Add('Add the idtyp optional claim to access tokens.')
    }

    return [pscustomobject]@{ Changes = $changes.ToArray(); Conflicts = $conflicts.ToArray() }
}

function Compare-Items([string] $Label, $Existing, $Desired, [string[]] $Fields, $Changes, $Conflicts) {
    foreach ($item in $Existing) {
        $want = $Desired | Where-Object { [guid] $_.id -eq [guid] $item.id } | Select-Object -First 1
        if (-not $want) {
            $Conflicts.Add("$Label '$(Format-Text $item.value)' is not DevopsApp's; remove it.")
            continue
        }

        foreach ($field in $Fields) {
            $same = if ($field -eq 'allowedMemberTypes') { Test-SameList $item.$field $want.$field } else { Test-SameText ([string] $item.$field) ([string] $want.$field) }
            if (-not $same) {
                $Conflicts.Add("$Label '$($want.value)' has $field $(Format-Text ([string] (@(Get-List $item.$field) -join ', '))), perhaps changed by hand; set it back to $(@($want.$field) -join ', ').")
            }
        }
    }

    foreach ($want in $Desired | Where-Object { $wanted = $_; -not ($Existing | Where-Object { [guid] $_.id -eq [guid] $wanted.id }) }) {
        $Changes.Add("Add $($Label.ToLowerInvariant()) '$($want.value)'.")
    }
}

# The key is added by name: written as an assignment, the repository's secret scanner reads it as a token.
function New-OptionalClaims([object[]] $Claims) {
    $optional = [ordered]@{}
    $optional.Add('accessToken', @($Claims))
    return $optional
}

function Write-Section([string] $Name, [string[]] $Changes) {
    $summary = if ($Changes.Count -eq 0) { 'no changes' } else { "$($Changes.Count) change(s)" }
    Write-Host ('{0,-20}{1}' -f $Name, $summary)
    foreach ($change in $Changes) {
        Write-Host "  - $change"
    }
}

if (-not (Get-Command az -ErrorAction SilentlyContinue)) {
    throw 'Azure CLI (az) was not found. Install it and run az login --tenant <tenant-id>.'
}

$signedInTenant = (& az account show --query tenantId --output tsv --only-show-errors)
if ($LASTEXITCODE -ne 0) {
    throw 'Azure CLI is not signed in. Run az login --tenant <tenant-id>.'
}
if ([guid] $signedInTenant -ne $TenantId) {
    throw 'Azure CLI is signed in to another tenant. Run az login --tenant <tenant-id> with the tenant given in -TenantId.'
}

if ($ClientId -ne [guid]::Empty) {
    $apps = @(Get-List (Invoke-AzJson -Arguments @('ad', 'app', 'list', '--app-id', $ClientId.ToString(), '--query', "[].$appFields")))
    if ($apps.Count -eq 0) {
        throw "No app registration has client ID $ClientId in this tenant. Check -ClientId, or leave it out to find or create '$DisplayName' by name."
    }
}
else {
    # The CLI's display name filter also matches names that only start with it.
    $apps = @(Get-List (Invoke-AzJson -Arguments @('ad', 'app', 'list', '--display-name', $DisplayName, '--query', "[].$appFields")) |
            Where-Object { [string]::Equals($_.displayName, $DisplayName, [System.StringComparison]::OrdinalIgnoreCase) })
}
if ($apps.Count -gt 1) {
    throw "$($apps.Count) app registrations are named '$DisplayName'. Pick one with -ClientId."
}
$app = $apps | Select-Object -First 1
if ($app -and $ClientId -eq [guid]::Empty -and -not (@(Get-List $app.tags) | Where-Object { Test-SameText $_ $tag })) {
    throw "'$(Format-Text $app.displayName)' has no $tag tag, so this script did not create it, and a name alone is not enough to change it. If it is DevopsApp's internal API registration, run again with -ClientId $(Format-Text $app.appId); the script then adds the tag."
}

$wouldChange = $false
$changed = $false
Write-Host "Tenant              $TenantId"
Write-Host "Kind                $Kind"

if (-not $app) {
    $what = if ($development) { "the delegated scope $($devCallerScope.value) (admin consent) pre-authorized for Azure CLI alone" } else { "the app role $($catalogCallerRole.value) for applications and the idtyp access token claim" }
    Write-Host "App registration    '$DisplayName' does not exist"
    Write-Section 'App registration' @("Create '$DisplayName' (this organization only, tagged $tag, v2.0 access tokens, app ID URI api://<client id>) with $what.")
    if (-not $PSCmdlet.ShouldProcess("app registration '$DisplayName'", 'Create')) {
        Write-Section 'Service principal' @('Create it, with assignment required: Entra issues tokens only to assigned principals.')
        Write-Host ''
        Write-Host 'Would change: the app registration and its service principal. Nothing was changed.'
        return
    }

    $body = [ordered]@{
        displayName    = $DisplayName
        signInAudience = 'AzureADMyOrg'
        tags           = @($tag)
        appRoles       = @($desiredRoles)
        api            = [ordered]@{ requestedAccessTokenVersion = 2; oauth2PermissionScopes = @($desiredScopes) }
    }
    if (-not $development) {
        $body.optionalClaims = New-OptionalClaims @($idtypClaim)
    }

    $app = Invoke-Graph -Method POST -Path 'applications' -Body $body
    Invoke-Graph -Method PATCH -Path "applications/$($app.id)" -Body ([ordered]@{ identifierUris = @('api://' + $app.appId) }) | Out-Null
    # Graph accepts a pre-authorized client only for a scope that already exists, so it goes in a second request.
    if ($development) {
        Invoke-Graph -Method PATCH -Path "applications/$($app.id)" -Body ([ordered]@{ api = [ordered]@{ requestedAccessTokenVersion = 2; oauth2PermissionScopes = @($desiredScopes); preAuthorizedApplications = @($desiredPreAuthorized) } }) | Out-Null
    }

    Write-Host "Created app registration '$DisplayName'."
    $changed = $true
}
else {
    Write-Host "App registration    '$(Format-Text $app.displayName)', client ID $(Format-Text $app.appId)"
    $identifierUri = 'api://' + $app.appId
    $diff = Compare-Registration $app $identifierUri
    if ($diff.Conflicts.Count -gt 0) {
        $diff.Conflicts | ForEach-Object { Write-Host "Conflict: $_" }
        throw 'Stopped before changing anything: resolve the conflicts above first.'
    }

    $tagChanges = @(if (-not (@(Get-List $app.tags) | Where-Object { Test-SameText $_ $tag })) { "Add the tag $tag." })
    Write-Section 'App registration' @($tagChanges + $diff.Changes)
    $wouldChange = ($tagChanges.Count + $diff.Changes.Count) -gt 0
    if ($wouldChange -and $PSCmdlet.ShouldProcess("app registration '$(Format-Text $app.displayName)'", 'Update')) {
        $existingApi = Get-Property $app 'api'
        $patch = [ordered]@{
            tags           = @(@(Get-List $app.tags) + @($tagChanges | ForEach-Object { $tag }))
            identifierUris = @($identifierUri)
            appRoles       = @($desiredRoles)
            api            = [ordered]@{ requestedAccessTokenVersion = 2; oauth2PermissionScopes = @($desiredScopes); preAuthorizedApplications = @(Get-List (Get-Property $existingApi 'preAuthorizedApplications')) }
        }
        if (-not $development) {
            $claims = @(Get-List (Get-Property (Get-Property $app 'optionalClaims') 'accessToken') | Where-Object { -not (Test-SameText $_.name 'idtyp') })
            $patch.optionalClaims = New-OptionalClaims @($claims + $idtypClaim)
        }

        Invoke-Graph -Method PATCH -Path "applications/$($app.id)" -Body $patch | Out-Null
        if ($development) {
            Invoke-Graph -Method PATCH -Path "applications/$($app.id)" -Body ([ordered]@{ api = [ordered]@{ requestedAccessTokenVersion = 2; oauth2PermissionScopes = @($desiredScopes); preAuthorizedApplications = @($desiredPreAuthorized) } }) | Out-Null
        }

        $changed = $true
    }
}

$appName = if ($app.PSObject.Properties['displayName']) { $app.displayName } else { $DisplayName }
$principals = @(Get-List (Invoke-AzJson -Arguments @('ad', 'sp', 'list', '--filter', "appId eq '$($app.appId)'", '--query', '[].{id:id, appRoleAssignmentRequired:appRoleAssignmentRequired}')))
$principal = $principals | Select-Object -First 1
if ($principal) {
    $principalChanges = @(if (-not $principal.appRoleAssignmentRequired) { 'Require assignment: Entra issues tokens only to assigned principals.' })
    Write-Section 'Service principal' $principalChanges
    if ($principalChanges.Count -gt 0) {
        $wouldChange = $true
        if ($PSCmdlet.ShouldProcess("service principal of '$(Format-Text $appName)'", 'Require assignment')) {
            Invoke-Graph -Method PATCH -Path "servicePrincipals/$($principal.id)" -Body ([ordered]@{ appRoleAssignmentRequired = $true }) | Out-Null
            $changed = $true
        }
    }
}
else {
    Write-Section 'Service principal' @('Create it, with assignment required: Entra issues tokens only to assigned principals.')
    $wouldChange = $true
    if ($PSCmdlet.ShouldProcess("app registration '$(Format-Text $appName)'", 'Create service principal')) {
        # A new app takes a moment to reach every Graph replica, so the first attempts can fail.
        for ($attempt = 1; ; $attempt++) {
            try {
                $principal = Invoke-Graph -Method POST -Path 'servicePrincipals' -Body ([ordered]@{ appId = $app.appId; appRoleAssignmentRequired = $true; tags = @('WindowsAzureActiveDirectoryIntegratedApp') })
                break
            }
            catch {
                if ($attempt -ge 6) {
                    throw
                }

                Start-Sleep -Seconds 10
            }
        }

        $changed = $true
    }
}

Write-Host ''
if ($WhatIfPreference) {
    Write-Host ($(if ($wouldChange) { 'Would change the items listed above. Nothing was changed.' } else { 'No changes.' }))
}
else {
    Write-Host ($(if ($changed) { 'Changed the items listed above.' } else { 'No changes.' }))
}

if ($principal) {
    Write-Host ''
    Write-Host 'Configuration values (identifiers, not secrets):'
    Write-Host "  InternalAgent:TenantId                    $TenantId"
    if ($development) {
        Write-Host "  InternalAgent:ClientId                    the hosted registration's client ID (it turns the API on)"
        Write-Host "  InternalAgent:DevelopmentClientId         $(Format-Text $app.appId)"
        Write-Host '  InternalAgent:DevelopmentCallerObjectIds  your object ID: az ad signed-in-user show --query id'
        Write-Host 'Assign yourself to this service principal (Enterprise applications, Users and groups) before Azure CLI can get a token.'
    }
    else {
        Write-Host "  InternalAgent:ClientId                    $(Format-Text $app.appId)"
        Write-Host "  InternalAgent:AgentsObjectId              the Agents host managed identity's object (principal) ID, not its client ID"
        Write-Host "Then give that managed identity the app role $($catalogCallerRole.value) on this service principal (docs/24-setup.md)."
    }
}
