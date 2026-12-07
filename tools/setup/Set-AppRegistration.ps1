#Requires -Version 7.0
<#
.SYNOPSIS
Creates or updates DevopsApp's Entra app registration: its app roles, its web redirect URIs and its service principal.

.DESCRIPTION
Reads the registration with Azure CLI, compares it with the roles in app-roles.json and the redirect URIs built from
-RedirectBaseUrl, and changes only what differs, through Microsoft Graph (az rest). A second run reports "No changes."

With -WhatIf it only reads and lists what it would change.

It never creates, reads or prints a client secret or a certificate. Roles and redirect URIs it does not manage are
left as they are and listed as notes. The guide is docs/24-setup.md.

.PARAMETER TenantId
The tenant to work in. Azure CLI must be signed in to it (az login --tenant <tenant-id>); the script stops otherwise.

.PARAMETER DisplayName
The registration's display name. Used to find it when -ClientId is not given, and to name a new one.

.PARAMETER ClientId
The client (application) ID of an existing registration, when the display name is not unique in the tenant.

.PARAMETER RedirectBaseUrl
Where the app runs, as https://host[:port]. Each gets <url>/signin-oidc and <url>/signout-callback-oidc.
https://localhost covers every local port: Entra ignores the port of a localhost redirect URI.

.PARAMETER LogoutUrl
The front-channel logout URL. Defaults to <first -RedirectBaseUrl>/signout-oidc.

.EXAMPLE
./tools/setup/Set-AppRegistration.ps1 -TenantId <tenant-id> -WhatIf

.EXAMPLE
./tools/setup/Set-AppRegistration.ps1 -TenantId <tenant-id> -RedirectBaseUrl https://localhost, https://<app-name>.azurewebsites.net
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory)]
    [guid] $TenantId,

    [ValidateNotNullOrEmpty()]
    [string] $DisplayName = 'DevopsApp-local',

    [guid] $ClientId = [guid]::Empty,

    [ValidateCount(1, 20)]
    [uri[]] $RedirectBaseUrl = @('https://localhost'),

    [uri] $LogoutUrl
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$graph = 'https://graph.microsoft.com/v1.0'
$appFields = '{id:id, appId:appId, displayName:displayName, signInAudience:signInAudience, appRoles:appRoles, web:web}'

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

function ConvertTo-GraphRole($Role, [bool] $Enabled) {
    return [ordered]@{
        allowedMemberTypes = @(Get-List $Role.allowedMemberTypes)
        description        = $Role.description
        displayName        = $Role.displayName
        id                 = [string] $Role.id
        isEnabled          = $Enabled
        value              = $Role.value
    }
}

function Compare-AppRoles($Existing, $Desired) {
    $roles = [System.Collections.Generic.List[object]]::new()
    $changes = [System.Collections.Generic.List[string]]::new()
    $notes = [System.Collections.Generic.List[string]]::new()
    $conflicts = [System.Collections.Generic.List[string]]::new()

    foreach ($role in $Existing) {
        if (-not ($Desired | Where-Object { [guid] $_.id -eq [guid] $role.id })) {
            $roles.Add((ConvertTo-GraphRole $role $role.isEnabled))
            $notes.Add("Role '$($role.value)' is not one of DevopsApp's roles; left as it is.")
        }
    }

    foreach ($want in $Desired) {
        $have = $Existing | Where-Object { [guid] $_.id -eq [guid] $want.id } | Select-Object -First 1
        $sameValue = $Existing | Where-Object { $_.value -ceq $want.value -and [guid] $_.id -ne [guid] $want.id } | Select-Object -First 1
        if ($sameValue) {
            $conflicts.Add("Role '$($want.value)' exists with another id. Moving it to the fixed id would drop its assignments: change it by hand (docs/24-setup.md, 'Troubleshooting').")
            continue
        }

        $roles.Add((ConvertTo-GraphRole $want $true))
        if (-not $have) {
            $changes.Add("Add role '$($want.value)'.")
            continue
        }

        $differs = @(
            if ($have.value -cne $want.value) { 'value' }
            if ($have.displayName -cne $want.displayName) { 'display name' }
            if ($have.description -cne $want.description) { 'description' }
            if (-not $have.isEnabled) { 'enabled' }
            if (((@(Get-List $have.allowedMemberTypes) | Sort-Object) -join ',') -cne ((@($want.allowedMemberTypes) | Sort-Object) -join ',')) { 'member types' }
        )
        if ($differs.Count -gt 0) {
            $changes.Add("Update role '$($want.value)': $($differs -join ', ').")
        }
    }

    return [pscustomobject]@{ Roles = $roles.ToArray(); Changes = $changes.ToArray(); Notes = $notes.ToArray(); Conflicts = $conflicts.ToArray() }
}

