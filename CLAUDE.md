# TokenWidget

A Windows 11 port of [TokenEater](https://github.com/AThevon/TokenEater) (macOS) in WinUI 3:
Claude usage limits (5-hour session, weekly, per-model weekly, extra credits, pacing) in a window,
the tray, and a Widgets board widget. Local SQLite database of fetched answers, no server.

## How it gets the numbers

- Reads the Claude Code sign-in from `%USERPROFILE%\.claude\.credentials.json` (or `CLAUDE_CONFIG_DIR`). Read only: never refresh, write, or log the token.
- One call: `GET https://api.anthropic.com/api/oauth/usage` with `Authorization: Bearer`, `anthropic-beta: oauth-2025-04-20`, `User-Agent: claude-code/<version>`. 401/403 = sign-in expired (open Claude Code); 429 = back off (`RateLimitBackoff`, 30 min to 6 h).
- `UsagePoller` is the only caller (default every 5 min). The window, the tray, and the widget all read its state.
- The endpoint is undocumented and allows only a few requests per sign-in token, a budget shared with Claude Code and any other tool on that sign-in. Anthropic's rate-limit docs (Messages API) still set the rules: honor `retry-after` (seconds; the endpoint often sends 0 or nothing, then `RateLimitBackoff`'s ladder applies), never retry early, back off on 5xx/529. The pause is saved in the store (`state` table, `RateLimitHold`), so a restart never asks before it ends nor resets the ladder, and a launch with an answer younger than the interval asks nothing. Refresh asks at most every 2 minutes (`MinimumGap`), a token Claude Code marks expired is never sent, and each 429 logs its raw headers (`USAGE 429`). Never refresh the token to get a new budget (it logs Claude Code out).
- The API always comes first. Claude Code keeps its own copy of the same answer in `.claude.json` (home folder, or `CLAUDE_CONFIG_DIR`; `cachedUsageUtilization`: `fetchedAtMs`, `accountUuid`, `utilization`), and `ClaudeCodeUsageCache` reads it only as a fallback: when a request fails (429, network, server error, expired sign-in), and every minute after that until the retry, read only, only for the signed-in account (`oauthAccount.accountUuid`), keeping only the usage part. The copy is shown only when it is ahead of the numbers on screen (`UsagePoller.IsAhead`: newer, with a higher session or weekly number, or a later reset for a new window); the same numbers change nothing. The error and the retry time stay as they are (the Usage page says the numbers are Claude Code's, `UsageState.FromClaudeCode`), copies never go into the store, and the API is asked again at the retry time either way. Test runs never read the real file.
- Decoding follows TokenEater's rules (`UsageParser`): a flat key with a utilization wins whole; otherwise `limits[]` fills in; null is unknown, not 0 %. Keep the tests in `UsageParserTests` passing when the API shape changes.
- Test runs (`APP_STORE` in `%TEMP%`) are offline: no API calls, no tray icon, no widget server.

## Accounts

- An account is a Claude Code config folder (`Core/Usage/ClaudeAccount`): the default one (id `""`, `CLAUDE_CONFIG_DIR` or `%USERPROFILE%\.claude`), then the ones in `Prefs.Accounts`, then any other `.claude*` folder in the home folder holding a `.credentials.json`, found at launch (`AppModel.LoadAccounts`, never in test runs). Settings > Accounts adds a folder (folder picker), renames, and removes one (`Prefs.RemovedAccountFolders` keeps it from coming back). Names come from the folder (`.claude_work` is "Work"), never from the email or organization in `.claude.json`.
- Each account has its own poller (`AppModel.Accounts`, `AccountUsage`), token, request budget, credentials watcher, and Claude Code copy: `.claude.json` inside a custom folder, next to it for the home folder's `.claude` (`ClaudeAccounts.UsageCopyPathIn`). The store keeps answers and the 429 pause per account (`samples.account`; `hold_until:<id>`), and the default account keeps the old rows and keys, so one account's pause never holds another.
- `AppModel.State`, `Poller` and `Summary` are the selected account's (`AppModel.Selected`, `Prefs.SelectedAccount`): the window, the tray, the taskbar label, Clawd, and the widget all show one account. With two or more, the Usage page has a `SelectorBar` ("Work · 72%", the fullest limit), the tray menu lists every account with its numbers (the shown one checked, a click shows another), and the widget and tray tips name it. With one, nothing changes.
- Activity and Clawd's `ClaudeWatch` read every account's `projects` folder together (`ActivityService.Folders`). The approval hook goes into every account's `settings.json` (`AppPaths.ClaudeSettings`); once on, launch and Add account put it in new ones too.
- `APP_SEED=accounts` seeds a second account (Work, Max with model limits) next to the test store; `tools/snap.ps1 -Seed accounts` snapshots the picker and Settings > Accounts (`settings-accounts-open-*.png`).

## Activity (Claude Code's session logs)

- The Activity page reads Claude Code's local session logs, `<config folder>\projects\**\*.jsonl` (subagent logs too), read only and shared. It keeps time, session, folder (`cwd`), model and token counts per answer, never text, and sends nothing (`Core/Activity/TranscriptReader`).
- Claude Code writes each answer two or three times: the key is message id + request id, so it counts once. Advisor calls ride in `usage.iterations` (`advisor_message`) and count as their own answers. A cache write without its 5m/1h split is the 1-hour cache.
- `TranscriptScanner` reads each log from where it stopped (`transcript_files` in the store) to its last complete line; answers go to `token_events`, kept 372 days for the year chart (Claude Code deletes logs after 30 days by default, `cleanupPeriodDays`). The first scan of ~800 MB takes ~2.5 s, later ones milliseconds. `ActivityService` scans every 2 minutes off the UI thread and sets `AppModel.Activity`.
- Costs are the API's list prices in `ModelPrices` (5-minute cache writes 1.25x input, 1-hour 2x, Haiku 5.5's long-prompt tier). They match Claude Code's own `cost-state` totals within 0.5 % for Opus and Sonnet. Haiku comes out lower because Claude Code makes background Haiku calls (titles, summaries of fetched pages) that it never writes to the logs as answers: `cost-state` has 1.8M Haiku input tokens where the answers have a few hundred. An unknown model gets no price, never a guess; add new models there.
- Tips and "Your week" are rules over the numbers (`ActivityReport`), not AI text: the app makes no model calls.
- Test runs never read the real logs: `APP_SEED` writes sample logs next to the test store (`<store>.projects`), and `APP_CLAUDE_PROJECTS=<dir>` points a run at another folder.

