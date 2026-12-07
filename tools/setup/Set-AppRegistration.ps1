#Requires -Version 7.0
<#
.SYNOPSIS
Creates or updates one of DevopsApp's Entra app registrations: its app roles, its web redirect URIs and its service
principal. Run it once per environment: one registration for local development, one for each App Service.

.DESCRIPTION
Reads the registration with Azure CLI, compares it with the roles in app-roles.json, the Microsoft Graph delegated
permissions openid and profile that sign-in asks for, and the redirect URIs built from -RedirectBaseUrl, and changes
only what differs, through Microsoft Graph (az rest). A second run reports "No changes."

It asks before each change; -Confirm:$false runs without asking. With -WhatIf it only reads and lists what it would
change.

It marks the registrations it creates with the tag DevopsApp and changes no untagged registration unless -ClientId
names it. It never creates, reads or prints a client secret or a certificate. Roles and redirect URIs it does not
manage, and a front-channel logout URL already set, are left as they are and listed as notes. The guide is
docs/24-setup.md.

.PARAMETER TenantId
The tenant to work in. Azure CLI must be signed in to it (az login --tenant <tenant-id>); the script stops otherwise.

.PARAMETER DisplayName
The registration's display name: ASCII letters, digits, spaces, '-', '_' and '.'. Used to find it when -ClientId is not
given, and to name a new one.

.PARAMETER ClientId
The client (application) ID of an existing registration: when the display name is not unique in the tenant, or the
registration has no DevopsApp tag yet. The script adds the tag.

.PARAMETER RedirectBaseUrl
Where this environment runs, as https://host[:port]. Each gets <url>/signin-oidc and <url>/signout-callback-oidc.
https://localhost covers every local port: Entra ignores the port of a localhost redirect URI. Localhost and hosted
URLs never share a registration: the script refuses a mix within -RedirectBaseUrl, and a URL of the other kind than
the registration's existing redirect URIs.

.PARAMETER LogoutUrl
The front-channel logout URL, set only when the registration has none. Defaults to <first -RedirectBaseUrl>/signout-oidc.

.PARAMETER ApplyRoleChanges
Sets back a DevopsApp role whose value, member types or enabled state was changed by hand. Without it the script
reports the difference as a conflict and changes nothing.

.EXAMPLE
./tools/setup/Set-AppRegistration.ps1 -TenantId <tenant-id> -WhatIf