function Compare-Web($Existing, [string[]] $RedirectUris, [string] $Logout) {
    $changes = [System.Collections.Generic.List[string]]::new()
    $notes = [System.Collections.Generic.List[string]]::new()
    $have = @(Get-List $Existing.redirectUris)

    foreach ($uri in $RedirectUris | Where-Object { $have -cnotcontains $_ }) {
        $changes.Add("Add redirect URI $uri.")
    }

    foreach ($uri in $have | Where-Object { $RedirectUris -cnotcontains $_ }) {
        $notes.Add("Redirect URI $uri is not in -RedirectBaseUrl; left as it is.")
    }

    if ($Existing.logoutUrl -cne $Logout) {
        $changes.Add("Set the front-channel logout URL to $Logout.")
    }

    $implicit = $Existing.implicitGrantSettings
    if ($implicit -and ($implicit.enableIdTokenIssuance -or $implicit.enableAccessTokenIssuance)) {
        $changes.Add('Turn off implicit grant tokens: the app signs in with the authorization code flow.')
    }

    $web = [ordered]@{
        redirectUris          = @($have + @($RedirectUris | Where-Object { $have -cnotcontains $_ }))
        logoutUrl             = $Logout
        implicitGrantSettings = [ordered]@{ enableIdTokenIssuance = $false; enableAccessTokenIssuance = $false }
    }
    if ($Existing.PSObject.Properties['homePageUrl'] -and $Existing.homePageUrl) {
        $web.homePageUrl = $Existing.homePageUrl
    }

    return [pscustomobject]@{ Web = $web; Changes = $changes.ToArray(); Notes = $notes.ToArray() }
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

$bases = @(foreach ($base in $RedirectBaseUrl) {
        if (-not $base.IsAbsoluteUri -or $base.Scheme -ne 'https' -or $base.AbsolutePath -ne '/' -or $base.Query -or $base.Fragment) {
            throw "-RedirectBaseUrl '$base' must be https://host[:port] with no path, query or fragment."
        }

        $base.GetLeftPart([UriPartial]::Authority)
    })
$redirectUris = @($bases | ForEach-Object { "$_/signin-oidc"; "$_/signout-callback-oidc" } | Select-Object -Unique)
$logout = if ($LogoutUrl) { $LogoutUrl.AbsoluteUri } else { "$($bases[0])/signout-oidc" }

$signedInTenant = (& az account show --query tenantId --output tsv --only-show-errors)
if ($LASTEXITCODE -ne 0) {
    throw 'Azure CLI is not signed in. Run az login --tenant <tenant-id>.'
}
if ([guid] $signedInTenant -ne $TenantId) {
    throw 'Azure CLI is signed in to another tenant. Run az login --tenant <tenant-id> with the tenant given in -TenantId.'
}

$desiredRoles = @(Get-Content -LiteralPath (Join-Path $PSScriptRoot 'app-roles.json') -Raw | ConvertFrom-Json -Depth 5)

$apps = @(if ($ClientId -ne [guid]::Empty) {
        Get-List (Invoke-AzJson -Arguments @('ad', 'app', 'list', '--app-id', $ClientId.ToString(), '--query', "[].$appFields"))
    }
    else {
        # The CLI's display name filter also matches names that only start with it.
        Get-List (Invoke-AzJson -Arguments @('ad', 'app', 'list', '--display-name', $DisplayName, '--query', "[].$appFields")) | Where-Object { $_.displayName -eq $DisplayName }
    })
if ($apps.Count -gt 1) {
    throw "$($apps.Count) app registrations are named '$DisplayName'. Pick one with -ClientId."
}
$app = $apps | Select-Object -First 1

$notes = [System.Collections.Generic.List[string]]::new()
$wouldChange = $false
Write-Host "Tenant              $TenantId"

if (-not $app) {
    Write-Host "App registration    '$DisplayName' does not exist"
    Write-Section 'App registration' @("Create '$DisplayName' (this organization only) with $($desiredRoles.Count) app roles and $($redirectUris.Count) redirect URIs.")
    Write-Section 'Service principal' @('Create it.')

    if (-not $PSCmdlet.ShouldProcess("app registration '$DisplayName'", 'Create')) {
        Write-Host ''
        Write-Host 'Would change: the app registration and its service principal. Nothing was changed.'
        return
    }

    $web = (Compare-Web ([pscustomobject]@{ redirectUris = @(); logoutUrl = $null; implicitGrantSettings = $null }) $redirectUris $logout).Web
    $roles = @($desiredRoles | ForEach-Object { ConvertTo-GraphRole $_ $true })
    $app = Invoke-Graph -Method POST -Path 'applications' -Body ([ordered]@{
            displayName    = $DisplayName
            signInAudience = 'AzureADMyOrg'
            appRoles       = $roles
            web            = $web
        })
    Write-Host "Created app registration '$DisplayName'."
    $changed = $true
}
else {
    Write-Host "App registration    '$($app.displayName)', client ID $($app.appId)"
    if ($app.signInAudience -ne 'AzureADMyOrg') {
        $notes.Add("The registration accepts accounts from outside this tenant ($($app.signInAudience)); docs/22 explains what that allows. Left as it is.")
    }

    $roleDiff = Compare-AppRoles @(Get-List $app.appRoles) $desiredRoles
    $webDiff = Compare-Web $app.web $redirectUris $logout
    $roleDiff.Notes + $webDiff.Notes | ForEach-Object { $notes.Add($_) }

    if ($roleDiff.Conflicts.Count -gt 0) {
        $roleDiff.Conflicts | ForEach-Object { Write-Host "Conflict: $_" }
        throw 'Stopped before changing anything: resolve the conflicts above first.'
    }

    Write-Section 'App roles' $roleDiff.Changes
    Write-Section 'Redirect URIs' $webDiff.Changes
    $changed = $false

    if ($roleDiff.Changes.Count -gt 0 -and $PSCmdlet.ShouldProcess("app registration '$($app.displayName)'", 'Update app roles')) {
        Invoke-Graph -Method PATCH -Path "applications/$($app.id)" -Body ([ordered]@{ appRoles = $roleDiff.Roles }) | Out-Null
        $changed = $true
    }

    if ($webDiff.Changes.Count -gt 0 -and $PSCmdlet.ShouldProcess("app registration '$($app.displayName)'", 'Update redirect URIs')) {
        Invoke-Graph -Method PATCH -Path "applications/$($app.id)" -Body ([ordered]@{ web = $webDiff.Web }) | Out-Null
        $changed = $true
    }

    $wouldChange = $roleDiff.Changes.Count -gt 0 -or $webDiff.Changes.Count -gt 0
}

$principals = @(Get-List (Invoke-AzJson -Arguments @('ad', 'sp', 'list', '--filter', "appId eq '$($app.appId)'", '--query', '[].{id:id, tags:tags}')))
$principal = $principals | Select-Object -First 1
if ($principal) {
    Write-Section 'Service principal' @()
    if (@(Get-List $principal.tags) -notcontains 'WindowsAzureActiveDirectoryIntegratedApp') {
        $notes.Add("Enterprise applications' default filter hides this service principal: clear the filters and search by name.")
    }
}
else {
    Write-Section 'Service principal' @('Create it.')
    $wouldChange = $true
    if ($PSCmdlet.ShouldProcess("app registration '$($app.displayName)'", 'Create service principal')) {
        # The tag the portal sets, so the default filter of Enterprise applications shows it. A new app takes a moment
        # to reach every Graph replica, so the first attempts can fail.
        for ($attempt = 1; ; $attempt++) {
            try {
                $principal = Invoke-Graph -Method POST -Path 'servicePrincipals' -Body ([ordered]@{ appId = $app.appId; tags = @('WindowsAzureActiveDirectoryIntegratedApp') })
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

foreach ($note in $notes) {
    Write-Host "Note: $note"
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
    Write-Host "  AzureAd:TenantId               $TenantId"
    Write-Host "  AzureAd:ClientId               $($app.appId)"
    Write-Host "  EntraCheck:ServicePrincipalId  $($principal.id)"
    Write-Host "  Azure:TenantId                 $TenantId"
}