## Widgets board

- The board only lists providers with package identity. `Package/AppxManifest.xml` is a sparse package pointing at the installed exe; `tools/register-widget.ps1` stages and registers it (needs Developer Mode). `-Unregister` removes it.
- `Widgets/UsageWidgetProvider.cs` is the COM class (CLSID in the manifest and in `ClassId` must match); `WidgetServer` registers it at launch when the process has identity. The board starts `TokenWidget.exe -RegisterProcessAsComServer` when the app is not running: that start stays in the tray.
- COM ignores the class registered by a copy it did not start (activation fails with `0x80080005`, "Error adding your widget"). So when the board starts a copy while one runs, `Program.Main` hands over: the running copy quits and the board's copy takes its place. Keep that handover in the single-instance code.
- Test the COM path without the board: `tools/check-widget-com.ps1` (after `build.ps1` and `register-widget.ps1`) runs a process in the package context with `Invoke-CommandInDesktopPackage`, where `CoCreateInstance` of the CLSID with the `IWidgetProvider` IID must return 0. From outside the package only `IUnknown` works. Run it after touching `WidgetServer`.
- Cards are built whole in `WidgetCards.cs` (Adaptive Cards 1.5, no `${}` binding); bars are PNG data URIs from `BarImage.cs`.
- `build.ps1` keeps `%LOCALAPPDATA%\Programs\TokenWidget\Package` (robocopy /XD), so a rebuild keeps the widget registered. Re-run `register-widget.ps1` after changing the package manifest.

