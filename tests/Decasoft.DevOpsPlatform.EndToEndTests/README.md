# End-to-end browser tests

Playwright for .NET drives headless Chromium through the platform's real sign-in and pages. The commands are in
`CLAUDE.md` ("Build and test"). They run locally and in the nightly pipeline (`azure-pipelines-nightly.yml`), never on
a PR: every class carries `[TestCategory("LocalOnly")]` and `[CIOptInCondition(EndToEnd.EnabledVariable)]` (skipped on
a CI agent unless the run sets `DEVOPSAPP_E2E_TESTS=1`, as only the nightly does), and each test is inconclusive
unless `DEVOPSAPP_E2E_TESTS=1`. One test is not local-only and runs on every PR: `CIOptInConditionGuardTests` fails if
a local-only class lacks that attribute or also keeps `[CICondition]`.

## What runs

Each test starts two servers on Kestrel over loopback https and opens its own browser context:

- `tools/LocalOidc` (`LocalOidcServer`), in Development, on `https://127.0.0.1:<free port>`;
- the web host (`PlatformHost`), in Development, on `https://localhost:<free port>`, with the settings
  `tools/LocalOidc/README.md` gives for signing in against the provider. Its own sign-in code runs unchanged,
  including `OpenIdConnectOptionsValidator`, `SignInHosts` and `EntraSignInOptionsValidator` (all three accept
  `127.0.0.1` in Development).

The browser goes through the whole path: the host's challenge, the provider's user picker, the code by
`form_post` to `/signin-oidc`, MSAL's code redemption at the provider's `/token`, the session cookie, and on
sign-out the provider's logout and `/signed-out`. `127.0.0.1` and `localhost` are different sites, so the
`form_post` back to the host is a cross-site POST, as it is from Entra: the correlation and nonce cookies must
survive SameSite rules. A host that forced `SameSite=Lax` on every cookie fails every sign-in test (proven in
DOP-36 round 1).