.EXAMPLE
./tools/setup/Set-AppRegistration.ps1 -TenantId <tenant-id> -DisplayName DevopsApp-<app-name> -RedirectBaseUrl https://<app-name>.azurewebsites.net
#>
[CmdletBinding(SupportsShouldProcess, ConfirmImpact = 'High')]
param(
    [Parameter(Mandatory)]
    [guid] $TenantId,

    # az is az.cmd on Windows, and cmd acts on & | < > ^ % and quotes in its arguments.
    [ValidatePattern('(?-i)^[A-Za-z0-9 ._-]+\z', ErrorMessage = "-DisplayName '{0}' may hold only ASCII letters, digits, spaces, '-', '_' and '.'.")]
    [string] $DisplayName = 'DevopsApp-local',

    [guid] $ClientId = [guid]::Empty,

    [ValidateCount(1, 20)]
    [uri[]] $RedirectBaseUrl = @('https://localhost'),

    [uri] $LogoutUrl,

    [switch] $ApplyRoleChanges
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$graph = 'https://graph.microsoft.com/v1.0'
$tag = 'DevopsApp'
$appFields = '{id:id, appId:appId, displayName:displayName, signInAudience:signInAudience, tags:tags, appRoles:appRoles, requiredResourceAccess:requiredResourceAccess, web:web}'
# Microsoft Graph's app ID and its delegated openid and profile permissions, the same in every tenant:
# https://learn.microsoft.com/graph/permissions-reference
$graphAppId = '00000003-0000-0000-c000-000000000000'
$signInScopes = [ordered]@{ openid = '37f7f235-527c-4136-accd-4a02d197296e'; profile = '14dad69e-099b-42c9-810b-d002981feec1' }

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

# PowerShell's equality and containment operators use the invariant culture, which ignores invisible and control
# characters (U+00AD, U+200B, U+FEFF and NUL among them) and treats canonically equivalent forms as equal.
function Test-SameText($Left, $Right, [switch] $IgnoreCase) {
    if ($null -eq $Left -or $null -eq $Right) {
        return $null -eq $Left -and $null -eq $Right
    }

    if ($Left -isnot [string] -or $Right -isnot [string]) {
        throw "Test-SameText compares strings only, not $($Left.GetType().Name) and $($Right.GetType().Name)."
    }

    $comparison = if ($IgnoreCase) { [System.StringComparison]::OrdinalIgnoreCase } else { [System.StringComparison]::Ordinal }
    return [string]::Equals($Left, $Right, $comparison)
}

function Test-TextIn($List, $Value, [switch] $IgnoreCase) {
    foreach ($item in $List) {
        if (Test-SameText $item $Value -IgnoreCase:$IgnoreCase) {
            return $true
        }
    }

    return $false
}

# For messages that show Azure text: anything outside printable ASCII, so an invisible, control or combining character
# shows as \u{XXXX} instead of looking like the value it differs from.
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

function Test-InvisibleCharacter([string] $Text) {
    foreach ($character in $Text.ToCharArray()) {
        $category = [char]::GetUnicodeCategory($character)
        if ($category -eq [System.Globalization.UnicodeCategory]::Control -or $category -eq [System.Globalization.UnicodeCategory]::Format) {
            return $true
        }
    }

    return $false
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

function Compare-AppRoles($Existing, $Desired, [bool] $Apply) {
    $roles = [System.Collections.Generic.List[object]]::new()
    $changes = [System.Collections.Generic.List[string]]::new()
    $notes = [System.Collections.Generic.List[string]]::new()
    $conflicts = [System.Collections.Generic.List[string]]::new()

    foreach ($role in $Existing) {
        if (-not ($Desired | Where-Object { [guid] $_.id -eq [guid] $role.id })) {
            $roles.Add((ConvertTo-GraphRole $role $role.isEnabled))
            $notes.Add("Role '$(Format-Text $role.value)' is not one of DevopsApp's roles; left as it is.")
        }
    }

    foreach ($want in $Desired) {
        $have = $Existing | Where-Object { [guid] $_.id -eq [guid] $want.id } | Select-Object -First 1
        $sameValue = $Existing | Where-Object { (Test-SameText $_.value $want.value) -and [guid] $_.id -ne [guid] $want.id } | Select-Object -First 1
        if ($sameValue) {
            $conflicts.Add("Role '$($want.value)' exists with another id. Moving it to the fixed id would drop its assignments: change it by hand (docs/24-setup.md, 'Troubleshooting').")
            continue
        }

        # -eq on purpose, as for the display name: it finds a value that differs from this one only by an invisible character.
        $lookAlike = $Existing | Where-Object { -not (Test-SameText $_.value $want.value -IgnoreCase) -and $_.value -eq $want.value -and [guid] $_.id -ne [guid] $want.id } | Select-Object -First 1
        if ($lookAlike) {
            $conflicts.Add("Role '$(Format-Text $lookAlike.value)' (id $(Format-Text ([string] $lookAlike.id))) looks like DevopsApp's role '$($want.value)' but differs by an invisible character. Adding '$($want.value)' beside it would leave two roles that look the same, and people assigned to the wrong one lose access: rename or delete that role in App roles, then run the script again.")
            continue
        }

        $roles.Add((ConvertTo-GraphRole $want $true))
        if (-not $have) {
            $changes.Add("Add role '$($want.value)'.")
            continue
        }

        $byHand = @(
            if (-not (Test-SameText $have.value $want.value)) { "value '$(Format-Text $have.value)'" }
            if (-not $have.isEnabled) { 'disabled' }
            if (-not (Test-SameText ((@(Get-List $have.allowedMemberTypes) | Sort-Object) -join ',') ((@($want.allowedMemberTypes) | Sort-Object) -join ','))) { "member types $(Format-Text (@(Get-List $have.allowedMemberTypes) -join ', '))" }
        )
        if ($byHand.Count -gt 0 -and -not $Apply) {
            $conflicts.Add("Role '$($want.value)' (id $($want.id)) differs in the registration, perhaps changed by hand: $($byHand -join '; '). Run with -ApplyRoleChanges to set it back.")
            continue
        }

        $differs = @(
            $byHand
            if (-not (Test-SameText $have.displayName $want.displayName)) { 'display name' }
            if (-not (Test-SameText $have.description $want.description)) { 'description' }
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

    foreach ($uri in $RedirectUris | Where-Object { -not (Test-TextIn $have $_) }) {
        $changes.Add("Add redirect URI $uri.")
    }

    foreach ($uri in $have | Where-Object { -not (Test-TextIn $RedirectUris $_) }) {
        $notes.Add("Redirect URI $(Format-Text $uri) is not in -RedirectBaseUrl; left as it is.")
    }

    $logoutToKeep = $Existing.logoutUrl
    if ([string]::IsNullOrEmpty($logoutToKeep)) {
        $changes.Add("Set the front-channel logout URL to $Logout.")
        $logoutToKeep = $Logout
    }
    elseif (-not (Test-SameText $logoutToKeep $Logout)) {
        $notes.Add("The front-channel logout URL is $(Format-Text $logoutToKeep), not $Logout; left as it is.")
    }

    $implicit = $Existing.implicitGrantSettings
    if ($implicit -and ($implicit.enableIdTokenIssuance -or $implicit.enableAccessTokenIssuance)) {
        $changes.Add('Turn off implicit grant tokens: the app signs in with the authorization code flow.')
    }

    $web = [ordered]@{
        redirectUris          = @($have + @($RedirectUris | Where-Object { -not (Test-TextIn $have $_) }))
        logoutUrl             = $logoutToKeep
        implicitGrantSettings = [ordered]@{ enableIdTokenIssuance = $false; enableAccessTokenIssuance = $false }
    }
    if ($Existing.PSObject.Properties['homePageUrl'] -and $Existing.homePageUrl) {
        $web.homePageUrl = $Existing.homePageUrl
    }

    return [pscustomobject]@{ Web = $web; Changes = $changes.ToArray(); Notes = $notes.ToArray() }
}

function Compare-ResourceAccess($Existing) {
    $changes = [System.Collections.Generic.List[string]]::new()
    $notes = [System.Collections.Generic.List[string]]::new()
    $resources = [System.Collections.Generic.List[object]]::new()
    $graphAccess = $null

    foreach ($resource in $Existing) {
        $access = @(Get-List $resource.resourceAccess | ForEach-Object { [ordered]@{ id = [string] $_.id; type = $_.type } })
        if ($null -eq $graphAccess -and [guid] $resource.resourceAppId -eq [guid] $graphAppId) {
            $graphAccess = [System.Collections.Generic.List[object]]::new()
            $access | ForEach-Object { $graphAccess.Add($_) }
            $resources.Add([ordered]@{ resourceAppId = $graphAppId; resourceAccess = $graphAccess })
            foreach ($other in $access | Where-Object { [guid] $_.id -notin @($signInScopes.Values | ForEach-Object { [guid] $_ }) }) {
                $notes.Add("Microsoft Graph permission $(Format-Text $other.id) ($(Format-Text $other.type)) is not one DevopsApp asks for; left as it is.")
            }
        }
        else {
            $resources.Add([ordered]@{ resourceAppId = [string] $resource.resourceAppId; resourceAccess = $access })
            $notes.Add("API permissions on $(Format-Text $resource.resourceAppId) are not DevopsApp's; left as they are.")
        }
    }

    if ($null -eq $graphAccess) {
        $graphAccess = [System.Collections.Generic.List[object]]::new()
        $resources.Add([ordered]@{ resourceAppId = $graphAppId; resourceAccess = $graphAccess })
    }

    foreach ($name in $signInScopes.Keys) {
        if (-not ($graphAccess | Where-Object { [guid] $_.id -eq [guid] $signInScopes[$name] -and (Test-SameText $_.type 'Scope') })) {
            $graphAccess.Add([ordered]@{ id = $signInScopes[$name]; type = 'Scope' })
            $changes.Add("Declare the Microsoft Graph delegated permission $name.")
        }
    }

    return [pscustomobject]@{ Resources = $resources.ToArray(); Changes = $changes.ToArray(); Notes = $notes.ToArray() }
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
        if (Test-InvisibleCharacter $base.OriginalString) {
            throw "-RedirectBaseUrl '$(Format-Text $base.OriginalString)' holds an invisible or control character."
        }

        if (-not $base.IsAbsoluteUri -or -not (Test-SameText $base.Scheme 'https') -or -not (Test-SameText $base.AbsolutePath '/') -or $base.Query -or $base.Fragment) {
            throw "-RedirectBaseUrl '$(Format-Text $base.OriginalString)' must be https://host[:port] with no path, query or fragment."
        }

        $base.GetLeftPart([UriPartial]::Authority)
    })
$localBases = @($RedirectBaseUrl | Where-Object { $_.IsLoopback })
if ($localBases.Count -gt 0 -and $localBases.Count -lt $RedirectBaseUrl.Count) {
    throw '-RedirectBaseUrl mixes localhost with a hosted URL. Development redirect URIs stay out of a hosted environment: run the script once per environment, each with its own -DisplayName.'
}
$seen = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::Ordinal)
$redirectUris = @($bases | ForEach-Object { "$_/signin-oidc"; "$_/signout-callback-oidc" } | Where-Object { $seen.Add($_) })
if ($LogoutUrl -and (Test-InvisibleCharacter $LogoutUrl.OriginalString)) {
    throw "-LogoutUrl '$(Format-Text $LogoutUrl.OriginalString)' holds an invisible or control character."
}
$logout = if ($LogoutUrl) { $LogoutUrl.AbsoluteUri } else { "$($bases[0])/signout-oidc" }

$signedInTenant = (& az account show --query tenantId --output tsv --only-show-errors)
if ($LASTEXITCODE -ne 0) {
    throw 'Azure CLI is not signed in. Run az login --tenant <tenant-id>.'
}
if ([guid] $signedInTenant -ne $TenantId) {
    throw 'Azure CLI is signed in to another tenant. Run az login --tenant <tenant-id> with the tenant given in -TenantId.'
}

$desiredRoles = @(Get-Content -LiteralPath (Join-Path $PSScriptRoot 'app-roles.json') -Raw | ConvertFrom-Json -Depth 5)

if ($ClientId -ne [guid]::Empty) {
    $apps = @(Get-List (Invoke-AzJson -Arguments @('ad', 'app', 'list', '--app-id', $ClientId.ToString(), '--query', "[].$appFields")))
}
else {
    # The CLI's display name filter also matches names that only start with it.
    $named = @(Get-List (Invoke-AzJson -Arguments @('ad', 'app', 'list', '--display-name', $DisplayName, '--query', "[].$appFields")))
    $apps = @($named | Where-Object { Test-SameText $_.displayName $DisplayName -IgnoreCase })
    # -eq on purpose: the invariant culture ignores invisible characters, so it finds a name the ordinal match refused.
    $lookAlike = $named | Where-Object { $_.displayName -eq $DisplayName } | Select-Object -First 1
    if ($apps.Count -eq 0 -and $lookAlike) {
        throw "A registration looks like '$DisplayName' but differs by an invisible character: '$(Format-Text $lookAlike.displayName)', client ID $(Format-Text $lookAlike.appId). Rename it in App registrations, or, if it is DevopsApp's registration for this environment, run again with -ClientId $(Format-Text $lookAlike.appId)."
    }
}
if ($ClientId -ne [guid]::Empty -and $apps.Count -eq 0) {
    throw "No app registration has client ID $ClientId in this tenant. Check -ClientId, or leave it out to find or create '$DisplayName' by name."
}
if ($apps.Count -gt 1) {
    throw "$($apps.Count) app registrations are named '$DisplayName'. Pick one with -ClientId."
}
$app = $apps | Select-Object -First 1
if ($app -and $ClientId -eq [guid]::Empty -and -not (Test-TextIn @(Get-List $app.tags) $tag)) {
    throw "'$(Format-Text $app.displayName)' has no $tag tag, so this script did not create it, and a name alone is not enough to change it. If it is DevopsApp's registration for this environment, run again with -ClientId $(Format-Text $app.appId); the script then adds the tag."
}

$notes = [System.Collections.Generic.List[string]]::new()
$wouldChange = $false
Write-Host "Tenant              $TenantId"

if (-not $app) {
    Write-Host "App registration    '$(Format-Text $DisplayName)' does not exist"
    Write-Section 'App registration' @("Create '$DisplayName' (this organization only, tagged $tag) with $($desiredRoles.Count) app roles, $($redirectUris.Count) redirect URIs and the Microsoft Graph delegated permissions openid and profile.")
    if (-not $PSCmdlet.ShouldProcess("app registration '$DisplayName'", 'Create')) {
        Write-Section 'Service principal' @('Create it, with assignment required: only people with an app role can sign in.')
        Write-Host ''
        Write-Host 'Would change: the app registration and its service principal. Nothing was changed.'
        return
    }

    $web = (Compare-Web ([pscustomobject]@{ redirectUris = @(); logoutUrl = $null; implicitGrantSettings = $null }) $redirectUris $logout).Web
    $app = Invoke-Graph -Method POST -Path 'applications' -Body ([ordered]@{
            displayName    = $DisplayName
            signInAudience = 'AzureADMyOrg'
            tags           = @($tag)
            appRoles               = (Compare-AppRoles @() $desiredRoles $true).Roles
            requiredResourceAccess = (Compare-ResourceAccess @()).Resources
            web                    = $web
        })
    Write-Host "Created app registration '$DisplayName'."
    $changed = $true
}
else {
    Write-Host "App registration    '$(Format-Text $app.displayName)', client ID $(Format-Text $app.appId)"
    if (-not (Test-SameText $app.signInAudience 'AzureADMyOrg' -IgnoreCase)) {
        $notes.Add("The registration accepts accounts from outside this tenant ($(Format-Text $app.signInAudience)); docs/22 explains what that allows. Left as it is.")
    }

    $otherKind = @(Get-List $app.web.redirectUris | Where-Object {
            $existing = $null
            [uri]::TryCreate($_, [UriKind]::Absolute, [ref] $existing) -and $existing.IsLoopback -ne ($localBases.Count -gt 0)
        })
    if ($otherKind.Count -gt 0) {
        $asked = if ($localBases.Count -gt 0) { 'localhost' } else { 'a hosted URL' }
        throw "'$(Format-Text $app.displayName)' already has redirect URIs of another environment ($(Format-Text ($otherKind -join ', '))), and -RedirectBaseUrl asks for $asked. Development and hosted redirect URIs never share a registration: give this registration's own URL in -RedirectBaseUrl, or use another -DisplayName."
    }

    $roleDiff = Compare-AppRoles @(Get-List $app.appRoles) $desiredRoles $ApplyRoleChanges.IsPresent
    $accessDiff = Compare-ResourceAccess @(Get-List $app.requiredResourceAccess)
    $webDiff = Compare-Web $app.web $redirectUris $logout
    $roleDiff.Notes + $accessDiff.Notes + $webDiff.Notes | ForEach-Object { $notes.Add($_) }

    if ($roleDiff.Conflicts.Count -gt 0) {
        $roleDiff.Conflicts | ForEach-Object { Write-Host "Conflict: $_" }
        throw 'Stopped before changing anything: resolve the conflicts above first.'
    }

    $tags = @(Get-List $app.tags)
    $tagChanges = @(if (-not (Test-TextIn $tags $tag)) { "Add the tag $tag." })
    Write-Section 'App registration' $tagChanges
    Write-Section 'App roles' $roleDiff.Changes
    Write-Section 'API permissions' $accessDiff.Changes
    Write-Section 'Redirect URIs' $webDiff.Changes
    $changed = $false

    if ($tagChanges.Count -gt 0 -and $PSCmdlet.ShouldProcess("app registration '$(Format-Text $app.displayName)'", "Add the tag $tag")) {
        Invoke-Graph -Method PATCH -Path "applications/$($app.id)" -Body ([ordered]@{ tags = @($tags + $tag) }) | Out-Null
        $changed = $true
    }

    if ($roleDiff.Changes.Count -gt 0 -and $PSCmdlet.ShouldProcess("app registration '$(Format-Text $app.displayName)'", 'Update app roles')) {
        Invoke-Graph -Method PATCH -Path "applications/$($app.id)" -Body ([ordered]@{ appRoles = $roleDiff.Roles }) | Out-Null
        $changed = $true
    }

    if ($accessDiff.Changes.Count -gt 0 -and $PSCmdlet.ShouldProcess("app registration '$(Format-Text $app.displayName)'", 'Declare the sign-in permissions')) {
        Invoke-Graph -Method PATCH -Path "applications/$($app.id)" -Body ([ordered]@{ requiredResourceAccess = $accessDiff.Resources }) | Out-Null
        $changed = $true
    }

    if ($webDiff.Changes.Count -gt 0 -and $PSCmdlet.ShouldProcess("app registration '$(Format-Text $app.displayName)'", 'Update redirect URIs')) {
        Invoke-Graph -Method PATCH -Path "applications/$($app.id)" -Body ([ordered]@{ web = $webDiff.Web }) | Out-Null
        $changed = $true
    }

    $wouldChange = $tagChanges.Count -gt 0 -or $roleDiff.Changes.Count -gt 0 -or $accessDiff.Changes.Count -gt 0 -or $webDiff.Changes.Count -gt 0
}

$principals = @(Get-List (Invoke-AzJson -Arguments @('ad', 'sp', 'list', '--filter', "appId eq '$($app.appId)'", '--query', '[].{id:id, tags:tags, appRoleAssignmentRequired:appRoleAssignmentRequired}')))
$principal = $principals | Select-Object -First 1
if ($principal) {
    $principalChanges = @(if (-not $principal.appRoleAssignmentRequired) { 'Require assignment: only people with an app role can sign in.' })
    Write-Section 'Service principal' $principalChanges
    if (-not (Test-TextIn @(Get-List $principal.tags) 'WindowsAzureActiveDirectoryIntegratedApp' -IgnoreCase)) {
        $notes.Add("Enterprise applications' default filter hides this service principal: clear the filters and search by name.")
    }

    if ($principalChanges.Count -gt 0) {
        $wouldChange = $true
        if ($PSCmdlet.ShouldProcess("service principal of '$(Format-Text $app.displayName)'", 'Require assignment')) {
            Invoke-Graph -Method PATCH -Path "servicePrincipals/$($principal.id)" -Body ([ordered]@{ appRoleAssignmentRequired = $true }) | Out-Null
            $changed = $true
        }
    }
}
else {
    Write-Section 'Service principal' @('Create it, with assignment required: only people with an app role can sign in.')
    $wouldChange = $true
    if ($PSCmdlet.ShouldProcess("app registration '$(Format-Text $app.displayName)'", 'Create service principal')) {
        # The tag the portal sets, so the default filter of Enterprise applications shows it. A new app takes a moment
        # to reach every Graph replica, so the first attempts can fail.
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
    Write-Host "  AzureAd:ClientId               $(Format-Text $app.appId)"
    Write-Host "  EntraCheck:ServicePrincipalId  $(Format-Text $principal.id)"
    Write-Host "  Azure:TenantId                 $TenantId"
}
