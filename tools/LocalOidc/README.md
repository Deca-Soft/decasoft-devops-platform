# tools/LocalOidc

A local OpenID Connect provider for development. It lets you sign in to the web app as one of seven fixed
test users, through the app's real sign-in code (Microsoft.Identity.Web, the OpenID Connect handler, MSAL's
code redemption, the session cookie and the platform's user registration), without a Microsoft account.

It signs anyone in as anyone, so it is fenced in on both sides:

- the provider refuses to start outside the `Development` environment;
- the web host takes `AzureAd:Authority` only in `Development`; everywhere else it requires `Instance` =
  `https://login.microsoftonline.com/` and a tenant GUID (`EntraSignInOptionsValidator`);
- at start, the web host also checks the OpenID Connect handler's final options, whatever set them: the
  authority on `login.microsoftonline.com` (or, in Development, `https://localhost` or `https://127.0.0.1`),
  metadata only from that authority's own discovery document, over https, any `Configuration` endpoint on an
  allowed host, signed tokens, issuer, audience, lifetime, nonce and state checks
  on, and the auth code flow (`OpenIdConnectOptionsValidator`);
- no production project references this one (architecture test), and it is never published (`IsPublishable`).

## Test users

| Pick | Name | `oid` | App roles |
| --- | --- | --- | --- |
| `admin` | Local Admin | `10000000-0000-0000-0000-000000000001` | Admin |
| `approver` | Local Approver | `10000000-0000-0000-0000-000000000002` | Approver |
| `requester` | Local Requester | `10000000-0000-0000-0000-000000000003` | Requester |
| `viewer` | Local Viewer | `10000000-0000-0000-0000-000000000004` | Viewer |
| `roleless` | Local Roleless | `10000000-0000-0000-0000-000000000005` | none (gets access denied) |
| `backup` | Local Backup Approver | `10000000-0000-0000-0000-000000000006` | BackupApprover |
| `sebs` | Local All Roles | `10000000-0000-0000-0000-000000000007` | Requester, Approver, BackupApprover, Viewer, Admin |

`sebs` is for looking around the local app with one sign-in. It exists only here: Entra ID has no such user,
and no data is seeded for it. Its roles together see the whole inventory, every project, and any request and
its previews by the request's link. Still, by design:

- it never approves or rejects its own request, and its approvals queue leaves its own requests out
  (invariant 12 is per person, not per role); for a production request it approved first, the second approval
  must come from someone else;
- My requests lists only the requests it made, and Recent activity and the bell only notifications addressed to
  it, which start with its first sign-in;
- it never previews, edits or submits someone else's request;
- other people's drafts are not private: no list shows them, but each opens by its link.

Every token carries `tid` = `LocalOidc:TenantId` and `aud` = `LocalOidc:ClientId` (set in
`Properties/launchSettings.json` to the tenant and client IDs of `appsettings.Development.json`). The `oid`s
are fixed, so each user keeps one row in the platform's `Users` table across sign-ins. The role values
match `src/Decasoft.DevOpsPlatform.Application/Security/AppRoles.cs`.

## Step-up verification

Approve sends you here again (DOP-43, docs/12 "Sign-in and step-up verification"): the picker shows every time,
so pick the same user. Each token carries `auth_time`, the moment you picked, and `amr` = `["pwd", "mfa"]`, as
Entra ID reports a sign-in with a second factor. Tick **Sign in without a second factor** above the buttons to get
`["pwd"]` instead: the approval is then refused as having no second factor. Picking another user changes nothing
and sends you back with "the verification didn't finish". The provider ignores `prompt` and `max_age`. Set
`LocalOidc:OmitAuthTime` to `true` to leave `auth_time` out of every ID token, as Entra ID does until the registration
asks for the optional claim: a verification then fails the same way.

The tests give the provider the web host's fake clock for `auth_time` (the keyed `TimeProvider` service
`authentication`), so a verification is as fresh to the host as at the pick.

## Start both apps

Once per machine, trust the ASP.NET Core development certificate (both apps use it for https):

```powershell
dotnet dev-certs https --trust
```

Terminal 1, the provider on `https://localhost:7190`:

```powershell
dotnet run --project tools/LocalOidc --launch-profile https
```

Terminal 2, the web app on `https://localhost:7082`, pointed at the provider by command-line settings (they
last for this run only; the next plain `dotnet run` signs in with Microsoft again):

