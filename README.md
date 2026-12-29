# Claude Limit Widget

A small Windows 11 taskbar widget for people on a Claude subscription. It always shows two things:

- how much of the weekly Claude limit is used;
- how long until the limit resets.

The bar has a tick at the even pace (100% spread over 7 days). Green: under the pace. Amber: ahead of it.
Red: 90% or more. Grey: the number is over 2 hours old, its age is shown next to it.

Click the widget for details: reset date, pace, per-model limits, last update and a refresh button.
Drag it along the taskbar to move it. Right-click to refresh or close it.

Unofficial, not affiliated with Anthropic. The interface is Ukrainian.

## Requirements

- Windows 11, taskbar at the bottom of the primary monitor.
- [Claude Code](https://claude.com/claude-code) CLI, installed and logged in.

## Install

```
powershell -ExecutionPolicy Bypass -File build.ps1
```

This makes `ClaudeLimitWidget.exe` with the compiler that ships with Windows; nothing to download. Run it.
To start it with Windows, press `Win+R`, open `shell:startup` and put a shortcut to the exe there.

## How it gets the numbers

Every 30 minutes the widget runs the CLI command `claude -p "/usage"`. It spends no tokens, and the CLI handles its own
login: the widget never reads credentials. After a failure it tries again in 5 minutes, after HTTP 429 in an hour or more.
The reset time comes from the same answer; without one the widget counts to Friday 12:00.

The last answer and the widget position are kept in `data\state.txt`. There is no scheduled task.

## Known limits

- Windows 11 has no API for taskbar widgets, so this is a borderless window kept above the taskbar. It hides while a
  full-screen app is in front.
- It parses the English text of `/usage`. If Claude Code changes that text, updates stop and the number turns grey.

## Development

`ClaudeLimitWidget.exe --test <folder> --card` shows the state from `<folder>\state.txt` with the card open and never
calls the CLI.

## License

MIT