## Taskbar

- The tray icon draws the session number over a bar (`UI/TaskbarArt.TrayGlyph`); an optional second icon (uID 2) shows the week. Windows 11 hides new tray icons until the user turns them on in Taskbar settings; never promote them from code.
- `UI/TaskbarLabel` is the label on the taskbar: a layered popup owned by `Shell_TrayWnd`, left of `TrayNotifyWnd` (or above it on a vertical taskbar). Windows 11 has no deskbands, so this is the only way. It runs on its own thread because a cross-process owner joins input queues: keep it free of UI-thread work. It hides for full-screen apps, an auto-hidden taskbar, and when it would cover the app buttons.
- Drawing is GDI+ through the flat API (`UI/PixelCanvas`), no System.Drawing. Colors come from `TaskbarPalette`: the taskbar's theme (`SystemUsesLightTheme`), not the app's, with the usage colors from `UsageColors` shaded for that surface (the "Windows" preset is Windows' caution and critical colors).
- The label has styles (Rings, the default; Minimal, Compact, Capsule, Classic) and options (what to show, names, text size, background), from `LabelLook` in `UI/TaskbarArt.cs`, set in Settings > Taskbar with a live preview drawn by the same code. Each style is a list of blocks laid out side by side or stacked; on a side taskbar long names shrink first, then the whole label shrinks to fit. The self-test checks every style and size fits at 100 % and 150 %.
- Clawd (Settings > Taskbar > Clawd, `LabelMascot`) is Claude Code's mascot before the numbers. His mood is `MascotRules.Mood` in Core (confused, sleeping, approval, working, your turn, panic, sweating, calm, in that order; working and your turn have a sweating and a panic variant for a limit at warning or critical, so the usage never hides what Claude Code does), fed by `App.MoodOf`. Each mood is a 4-second loop in `Assets/Mascot` (sprite sheets + `mascot.json`), made from Higgsfield clips by `art/mascot/extract.py` (see `art/mascot/README.md`); every loop starts on the same pose, and `MascotPlayer` only switches moods there. `TaskbarLabel` plays him on a second timer that lays the frame over the cached label; between loops it rests on that shared pose (never mid-motion, which looks stuck), it stops while hidden, and it holds each mood's telling frame (`still` in `mascot.json`) when Windows' animation effects are off. `taskbar-mascot-*.png` shows every mood.
- What Claude Code is doing for Clawd (working, your turn, needs approval) comes from `ClaudeWatch`: every 2 seconds `Core/Activity/SessionWatch` reads the end of the session logs written lately (only when they changed) for the last line that tells the turn (`SessionLog`: an answer's `stop_reason`, a prompt or tool result, `[Request interrupted…`). Across sessions, needs approval wins, then working, then your turn, which lasts 5 minutes after the turn ends (then calm). The logs can't tell a permission prompt from a long tool run (nothing is written until the result), so "needs approval" needs the opt-in hook in Settings > Taskbar: `ApprovalHook` adds an async `PermissionRequest` hook to Claude Code's `settings.json` that runs `powershell.exe` directly (exec form: `command` + `args`, no shell) and writes an empty `<session id>.asking` file into `%LOCALAPPDATA%\TokenWidget\Asking`; it counts while nothing newer was written to that session's logs. Only the hook's own entry changes, the old file is kept as `settings.json.tokenwidget-backup`, and uninstalling takes the hook out. Test runs change `<store>.claude-settings.json`, never the real file.
- Snapshot mode writes `taskbar-light.png` and `taskbar-dark.png` (icons at every scale, the label horizontal and vertical) and `taskbar-styles-light.png` / `-dark.png` (every style and option). Look at them after changing either.

## Releases and updates

- People install with Velopack's `Setup.exe` from GitHub Releases; installed copies update from there (`AppUpdates.cs`: check a minute after start and every 6 h, download in the background, "Restart to update" in Settings and the tray). `VelopackApp.Build().Run()` is the first line of `Program.Main`, before the single-instance check: its install and uninstall hooks must never be redirected to a running copy.
- Release: `git tag v1.2.3; git push origin v1.2.3` runs `.github/workflows/release.yml` (unit tests, `tools/release.ps1 -Upload`). Locally `tools/release.ps1 -Version 1.2.3` packs into `%LOCALAPPDATA%\Dev\TokenWidget\release\packages`. Run `tools/selftest.ps1` before tagging: CI skips the self-test because it opens a window.
- The pack id is `TokenWidget.App`, never `TokenWidget`: Velopack installs to and on uninstall deletes `%LOCALAPPDATA%\<pack id>`, and `%LOCALAPPDATA%\TokenWidget` holds the user's data. Never change the pack id after a release.
- Releases are NativeAOT (`release.ps1` publishes with `-Aot`): Setup.exe is about 39 MB and the app folder about 75 MB, against 109 MB and 237 MB self-contained. Keep it that way: `IsAotCompatible` makes every build warn about trim and AOT problems, so fix them (no reflection JSON, no built-in COM marshalling: the widget factory uses `GeneratedComInterface`/`GeneratedComClass`, card JSON adds `JsonNode`s, never `JsonArray.Add<T>`).
- Lightweight: the csproj drops the Windows App SDK components the app never calls (AI, ML with onnxruntime and DirectML, Search, DWriteCore) and every language but English. Before using a new Windows App SDK API, check its component is not in that list. Debug symbols go to `<publish folder>-symbols`, not into the release.
- Releases are unsigned (SmartScreen warns). The widget needs package identity: a release carries the sparse package in `WidgetPackage\` (`tools/stage-widget-package.ps1`), and Settings > Widgets board registers it from the data folder in Developer Mode (`Widgets/WidgetSetup.cs`). Signing would let it register without Developer Mode.
- `APP_UPDATE_SOURCE=github` checks the real GitHub releases from a test run (the log says `UPDATE checked`).
- Test the whole loop without GitHub: pack two versions with `RELEASE_DIR` set, install the older `Setup.exe --silent` with `APP_STORE` (a %TEMP% file), `APP_UPDATE_SOURCE=<packages folder>` and `APP_UPDATE_APPLY=1` in the environment, start it, and it updates itself. `Update.exe --uninstall --silent` removes it, and with it the Start menu's `TokenWidget.lnk`, which `build.ps1`'s dev install shares: run `build.ps1` again (or recreate the shortcut) afterwards.

## Layout

- `src/TokenWidget/` the app. `App.xaml.cs` lists the agent flags and wires the poller, tray, and widget server; `Program.cs` keeps one instance; `MainWindow.xaml` has the title bar and the navigation; `Pages/UsagePage` is the dashboard, `Pages/ActivityPage` Claude Code's activity.
- `src/TokenWidget.Core/` rules and data logic with no WinUI: `Usage/` (credentials, client, parser, pacing, countdown, backoff, poller) and `UsageStore` (SQLite). Tests in `tests/TokenWidget.Core.Tests/`.
- `THIRD-PARTY-NOTICES.md` carries TokenEater's MIT license. Keep it.
- `TokenWidget.slnx` the solution. There is no Visual Studio project to open: everything builds with the .NET SDK.
- `build.ps1` builds and installs `%LOCALAPPDATA%\Programs\TokenWidget\TokenWidget.exe` with a Start menu entry.
- `Icon/AppIcon.svg` the app icon. `build.ps1` renders it with `tools/make-icon.ps1`; `tools/make-icon.ps1 -Review` writes every size on light and dark into one PNG.
- `docs/` the brief, the screen index, and the user stories, when they exist.

## Build and check

- Build and install: `./build.ps1`. Add `-Open` to start the new build, `-Dev` for a faster debug build. The build shows warnings; fix them.
- Unit tests: `dotnet test tests/TokenWidget.Core.Tests`.
- Self-test (the app's real functions on a seeded `%TEMP%` store): `tools/selftest.ps1`. Exit 0 when every check passes. Add a check for every story with logic in `SelfTest.cs`.
- After every UI change, take snapshots with sample data and look at them: `tools/snap.ps1`.
  It writes `%TEMP%\TokenWidget-shots-<checkout>\<page>-light.png` and `-dark.png` for every navigation page and every Settings pane (`settings-taskbar`, ...), then quits. `tools/snap.ps1 -Pages usage,settings` limits the pages (`settings` is every pane).
  For a dialog, flyout, or second window, add a capture to `Snapshot.cs` like the page loop.
- In a git worktree, or with other agents building at the same time: `tools/dev.ps1 build|selftest|snap` builds this checkout without installing anything. Each checkout has its own build, test store, and snapshot folders.
- The app writes agent output (PASS lines, snapshot paths, crashes) to the file in `APP_LOG`; the tools print it. A WinUI app has no dependable stdout.
- Snapshots, seed data, and the self-test refuse to run without `APP_STORE` in `%TEMP%`.
- Never test against the real database in `%LOCALAPPDATA%\TokenWidget\`.
- Snapshot scenarios: `APP_SEED=1` (Pro), `max-models`, `ultra`, `accounts`, `empty` (see `SeedData.cs`).
- Then check the grid: `tools/grid-lint.ps1` and `tools/check-layout.ps1`. Both print PASS.
- A change is done when the build has no errors or warnings, the grid checks pass, and you looked at the light and dark snapshots.
- A build for other PCs: `tools/publish.ps1 -Aot` (NativeAOT, what releases ship) or `tools/publish.ps1` (self-contained JIT, no C++ linker needed). It fails on trim warnings and runs the self-test on the result. JSON goes through `AppJson` (source generated), never reflection.

## Design rules

- Use WinUI's controls and theme resources. Only the accent is custom: `UI/Theme.cs` (`Theme.DefaultId` follows the Windows accent). People change it, and the app theme, in Settings > Appearance: a preset, or their own color ("Custom", `Prefs.AccentColor`). `Theme.BaseOf` and `Theme.Shades` are the one lookup for the window (`ApplyAccent`) and the Windows usage colors (`UsageColors.AccentShade`); `Shades` pushes Dark1/Dark2/Light2/Light3 to 4.5:1 against the text or surface they meet, so a picked yellow or navy still reads, and the presets come out as plain mixes (the self-test checks both). `APP_ACCENT=#RRGGBB` (`snap -Accent '#E8C547'`) snapshots a picked one.
- Usage colors are the other custom colors: `UI/UsageColors.cs`. Rings and bars use `UsageNormalBrush`, `UsageWarningBrush`, `UsageCriticalBrush` (App.xaml), never the system caution or critical brushes directly. The "Windows" preset is those system brushes; other presets replace them per theme, shaded to 3:1 against the surface, and high contrast keeps the system colors. Severity always comes from `UsageColors.Of`, so the levels in Settings reach the window, the tray, the taskbar, and the widget alike. `APP_COLORS=<id>` (`tools/snap.ps1 -Colors neon`) snapshots another preset. The empty part of rings and bars is `UsageTrackBrush` (rings), `UsageBarTrackBrush` (bars) / `TaskbarPalette.Track` / `WidgetCards.TrackColor()`: Windows' translucent gray, or the one color picked under Usage colors > Ring and bar background (`Prefs.TrackColor`, kept across presets, never contrast-shaded); `tools/snap.ps1 -Track '#7A3B9E'` snapshots one.
- Limits show a steady-pace mark (`Controls/PaceMark`): a tick where usage would be by now at an even pace through the window (`PacingResult.ExpectedUsage`), on the Usage rings (`MetricCard`), the per-model rows (`MetricRow`) and Activity's limits strip (`LimitStat`), in `TextFillColorPrimaryBrush`. "This week by surface" is shares, not limits: one bar split by surface in `AccentFillColorDefaultBrush`, a step lighter each, never the usage colors.
- The Activity charts have their own colors (Settings > Activity colors), apart from the usage colors: `ActivityBarBrush` (bars and days: the `UsageNormalBrush` object itself until `Prefs.ActivityColor` is picked, then that color shaded to 3:1 per theme) and `ActivityTrackBrush` / `ActivityCellTrackBrush` (behind the bars, the empty days: Windows' gray, or `Prefs.ActivityTrackColor` as is). `UsageColors.Apply` sets them; the ring and bar background never reaches them. `tools/snap.ps1 -ActivityColor '#FF7AB6' -ActivityTrack '#2A3B4C'` snapshots picks.
- Every color button, in every pane, opens one flyout (`UI/ColorFlyout.Show`, the open one in `ColorFlyout.Open`): a `ColorPicker` over "Pick from screen" (Ctrl+E). That hides the flyout, and `UI/Eyedropper` freezes every display with one GDI copy, shows it full screen on its own thread with a loupe, and picks on button release (Enter too; arrows move one pixel; Esc, right-click or switching away cancel), then reopens the flyout on the picked color. The self-test reads the Normal swatch through a real screen copy (channel order and scale) and checks the loupe on a sample sheet; snapshots write `settings-colors-picker-*.png` and `eyedropper.png`. The self-test also drives the real overlay through its window (Enter picks the swatch under the pointer, Esc cancels, the flyout comes back with the window in front) and closes it after 3 s if it hangs. The loupe takes the scale of the display under the pointer.
- Colors come from theme brushes: `TextFillColorPrimaryBrush`, `TextFillColorSecondaryBrush`, `CardBackgroundFillColorDefaultBrush`, `AccentFillColorDefaultBrush`, `AccentTextFillColorPrimaryBrush`. Never a hex color, a fixed gray, or white for text.
- Spacing comes from `UI/Space.xaml` (`SpaceSm`, `SpaceLg`, `PageMargin`) in XAML and `Space` in code, on a 4 epx grid. Mark custom pages and cards with `ui:GridArea` and `ui:GridProbe`.
- The window: Mica backdrop, the `TitleBar` control with the pane toggle, a left `NavigationView` with Settings under the pages. Pages open with a title in `TitleTextBlockStyle` and their commands in a `CommandBar` on the right.
- Settings is a sidebar item right under the pages (not the footer), with one pane per group like Windows Settings: Usage, Accounts, Taskbar, Usage colors, Activity colors, Widgets board, Appearance, About. `Pages/SettingsSections.cs` lists them (id, name, icon, page); each pane is a `*SettingsPage` of `SettingsCard`s under a `SettingsTitle` ("Settings › Taskbar"). A new group gets its own pane and a line there. `Show("settings")` opens the first pane.
- Every command has a `KeyboardAccelerator` and a label; the self-test checks it. Delete and arrow keys are scoped to the list (`ScopeOwner`), so they never fire in a text box.
- Labels and buttons use sentence case: "New item", not "New Item".
- `FontIcon` with Segoe Fluent Icons glyphs for icons.
- Empty states: a glyph, one line on what the page is for, and the first action.
- Windows open calm: no text box has focus at launch. A new item focuses its title field.

## Skills

The bawa plugin has a skill for each step: `windows-design` (design rules),
`design-system` (accent and tokens), `layout-grid`, `ux-design`,
`csharp-winui`, `os-integrations`, `performance`, `build-and-verify`,
`test-windows-app`, `app-icon`, `user-stories`, and `improve-loop`. Use them.

## Git

- Commit after each working change, with a message that says what the user can now do.
