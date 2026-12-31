# TokenWidget

Your Claude usage limits on Windows 11: the 5-hour session, the weekly limit, per-model weekly
limits, and extra credits, in a window, in the tray, on the taskbar, and on the Widgets board.

A Windows port of [TokenEater](https://github.com/AThevon/TokenEater) for macOS.

![The usage window](docs/images/usage.png)

## Install

1. Download **TokenWidget.App-win-Setup.exe** from the [latest release](https://github.com/causefx/TokenWidget/releases/latest).
2. Run it. It installs for you only, in `%LOCALAPPDATA%\TokenWidget.App`, with no administrator rights,
   and adds TokenWidget to the Start menu.
3. The installer isn't code-signed yet, so Windows SmartScreen may say "Windows protected your PC".
   Choose **More info**, then **Run anyway**.

You need [Claude Code](https://claude.com/claude-code) signed in on the same PC: TokenWidget reads
its sign-in (read only) and asks Anthropic for your usage, nothing else.

TokenWidget updates itself: it checks GitHub for a new version every few hours, downloads it in
the background, and asks before restarting (Settings > About > Updates, or the tray menu).

To uninstall, use Settings > Apps > Installed apps > TokenWidget. Your saved usage history and
settings stay in `%LOCALAPPDATA%\TokenWidget`; delete that folder too to remove everything.

## What you get

- **Window**: session and weekly rings with reset countdowns and pacing, per-model limits, extra credits.
  A limit you use too fast to last says when it runs out, and when you'd be back on pace if you paused.
- **Tray**: the session (and optionally the week) as a number in the tray icon. Point at it for the
  resets and for what runs out before them.
- **Taskbar**: session and week next to the tray, in five styles (rings, minimal, compact, capsule,
  classic), with size, names, and a background to choose from. Turn on Clawd, Claude Code's mascot,
  and it sits before the numbers: calm, busy while Claude Code works, waving when it's your turn,
  ringing a bell when Claude Code waits for your approval (with an optional Claude Code hook),
  sweating and panicking near your limits, asleep until a limit resets, puzzled when the sign-in is gone.
- **Agent watchers**: a small bar at the edge of the screen for each running Claude Code session, in
  a terminal or in VS Code, Cursor or Windsurf, colored by what it does: thinking, executing, waiting
  for you, done. A session's subagents show as small marks beside its bar, one each. Point at the
  bars and they open into cards; stay on a card with subagents and a list says what each one works
  on, whether it is thinking or executing, on which model, and for how long. Click a card to jump to
  its terminal or editor, or to its thread in T3 Code, where a click on a subagent in the list opens
  that one's own thread. Right-click to open its folder, copy its path or hide it. Frost or Neon,
  either edge, four sizes.
- **Widgets board** (Win+W): a Claude usage widget in three sizes.
- **Colors**: presets from TokenEater or your own, and the warning and critical levels.

![Taskbar label settings](docs/images/label-settings.png)

### Tray icons

Windows hides new tray icons behind the arrow. To keep TokenWidget's on the taskbar, open
Settings > Personalization > Taskbar > Other system tray icons and turn on TokenWidget (the
**Taskbar settings** button in TokenWidget's Settings opens it).

### The widget

The Widgets board only lists widgets from apps with a package identity. Until releases are
code-signed, TokenWidget gets one through Windows' Developer Mode:

1. Turn on Developer Mode: Windows Settings > System > For developers.
2. In TokenWidget, open Settings > Widgets board and press **Set up widget**, then **Restart TokenWidget**.
3. Press Win+W, choose **+** (Add widgets), then TokenWidget.

Everything else works without it.

## Privacy

TokenWidget reads `%USERPROFILE%\.claude\.credentials.json` (or `CLAUDE_CONFIG_DIR`) and never
changes, refreshes, or sends your sign-in anywhere but `api.anthropic.com/api/oauth/usage`. Usage
answers are kept in a local SQLite file. Update checks go to GitHub.

The Activity page reads Claude Code's session logs in `%USERPROFILE%\.claude\projects` for token
counts per answer (time, folder, model, tokens), never the text, and sends nothing. Costs there are
what the API would charge at list prices, worked out on your PC.

The agent watchers read Claude Code's list of running sessions (`%USERPROFILE%\.claude\sessions`)
and the ends of their logs for what each one does, never the conversation, and send nothing. For the
list of a session's subagents they read the few words that name each one's task, show them, and keep
them nowhere. While T3 Code runs sessions, they also look up in its local database which session it
started for which, read only: ids, statuses, and a task's title, model, start and end, never its
prompt or result.

## Build it yourself

Needs Windows 11 and the [.NET 10 SDK](https://dotnet.microsoft.com/download). No Visual Studio.

```powershell
./build.ps1 -Open                      # build and install for this PC, then start it
dotnet test tests/TokenWidget.Core.Tests
tools/selftest.ps1                     # the app's own checks on sample data
tools/release.ps1 -Version 1.2.3       # Setup.exe and update packages (needs: dotnet tool install -g vpk)
```

Releases are made by pushing a tag: `git tag v1.2.3; git push origin v1.2.3` runs
`.github/workflows/release.yml`, which builds, packs, and publishes the GitHub release.

## License

MIT. TokenEater's MIT license is in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