```powershell
dotnet run --project hosts/Decasoft.DevOpsPlatform.Hosts.Web --launch-profile https -- `
  --AzureAd:Instance= --AzureAd:TenantId= `
  --AzureAd:Authority=https://localhost:7190/11111111-2222-3333-4444-555555555555/v2.0 `
  --AzureAd:ClientCredentials:0:SourceType=ClientSecret `
  --AzureAd:ClientCredentials:0:ClientSecret=local-oidc `
  "--ConnectionStrings:platformdb=Server=.\LOCALHOST;Database=DecasoftDevOpsPlatformDb;Trusted_Connection=True;TrustServerCertificate=True;Encrypt=True"
```

Open `https://localhost:7082/inventory`: the app sends you to the provider's page, you pick a user, and you
come back signed in. To switch user, sign out in the app and sign in again.

- `--AzureAd:Instance=` and `--AzureAd:TenantId=` empty the values `appsettings.Development.json` sets; see
  the next section. Environment variables cannot do this on Windows: an empty one is deleted.
- To run the web app on other ports, add `--urls=https://localhost:<port>` after the `--`; the provider
  accepts any `redirect_uri` on `localhost` or `127.0.0.1`.
- Add `--Inventory:ScanOnStart=false` if the machine's configuration lists resource groups and the run
  should not scan Azure.
- `local-oidc` is not a secret: the provider accepts any client secret or client assertion. The web app
  needs a client credential only because Microsoft.Identity.Web redeems the code with one (the auth code
  flow).

## Why `Authority`, and why alone

In Development the web host takes either `Instance` and `TenantId` (the committed settings, Microsoft only) or
`Authority` alone, and refuses both together (`EntraSignInOptionsValidator`). Read from
Microsoft.Identity.Web 4.18:

- With `Instance` and `TenantId`, MSAL is built with `WithAuthority(instance + tenant)` and first asks
  Microsoft's instance discovery (`login.microsoftonline.com/common/discovery/instance`) about the host;
  for `localhost` it answers `invalid_instance` (AADSTS50049), logged as an error, before MSAL falls back.
- With `Authority` alone, the OpenID Connect handler reads the provider's discovery document and keys from
  it, and MSAL uses `WithOidcAuthority(authority)`, which takes the token endpoint from the same document.
  Nothing goes to Microsoft.
- With both, Microsoft.Identity.Web logs that `Authority` is ignored, yet the OpenID Connect handler still
  uses it while MSAL uses `Instance` and `TenantId`: the sign-in and the code redemption could go to two
  different places.

`Authority` must be exactly `https://<host>/<tenant GUID>/v2.0` (one trailing slash allowed), on
`localhost` or `127.0.0.1` (or `login.microsoftonline.com`), and only in Development: outside it, only
`Instance` and `TenantId` have been proven against Entra ID. Microsoft.Identity.Web still logs one warning
at the first sign-in ("Authority ... is being ignored because Instance ... is already configured"): it fills
`Instance` from `Authority` itself, and the warning has no effect.

The issuer check stays Microsoft.Identity.Web's own (`AadIssuerValidator`): it reads the issuer from the
provider's v2 metadata and requires the token's `tid` in it.

## Endpoints

All under `https://localhost:7190/<tenant>/`, the same paths Entra ID uses:

| Path | Does |
| --- | --- |
| `v2.0/.well-known/openid-configuration` | Discovery; the issuer is `https://localhost:7190/<tenant>/v2.0` |
| `discovery/v2.0/keys` | The RSA signing key, generated in memory at start (a restart makes a new one) |
| `oauth2/v2.0/authorize` | GET: the user picker. POST: issues a one-time code (5 minutes) and returns it by `form_post` or query |
| `oauth2/v2.0/token` | Redeems the code (checks `client_id`, `redirect_uri` and the PKCE verifier) for an id_token shaped like Entra's v2 token |
| `oauth2/v2.0/logout` | Returns to `post_logout_redirect_uri` on localhost |

Not supported: refresh tokens, other grants, consent, other tenants or clients.

## Tests

`tests/Decasoft.DevOpsPlatform.WebTests/LocalOidcSignInTests.cs` runs this provider in memory and drives the
web host through the whole sign-in for each test user. Only the network is replaced: the three clients that
call the authority (metadata and keys, the issuer check, MSAL) are routed to the in-memory provider, and any
call to another host fails the test.