`WebApplicationFactory.UseKestrel()` (ASP.NET Core 10) works for both apps. With Kestrel the factory has no
in-memory `TestServer`, so the backchannel (discovery, keys, the issuer check and MSAL's `/token` call) cannot
stay in memory: it is real loopback https, checked against the ASP.NET Core development certificate. The three
backchannel clients refuse any host but the provider, as in `WebTests.LocalOidcFactory`.

Data is in memory: `InMemoryInventory` seeded with ten resources (one per resource-type chip, plus a name long enough to be cut short in the grid) and `InMemoryUserRepository`, both linked from
WebTests. The inventory scan job is removed, except in `EnvironmentScanTests`, which keeps it so "Scan now" runs a real scan over an in-memory store. Time comes from a `FakeTimeProvider` that starts at the real time,
because the browser checks the expiry of the cookies with its own clock.

Nothing leaves the machine, and each test checks it:

- the Azure ports (`IInventoryReader`, `IChangeFeed`, `IPreviewService`) are `RefusedAzure`, which records and
  fails every call; in `EnvironmentScanTests` only, `IInventoryReader` is `FakeGroupsInventoryReader`, which answers from a
  fixed list in memory;
- the Entra ID people search of Add member (`IEntraPeopleSearch`) is `DirectoryPeople`, which answers from a fixed
  list of three people (ten more when a test crowds it), or fails as Graph does when a test sets it unavailable;
- the subscriptions and resource groups of Add and Edit environment (`IAzureScopeDirectory`) are `ReadableScopes`,
  which answers from a fixed list of two subscriptions and four groups, or fails when a test sets it unavailable (a test
  can also have it say the lists are cut short, repeat a group, add ten more groups, or hold its answer until the test
  releases it);
- `Azure:Credential` is pinned to `None` (no credential can be built) and `OTEL_EXPORTER_OTLP_ENDPOINT` to empty,
  whatever the machine's environment says; each test fails at start if either is not in effect;
- the database connection string points at `127.0.0.1` port 1, so a stray database call is refused locally;
- after every test, any refused backchannel call or Azure port call fails the test;
- every sign-in fails unless MSAL's one `/token` call went through the provider-only handler, so the check above
  cannot pass only because the handler was never wired.

## One-time setup per machine

- Trust the development certificate: `dotnet dev-certs https --trust` (also needed by `tools/LocalOidc`). The
  certificate Kestrel picks must list `127.0.0.1` among its names, as the newest one on the machine where these
  tests were written does (two older ones there list only DNS names); with such an older one the browser refuses
  the provider. `dotnet dev-certs https --check --trust` lists them.
- Install Chromium for the Playwright version in `Directory.Packages.props`, after a build (command in
  `CLAUDE.md`). It goes to `%LOCALAPPDATA%\ms-playwright` (`~/.cache/ms-playwright` on Linux), for the current
  user only.

## Checks

| Check | Pass when | Proven able to fail by |
| --- | --- | --- |
| Layout (`LayoutTests`) | No horizontal page scroll; key elements present, visible, inside the page width and not overlapping; user name and Sign out (with the profile menu open on interactive screens) inside the first screen and not covered; the Inventory title and its badge on one line with the same middle and the icon centred in the badge; the filter buttons as tall as the inputs and ending on their bottom line (on the phone, below the inputs) | `TheLayoutCheckFindsAHiddenSignOutAndACoveredUserName`, `TheTitleLineCheckFindsABadgeOffTheTitlesMiddle`, `TheFilterCheckFindsInputsLiftedAboveTheButtons` |
| Shell (`ShellTests`) | Under 640 px the nav is a drawer behind the menu button, which says whether the drawer is open and which drawer it controls, and the inventory is a card list whose name differs from its region's; at 1280 px the nav and the grid show; Home in the nav navigates at both widths, and so does Home in the Inventory breadcrumb; the plain shell names no environment; a failed load is an `alert`; the "needs attention" badge is a warning badge whose icon alone takes `--attnIcon`; in Dark and Dark DS that badge paints the mockup's warning colours through the theme's tokens, and the environment badge keeps the mockup's yellow, distinct from it; clicking the Name, Resource group and Last seen headers asks the server for that sort, and the Type and Location headers are not buttons; the Type filter lists the seeded types by friendly name in category order, sends the raw type of the option picked, and sends no type for All types; a very long name ends in an ellipsis in the grid (full name in its title) and wraps in full on the phone card | (the screens differ by width; the icon colour and the badge colours are compared per theme) |
| Hidden types (`HiddenTypesTests`) | A seeded alert rule and smart detector rule stay out of the list and its item count until Show hidden types is ticked, at both widths, and leave again when it is cleared; the Type filter shows friendly names under category headings, with the Monitoring heading for the hidden types only while they are shown; clearing the box drops a hidden type the filter was set to; the choice survives navigating to Projects and back, and a reload starts with it cleared | (the screens differ by width) |
| Theme (`ThemeTests`) | Dark DS chosen in the profile menu holds from the first frame after a reload; a Dark user keeps the dark tokens on a light operating system and when it switches to light; a choice made in one tab reaches another tab and its open menu | `TheTokenCheckSeesTheLightTokensWhenTheLibraryIsLeftToFollowTheOperatingSystem` |
| Accessibility (`AccessibilityTests`) | axe-core reports no violation and nothing undecided ("incomplete", such as contrast over a gradient or image) for the `wcag2a`, `wcag2aa`, `wcag21a` and `wcag21aa` rules, over the whole page: the viewport grows to fit the content for the run, since axe skips the contrast of text scrolled out of the shell's content area; while a modal dialog is open, the page behind it is made transparent for the run (axe doesn't model the top layer and would judge the dialog's text against that page), and restored after; no rule is disabled. Automated rules cover part of WCAG 2.1 AA, not all of it. | `TheAccessibilityCheckFindsAFieldWithoutALabel`, `TheAccessibilityCheckFailsOnAContrastAxeCannotDecide`, `TheAccessibilityCheckStillJudgesWhatIsInsideAnOpenDialog`, `ThePageBehindAnOpenDialogIsVisibleAgainAfterTheAccessibilityCheck` |
| Visual (`VisualTests`) | The full-page screenshot matches the approved image for the screen, width and operating system | `TheVisualCheckFindsAMovedButton` |

axe also runs on shell states: profile menu open (both widths), drawer open (390 px) and Dark DS (both widths).

Screens: inventory as Admin and as Viewer, access denied, signed out; each at 1280 and 390 CSS pixels wide
(viewport only: no mobile emulation, device scale factor 1).

## Approved images

`Baselines/<os>/<screen>-<width>.png`, one folder per operating system because system fonts differ. Only
`windows` exists so far; on another system every visual test fails until its images are approved there. The
nightly pipeline runs on Linux (Ubuntu 24.04), so it fails its visual tests until `Baselines/linux` exists: an
approval run copies into the folder of the system it runs on, so Linux images come from the nightly's
`e2e-results-attempt-<n>` artifact instead. Check its `screens/*.png`, copy the eight `<screen>-<width>.png` files (not
the `.diff.png` ones) into `Baselines/linux/`, and commit them for review. Until then the nightly runs `VisualTests` in a
step of its own with `continueOnError: true`, so the job ends partially succeeded and still caches Chromium; in the same
change that adds `Baselines/linux`, delete that `continueOnError` line from `azure-pipelines-nightly.yml`.

- A pixel counts as changed when a colour channel moves by more than 32 of 255. A screen passes with at most
  0.01 % of its pixels changed. Three repeated runs on one machine changed 0 pixels; moving the profile menu button
  (`TestIds.ProfileMenu`) 48 px left on the inventory at 1280 px changed 0.034 % (351 pixels).
- A missing image fails the test and names the candidate screenshot.
- To approve, look at the screenshots of a run, then run the visual tests with `DEVOPSAPP_E2E_APPROVE_FROM` set to
  the absolute path of that run's `screens` folder (command in `CLAUDE.md`). That run copies those exact files over
  the approved images and takes no new screenshot; each visual test then fails on purpose, so the run exits non-zero and a variable left
  set can't pass for a green run. The copied images are part of the change and reviewed with it.
- The comparison is our own (`Png.cs`, `ScreenChecks.VisualProblemsAsync`): an 8-bit PNG reader and writer on
  `System.IO.Compression`, so no imaging package or native library is needed on any system.

## Results

Each run writes to `bin/<configuration>/net10.0/e2e-results/<UTC start time>/`, a folder of our own: MSTest deletes
its `TestRunResultsDirectory` after a green run. The nightly pipeline publishes that folder as the artifact
`e2e-results-attempt-<n>`, green or red.

- `screens/`: every visual test's screenshot, and a `<screen>-<width>.diff.png` with changed pixels in red when a
  pixel comparison fails (a size mismatch writes no diff: the message gives both sizes).
- `<test>/`: for a failing test, a full-page screenshot of each tab and a Playwright trace (`trace.zip`, open with
  `playwright.ps1 show-trace`).

The runner lists these files at the end of the run. The folders are not cleaned up; delete old ones by hand.
