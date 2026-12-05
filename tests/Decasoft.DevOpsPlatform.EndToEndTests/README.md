# End-to-end browser tests

Playwright for .NET drives headless Chromium through the platform's real sign-in and pages. The commands are in
`CLAUDE.md` ("Build and test"). The tests are local only: every class carries `[TestCategory("LocalOnly")]` and
`[CICondition(ConditionMode.Exclude)]`, and each test is inconclusive unless `DEVOPSAPP_E2E_TESTS=1`.

## What runs

Each test starts two servers on Kestrel over loopback https and opens its own browser context:

- `tools/LocalOidc` (`LocalOidcServer`), in Development, on a free port;
- the web host (`PlatformHost`), in Development, with the settings `tools/LocalOidc/README.md` gives for signing
  in against the provider. Its own sign-in code runs unchanged, including `OpenIdConnectOptionsValidator`,
  `SignInHosts` and `EntraSignInOptionsValidator`.

The browser goes through the whole path: the host's challenge, the provider's user picker, the code by
`form_post` to `/signin-oidc`, MSAL's code redemption at the provider's `/token`, the session cookie, and on
sign-out the provider's logout and `/signed-out`.

`WebApplicationFactory.UseKestrel()` (ASP.NET Core 10) works for both apps. With Kestrel the factory has no
in-memory `TestServer`, so the backchannel (discovery, keys, the issuer check and MSAL's `/token` call) cannot
stay in memory: it is real loopback https, checked against the ASP.NET Core development certificate. The three
backchannel clients refuse any host but the provider, as in `WebTests.LocalOidcFactory`.

Data is in memory: `InMemoryInventory` seeded with five resources and `InMemoryUserRepository`, both linked from
WebTests. The inventory scan job is removed. Time comes from a `FakeTimeProvider` that starts at the real time,
because the browser checks the expiry of the cookies with its own clock. Nothing reaches SQL, Azure or Claude.

## One-time setup per machine

- Trust the development certificate: `dotnet dev-certs https --trust` (also needed by `tools/LocalOidc`).
- Install Chromium for the Playwright version in `Directory.Packages.props`, after a build (command in
  `CLAUDE.md`). It goes to `%LOCALAPPDATA%\ms-playwright` (`~/.cache/ms-playwright` on Linux), for the current
  user only.

## Checks

| Check | Pass when | Proven able to fail by |
| --- | --- | --- |
| Layout (`LayoutTests`) | No horizontal page scroll; key elements present, visible, inside the page width and not overlapping; user name and Sign out inside the first screen and not covered | `TheLayoutCheckFindsAHiddenSignOutAndACoveredUserName` |
| Accessibility (`AccessibilityTests`) | axe-core finds no violation of the `wcag2a`, `wcag2aa`, `wcag21a` and `wcag21aa` rules; no rule is disabled | `TheAccessibilityCheckFindsAFieldWithoutALabel` |
| Visual (`VisualTests`) | The full-page screenshot matches the approved image for the screen, width and operating system | `TheVisualCheckFindsAMovedButton` |

Screens: inventory as Admin and as Viewer, access denied, signed out; each at 1280 and 390 CSS pixels wide
(viewport only: no mobile emulation, device scale factor 1).

## Approved images

`Baselines/<os>/<screen>-<width>.png`, one folder per operating system because system fonts differ. Only
`windows` exists so far; on another system every visual test fails until its images are approved there.

- A pixel counts as changed when a colour channel moves by more than 32 of 255. A screen passes with at most
  0.01 % of its pixels changed. Three repeated runs on one machine changed 0 pixels; moving the Sign out button by
  48 px changed 0.033 %.
- A missing image fails the test and leaves the candidate in the test's results folder.
- Images change only when someone runs the visual tests with `DEVOPSAPP_E2E_UPDATE_BASELINES=1`, after looking at
  the candidates. The new images are then part of the change and reviewed with it.
- The comparison is our own (`Png.cs`, `ScreenChecks.VisualProblemsAsync`): an 8-bit PNG reader and writer on
  `System.IO.Compression`, so no imaging package or native library is needed on any system.

## Results

Every visual test writes its screenshot, and a `.diff.png` with changed pixels in red when it fails, to
`e2e/<test>` under the run's results folder (`TestContext.TestRunResultsDirectory`, by default under
`bin/Debug/net10.0/TestResults/`). A failing test also leaves a full-page screenshot of each tab and a Playwright
trace (`trace.zip`, open with `playwright.ps1 show-trace`). The runner lists these files at the end of the run.
