# TokenWidget roadmap

Possible features, and a plan for showing other AI tools next to Claude, starting with Google's Antigravity. Written on 2026-12-31 at commit `f5b85f4`. Nothing here is built yet: tick a box when it ships.

- **Sizes:** small is a few files, medium adds settings, tests and snapshots, large is a project in several steps.
- **Code links** point to the lines as they were at that commit.
- **How sure this is:** the code was read, not run, and nothing was tried against another provider. "Try first" marks what needs a quick test before building on it.

## Do these first

- [ ] **1. Prices for Opus 5.6 and Sonnet 5.6** (small). Activity counts their answers as $0, because the [price table](../src/TokenWidget.Core/Activity/ModelPrices.cs#L32) ends at 5.5. Past days correct themselves once the prices are in.
  - Add `["claude-opus-5-6"] = new(4, 20, 0.20)` and `["claude-sonnet-5-6"] = new(2, 10, 0.10)`, from [Anthropic's price page](https://platform.claude.com/docs/en/about-claude/pricing), with a test.
  - For later models, Claude Code keeps its own price list in `.claude.json` (`additionalModelCostsCache`). It's a private file that can change, so the table stays as the fallback.
- [ ] **2. Run-out times** (small). Show "runs out around 15:40" and "back on pace at 14:10" by the rings, in the tray tip and in the widget.
  - The app already works both out: [`TimeToLimit`](../src/TokenWidget.Core/Usage/Pacing.cs#L58) is used only on the Activity page, and [`CoolingAt`](../src/TokenWidget.Core/Usage/Pacing.cs#L52) nowhere.
  - Watch out: early in a window, whole percents make the time jump, so show it only once there is enough to go on. Anthropic also sends a finer number (`utilization_precise`), which the [parser](../src/TokenWidget.Core/Usage/UsageParser.cs#L45) ignores.
- [ ] **3. Windows notifications** (medium). A limit passes your warning or critical level, you're on pace to run out, a limit has reset, paid credits start, or a sign-in has expired. Each kind gets its own switch.
  - Start where new answers for every account arrive: [AppModel.cs:100](../src/TokenWidget/AppModel.cs#L100).
  - Then sessions: done, or needs you, with a click that jumps there. The states are [already worked out](../src/TokenWidget/AgentWatch.cs#L95), but only while the watcher strip is on.
  - Watch out: once the Widgets board package is registered, Windows treats the app as packaged and wants a notification entry in [AppxManifest.xml](../Package/AppxManifest.xml#L50). Test with and without the package, and in the AOT build.
  - Watch out: reset times move by milliseconds between answers, so a plain comparison would repeat alerts.
- [ ] **4. The limit that matters, everywhere** (medium). The tray, taskbar label, Clawd, account picker and the small and medium widget only know session and week, so a full Opus or Fable week never shows there. Let each place show a limit you choose, or the fullest one. This is also the first step towards other providers.
  - Places to change: [tray](../src/TokenWidget/App.xaml.cs#L262), [Clawd](../src/TokenWidget/App.xaml.cs#L318), [label](../src/TokenWidget/UI/TaskbarArt.cs#L126), [picker](../src/TokenWidget/Controls/AccountBar.cs#L65), [widget](../src/TokenWidget/Widgets/WidgetCards.cs#L37).
  - New limits should appear by themselves. Today the [parser](../src/TokenWidget.Core/Usage/UsageParser.cs#L27) keeps only Sonnet, Opus and Fable.
  - Watch out: the label has room for one or two numbers, and every style and size must still fit.
- [ ] **5. History of your limits** (medium). A chart of session and week over time against the steady pace, and how often you hit the limit.
  - Every answer is already saved for [35 days](../src/TokenWidget.Core/UsageStore.cs#L33), but no screen shows them.
  - Watch out: older answers are deleted and can't be fetched again. For months of history, start a small table of its own early.

## More features

### Limits

- [ ] **Pace that skips your days off** (medium). Leave out the days you don't work, and say how much you can still use today. Coloring by pace could be an option.
  - Start: [Pacing.cs:40](../src/TokenWidget.Core/Usage/Pacing.cs#L40) counts every calendar hour, and the 10-point margin is [fixed](../src/TokenWidget.Core/Usage/UsageSummary.cs#L33).
  - Watch out: the same percentage could be calm one day and red the next, so keep it optional and say why on the card.
- [ ] **Checks at the right moment** (small). Ask right after a reset, when the PC wakes, and more often while Claude Code works.
  - Start: the next check is always [now plus the interval](../src/TokenWidget.Core/Usage/UsagePoller.cs#L268).
  - Watch out: the request budget is small and shared with Claude Code, so more checks now must mean fewer later.
- [ ] **Live numbers from Claude Code's status line** (medium, try first). Claude Code gives its [status line](https://code.claude.com/docs/en/statusline) the session and week percentages after each answer, so the numbers could move while you work without spending requests.
  - Watch out: this probably works for terminal sessions only, and a status line you already use must be kept.
- [ ] **A note when Claude itself is down** (small). Read the [public status feed](https://status.claude.com/api/v2/summary.json), so "Couldn't update" isn't a riddle.
  - Watch out: it's one more address the app calls, so it needs a switch and a line in the privacy text.

### Activity

- [ ] **What used up your limits** (medium). Split usage by project, session, skill, subagent, MCP server and effort.
  - Start: Claude Code's logs name them (`attributionSkill`, `attributionAgent`, `attributionMcpServer`, `effort`), and [TranscriptReader](../src/TokenWidget.Core/Activity/TranscriptReader.cs#L62) skips them.
  - Watch out: it stays an estimate, since claude.ai and other PCs aren't in these logs. Old logs must be read once more.
- [ ] **Any day or period, with CSV export** (medium). Pick a day, week or month, and point at a bar to read its number.
  - Start: 372 days are already saved, but the project and model tables cover [today only](../src/TokenWidget.Core/Activity/ActivityReport.cs#L132).
  - Watch out: the page is rebuilt from [all saved answers](../src/TokenWidget/ActivityService.cs#L104) every two minutes, so periods need their own database queries.
- [ ] **Claude Code in WSL and on other PCs** (medium). Count and watch sessions that run in Linux on this PC, or from a synced folder.
  - Start: only `.claude*` folders in the Windows home folder are [found](../src/TokenWidget.Core/Usage/ClaudeAccount.cs#L43).
  - Watch out: the app looks at the logs every two seconds, which may be slow over a WSL or network folder and could keep Linux awake.

### Sessions

- [ ] **Clawd sees "needs you" without the hook** (small, try first). Newer Claude Code versions write a waiting state into their session file.
  - Start: the watcher strip [already understands it](../src/TokenWidget.Core/Activity/WatchedSessions.cs#L697), while [Clawd](../src/TokenWidget.Core/Activity/ClaudeSessions.cs#L113) reads only the logs and the hook's file.
  - Try it with one real permission prompt first: the state was found in Claude Code's program, not seen live.
- [ ] **Cards with model and waiting time** (small). Also how full the context really is, and sessions that sit idle for hours leave the strip by themselves.
- [ ] **A Sessions page** (medium). Running and recent sessions in a list with model and cost. Open one, or continue an old one. It would work with the keyboard and Narrator, which the strip can't.
- [ ] **Allow or deny from the card** (large). Answer a permission request on the strip.
  - Watch out: a wrong click approves a real command, and a stuck TokenWidget must never block Claude Code. Today's hook only [drops an empty file](../src/TokenWidget.Core/Activity/ApprovalHook.cs#L25), and the app never reads the command.

### Display and setup

- [ ] **A quick panel with a shortcut** (medium). A small panel by the taskbar with limits, sessions and accounts. Today a click opens the whole window, [always 1000 x 760 and centered](../src/TokenWidget/MainWindow.xaml.cs#L23).
  - Watch out: another app may own the shortcut, so it must be changeable and say when it's taken.
- [ ] **Label and strip on other displays** (medium). Today only the [main taskbar](../src/TokenWidget/UI/TaskbarLabel.cs#L95) and the [main display](../src/TokenWidget/UI/WatcherOverlay.cs#L327) are used.
- [ ] **Hidden while you share your screen** (small). [One Windows call](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-setwindowdisplayaffinity) on the [label's](../src/TokenWidget/UI/TaskbarLabel.cs#L97) and the [strip's](../src/TokenWidget/UI/WatcherOverlay.cs#L128) windows.
  - Watch out: it hides them from your own screenshots too.
- [ ] **All accounts on one page** (medium). Every account's limits under each other, and a button that starts Claude Code on the one with the most room.
- [ ] **A first-start screen with fix-it buttons** (medium). What was found, that closing keeps the app in the tray, a button beside each problem, and one that copies a report for a bug.
  - Watch out: the log holds folder paths, so a report must be cleaned first.
- [ ] **Microsoft Store and winget** (medium). Microsoft [signs Store packages for free](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/code-signing-options) and [developer accounts are free](https://learn.microsoft.com/en-us/windows/apps/publish/partner-center/open-a-developer-account), so the Windows warning goes away. The board widget should then work without Developer Mode.
  - Watch out: the Store needs a second, fully packaged build with its own updates, and installed copies don't move over by themselves. winget alone is small.

## Adding other providers

Claude is fixed in three places: [one web address](../src/TokenWidget.Core/Usage/UsageClient.cs#L22), [accounts that are Claude Code folders](../src/TokenWidget.Core/Usage/ClaudeAccount.cs#L11) and [a set list of limits](../src/TokenWidget.Core/Usage/UsageSummary.cs#L41). Pacing, rings, saved answers and pauses per account already work for any provider.

### Approach

- A provider is a property of an account. The picker, tray menu, label and widget already show one account or several, so Antigravity becomes one more account.
- Each provider's answer is turned into one small format of our own: plan, and a list of limits with name, group, length, percent used, reset time and state (known, unknown, paused, not started). The raw answer is never saved, because it can hold an email address.
- Claude stays the main provider. Others are off until switched on in Settings.
- The database needs no change.
- Groundwork comes first. TokenEater added Codex without it and needed [13,548 lines](https://github.com/AThevon/TokenEater/pull/267). Its later [Gemini and Antigravity support](https://github.com/AThevon/TokenEater/pull/343) took 3,035.

### Decide before starting

| Question | Recommended |
|---|---|
| Claude first with others beside it, or all equal? | Claude first. All equal means redesigning the window, tray and label. |
| Whose Antigravity numbers: the desktop app's sign-in, or T3 Code's own? | The desktop app's, through `agy`. |
| When may the app ask Google? | When you open that account, press Refresh or have just used Antigravity, at least 15 minutes apart. No timer. |
| Which model group shows in the tray and label? | Gemini, changeable in Settings. |
| Which provider comes after Antigravity? | Codex. For Codex or Copilot, allow limits of any length already in step 1. |

### What Google allows

- **Official source:** [`agy usage --json`](https://antigravity.google/docs/cli/commands/usage/) is documented for scripts. It covers two model groups (Gemini, and Claude and GPT), each with a weekly and a five-hour limit. Free and Plus plans have [only the weekly one](https://antigravity.google/docs/plans/).
- **Never read the sign-in token.** [Google's terms](https://antigravity.google/terms/) forbid using it in other software, so the app can't call Google's quota address itself.
- **Running the command is fine.** The [FAQ](https://antigravity.google/docs/faq) permits running Google's own unmodified tool this way. That rule changed around 1 December 2026, so read the terms again on the day you build.
- **No unattended polling.** A Google collaborator [advised against it](https://github.com/google-antigravity/antigravity-cli/issues/2053), and no safe interval is published. The same answer says never to call the desktop app's local server.
- **Google's preferred way** is a [status line script](https://antigravity.google/docs/cli/statusline): `agy` hands it the limits with no extra request. It only works while `agy` runs in a terminal, so it could be an extra later.
- **A separate install.** The desktop app doesn't include `agy`, which is about 337 MB.
- **Open bug:** the command [starts the user's MCP servers and can leave them running](https://github.com/google-antigravity/antigravity-cli/issues/2404).

Google publishes no format for the answer. Other open-source apps read it like this (invented numbers, one entry per model group):

```json
{"status": "SUCCESS", "command": {"name": "usage", "data": {"groups": [
  {"name": "Gemini Models", "buckets": [
    {"id": "gemini-5h", "window": "5h", "remaining_fraction": 0.64, "reset_time": "2027-01-10T15:00:00Z"},
    {"id": "gemini-weekly", "window": "weekly", "remaining_fraction": 0.81, "reset_time": "2027-01-14T09:00:00Z"}
  ]}
]}}}
```

A limit can also carry `disabled` (paused). There is no account name, plan or credits in it.

### Step 0: test by hand (no code)

Where T3 Code runs Antigravity, nothing needs installing: it keeps Google's own `agy.exe` under `%USERPROFILE%\.t3\tools\antigravity-acp`. Use a copy of that file for this test only, never in the product. The test asks Google for your limits and creates `%USERPROFILE%\.gemini\antigravity-cli`.

```powershell
.\agy.exe login --status; $LASTEXITCODE   # 0 = signed in, 1 = not
.\agy.exe usage --json                    # run it three times
```

- [ ] The desktop app's sign-in is accepted.
- [ ] The numbers are within 1 point of the app's Settings > Usage, with the same reset times.
- [ ] Each run takes under about 10 seconds and opens no window or browser tab.
- [ ] Nothing is left running, and the desktop app is still signed in.
- [ ] What it says when signed out and when offline is written down, without signing the real account out.
- [ ] One answer is kept, with invented numbers, as the pattern for the tests.

If the desktop app's sign-in isn't accepted, the fallback is a separate profile with its own sign-in, as T3 Code does it. If the numbers differ for the same account, or browser tabs open, stop here.

### Step 1: room for a second provider (400–550 lines, nothing looks different)

- [ ] Run Claude-only work for Claude accounts only: the approval hook, session logs, Clawd and the watchers. Filtering [`AppPaths.ClaudeSettings`](../src/TokenWidget/AppPaths.cs#L44) and [`ActivityService.Folders`](../src/TokenWidget/ActivityService.cs#L36) covers them. Do this first: with the hook on, an account without a folder would [break the launch](../src/TokenWidget/ApprovalHookSetup.cs#L39).
- [ ] Give an account a provider, saved as text. With an enum, one unknown value would reset [all settings to defaults](../src/TokenWidget/AppPaths.cs#L144). Keep entries this version doesn't know when the saved list is rebuilt, in [AppModel.cs:197](../src/TokenWidget/AppModel.cs#L197) and [AppModel.cs:258](../src/TokenWidget/AppModel.cs#L258).
- [ ] Tell ["several accounts"](../src/TokenWidget/AppModel.cs#L149) from "several Claude accounts". Otherwise one Claude account plus Antigravity puts account dots on every watcher card.
- [ ] Let the poller survive any error, and give each account its own [interval](../src/TokenWidget.Core/Usage/UsagePoller.cs#L106) and [gap](../src/TokenWidget.Core/Usage/UsagePoller.cs#L226), with an "only when asked" mode.
- [ ] Turn the [fixed limits](../src/TokenWidget.Core/Usage/UsageSummary.cs#L41) into a list with group and state. Don't name it `limits` in the saved answer, or the [parser](../src/TokenWidget.Core/Usage/UsageParser.cs#L62) reads it as Claude's.
- [ ] Say when a limit's reset time has passed, instead of showing the old percentage.
- [ ] Turn on the trim checks for TokenWidget.Core. `IsAotCompatible` is set for the [app project](../src/TokenWidget/TokenWidget.csproj#L20) only.
- [ ] Cover this with unit tests in Core, because the release build [skips the self-test](../.github/workflows/release.yml#L32).

### Step 2: Antigravity's limits, off by default (850–1,150 lines)

- [ ] A switch in Settings > Accounts that says what it starts and what it reads. Use the id `@antigravity`, since a folder named `.claude_antigravity` [already gets](../src/TokenWidget.Core/Usage/ClaudeAccount.cs#L70) `antigravity`.
- [ ] Find `agy.exe`: a path from Settings, then PATH, `%LOCALAPPDATA%\agy\bin`, `%USERPROFILE%\.gemini\bin`. Ask for version 1.6.6 or later. Never bundle it or install it silently.
- [ ] Start it safely: `agy --log-file <temp file> usage --json`, hidden, input closed, in an empty folder of our own, with `AGY_CLI_DISABLE_AUTO_UPDATE=true`, a 30-second limit and an output cap. A Windows job object ends everything it started. Delete its log unread, because it holds the account's email.
- [ ] Read the answer. Percent used is 100 minus what's left, and a missing value is unknown, never 0 %. Show whatever list arrives, since limits come and go.
- [ ] Ask only at the moments decided above, and pause 30 minutes after a failure.
- [ ] Keep the quick "is it there?" check away from `agy`, because it [runs on the UI thread at launch](../src/TokenWidget.Core/Usage/UsagePoller.cs#L125). It only looks at the switch and whether the file exists.
- [ ] Show two rings for the chosen model group and the other limits as rows, in the window, tray, label and widget.
- [ ] Give each problem a plain line: not installed, too old, signed out, signed in with an API key (no limits), offline, answer not understood. The last numbers stay, with their age.
- [ ] Add a sample scenario `antigravity`, snapshots, self-test and unit tests. Test runs never start the real `agy` ([App.xaml.cs:61](../src/TokenWidget/App.xaml.cs#L61)).

Never use the older `agy -p "/usage"` when signed out or offline: it [opened browser tabs over and over](https://github.com/nesszer/Win-CodexBar/issues/1096) for another app.

### Step 3: the rest of the app (300–450 lines)

- [ ] Show a colored dot instead of [Clawd](../src/TokenWidget/App.xaml.cs#L299) beside another provider's numbers. His moods only know Claude Code.
- [ ] Put the model group and the age of the numbers in the label and tips.
- [ ] Adjust turn-taking on the label: an account read a few times a day would count as [resting](../src/TokenWidget.Core/Usage/LabelTurns.cs#L29).
- [ ] Let people choose which two accounts stand [side by side](../src/TokenWidget/AppModel.cs#L221).
- [ ] Let people hide the [default Claude account](../src/TokenWidget/AppModel.cs#L238) if they only use Antigravity.
- [ ] Fix the names: with two accounts the tray drops ["Claude"](../src/TokenWidget/App.xaml.cs#L333), and the widget's title would read ["Claude: Antigravity"](../src/TokenWidget/Widgets/WidgetCards.cs#L20).

Steps 1 to 3 come to about 1,550–2,150 lines with tests, about twice the several-accounts change (`dd61988`). That is roughly an hour of work for Claude Code.

### What else it needs

- [ ] New privacy text in the same release: README ([Install](../README.md#install) and [Privacy](../README.md#privacy)), [About](../src/TokenWidget/Pages/AboutSettingsPage.xaml.cs#L14), [Settings > Accounts](../src/TokenWidget/Pages/AccountsSettingsPage.xaml#L54), [Settings > Usage](../src/TokenWidget/Pages/UsageSettingsPage.xaml.cs#L20) and CLAUDE.md. They promise that the app asks Anthropic and "nothing else".
- [ ] `tools/publish.ps1 -Aot` after steps 1 and 2.
- [ ] Narrator names for the new rows: group, window, percentage and age.
- [ ] Invented samples only, because this repo is public.
- [ ] No Google or Antigravity logo.
- [ ] The widget's ids stay as they are (`ClaudeUsage` and the class id in [AppxManifest.xml](../Package/AppxManifest.xml#L72)), because the board knows pinned widgets by them.
- [ ] A notice in THIRD-PARTY-NOTICES.md if code is taken from another project.
- [ ] A rule for upkeep: a provider that breaks is switched off in the next update until it's repaired.

### Later, if wanted

- [ ] **Antigravity on the Activity page** (400–600 lines). Its transcripts (`transcript.jsonl` under `%USERPROFILE%\.gemini\antigravity*\brain`) hold token counts per answer, but Google calls the format internal and may change it.
- [ ] **Antigravity in the agent watchers** (500–900 lines). Only "working" and "done": nothing says that a session waits for approval, and no link opens a conversation. Just the threads T3 Code runs would be 200–300 lines.
- [ ] **Limits of other lengths**, such as a month or a day (100–150 lines, once).

## Other providers, in order

After steps 1 and 2, an easy provider takes about 300–450 lines and a hard one 700–1,100. These details come from documentation and other apps' code. Nothing was tried.

| | Provider | Limits | How to read them | Size |
|---|---|---|---|---|
| 1 | OpenAI Codex | 5-hour and weekly, on some plans weekly only | [`account/rateLimits/read`](https://learn.chatgpt.com/docs/app-server.md) through `codex app-server`, documented | Medium, large with Activity and watchers |
| 2 | GitHub Copilot | [One monthly limit](https://docs.github.com/en/copilot/get-started/plans) | An undocumented address, with the GitHub CLI's sign-in | Medium |
| 3 | [OpenCode Go](https://opencode.ai/docs/console/go), [MiniMax](https://platform.minimax.io/docs/m-plan/usage-rules.md), [OpenRouter](https://openrouter.ai/docs/api_reference/limits) | 5-hour, weekly or monthly; OpenRouter per key | A documented request with a pasted key | Small each |
| 4 | Z.ai, Kimi, Factory | 5-hour plus weekly or monthly | A mostly undocumented request with a pasted key | Small each |
| 5 | xAI Grok | One weekly limit | An undocumented address; wait until its merger with Cursor settles | Medium |
| 6 | Your own source | Anything | A script writes a JSON file in [TokenEater's format](https://github.com/AThevon/TokenEater/blob/main/docs/custom-sources.md) | Medium |
| 7 | API spend (OpenAI, Anthropic) | Money, no window | Documented, needs an admin key | Medium for the first |

- **Codex:** tell its limits apart by length, not by position, and never refresh its token, which signs people out.
- **Pasted keys** go into Windows Credential Manager, never into the settings file or a log.
- **Skip:** Gemini CLI (closed to personal accounts in June 2026), old Cursor plans (their stored token would have to be decrypted) and Devin, formerly Windsurf (the request has to pose as its app).

## Bugs found while reading the code

Worth fixing soon:

- [ ] Uninstalling leaves the approval hook in Claude Code's settings. The [uninstall step](../src/TokenWidget/Program.cs#L19) runs before the accounts are loaded, and the error is [swallowed](../src/TokenWidget/AppUpdates.cs#L131). [Removing an account](../src/TokenWidget/AppModel.cs#L177) leaves it there too.
- [ ] A picked Clawd color is lost when a [new account folder](../src/TokenWidget/AppModel.cs#L258) is found at launch.
- [ ] Weekly limits for models other than [Sonnet, Opus and Fable](../src/TokenWidget.Core/Usage/UsageParser.cs#L27) are dropped.
- [ ] An unexpected error [ends an account's checks](../src/TokenWidget.Core/Usage/UsagePoller.cs#L190) until the app restarts, because only `UsageException` is caught.
- [ ] After a reset, the old percentage stays beside ["Resets now"](../src/TokenWidget.Core/Usage/ResetCountdown.cs#L51) until the next check.
- [ ] The watcher cards' context bar [assumes 200,000 tokens](../src/TokenWidget.Core/Activity/WatchedSessions.cs#L670), but current models have [1 million](https://code.claude.com/docs/en/model-config).

Smaller:

- [ ] Refresh does nothing, and says nothing, [within 2 minutes](../src/TokenWidget.Core/Usage/UsagePoller.cs#L186) of the last request.
- [ ] A new "Check every" setting [counts only after the current wait](../src/TokenWidget/AppModel.cs#L347).
- [ ] The settings file is [written in place](../src/TokenWidget/AppPaths.cs#L150), and one that can't be read silently becomes the defaults.
- [ ] The approval switch is [grayed out unless Clawd is on](../src/TokenWidget/Pages/TaskbarSettingsPage.xaml.cs#L36), though the watchers use the hook too.
- [ ] The large widget shows ["$" for uncapped credits](../src/TokenWidget/Widgets/WidgetCards.cs#L48) in any currency.
- [ ] Fast-mode answers are [priced as normal ones](../src/TokenWidget.Core/Activity/TranscriptReader.cs#L62), which is half the real price.
- [ ] The 5-second limit on `claude --version` [never applies](../src/TokenWidget/App.xaml.cs#L420), because all output is read first.
- [ ] Once an update is downloaded, a newer one [isn't looked for](../src/TokenWidget/AppUpdates.cs#L81) until a restart.
- [ ] When Claude Code is installed while TokenWidget runs, its sign-in is [noticed only at the next check](../src/TokenWidget/AppModel.cs#L126).
- [ ] Leftovers: two comments say "Settings > Updates" ([1](../src/TokenWidget/AppUpdates.cs#L10), [2](../.github/workflows/release.yml#L4)), which is under About now. [`FirstTokenEvent`](../src/TokenWidget.Core/UsageStore.cs#L213) and [`TrayHintShown`](../src/TokenWidget/AppPaths.cs#L72) are never used.

## Left out on purpose

- **Anthropic's stored limit resets:** they need an extra request that could use up the app's small budget.
- **A card that stays on top:** the label, the strip and a quick panel cover it.
- **A budget in API prices:** on a Claude plan those dollars are never billed.
- **Continuing by itself after a reset:** Claude Code does that now.
- **An Arm build:** the normal one runs there through Windows' emulation.
- **Other languages:** every text sits in the code, and longer words break the label.
- **More board widgets:** better after a Store version, since today's needs Developer Mode.

## Projects to learn from

All are MIT licensed.

- [TokenEater](https://github.com/AThevon/TokenEater) (Swift): the app this one is ported from. Its version 7 has Codex, Copilot, Antigravity and your own sources.
- [PhoneBox](https://github.com/ersinkoc/phonebox): reads Antigravity's limits on Windows in C#, job object included (`agent/PhoneBox.Agent`).
- [Win-CodexBar](https://github.com/nesszer/Win-CodexBar) (Rust): how many providers keep their sign-ins on Windows.
- [tokscale](https://github.com/junhoyeo/tokscale) (Rust): the smallest readers, one file per provider.
- [OpenUsage](https://github.com/robinebers/openusage) (Swift): a reader for `agy usage --json`, and careful refresh rules.
