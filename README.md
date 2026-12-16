# claude-limit-timer

A tiny Windows 11 taskbar widget for people on a Claude subscription (Claude Code, Claude desktop):

```
1d 21:42:07
32% · pace 72.8% · -40.8
```

- **Line 1** — time left until your weekly limit resets.
- **Line 2** — how much of the weekly limit you have used, the even pace for this moment
  (100% spread over 7 days), and the difference in percentage points.
  Green: you are under the even pace. Red: you are burning the limit faster than the week goes.

No install, no dependencies: two PowerShell scripts that ship with Windows. Unofficial, not affiliated with Anthropic.

## Requirements

- Windows 11, taskbar at the bottom.
- Windows PowerShell 5.1 (built in).
- For automatic usage updates: [Claude Code](https://claude.com/claude-code) CLI installed and logged in.
  Without it the widget still works; you type the percentage by hand.

## Start

1. Download or clone the repository to any folder.
2. Double-click `start.vbs`. The widget appears over the free area of the taskbar, on the left.
3. Drag it left or right to where it fits; the position is remembered. Right-click → Close.

Start with Windows: press `Win+R`, run `shell:startup`, put a shortcut to `start.vbs` there.

## Your reset time

The default is **Friday 12:00** local time. Look at "Resets ..." in the Claude usage popup and, if yours differs,
edit the launch line in `start.vbs`, adding parameters after `limit-timer.ps1""`:

```
... -File """ & dir & "\limit-timer.ps1"" -ResetDay Monday -ResetHour 9", 0, False
```

Parameters: `-ResetDay` (Monday…Sunday), `-ResetHour` (0–23), `-ResetMinute`, `-Lang en|uk|auto`.

## Usage percentage

**By hand:** double-click the widget and type the number from the Claude usage popup.

**Automatically:** `fetch-usage.ps1` asks the Claude Code CLI for `/usage` and writes the weekly percentage for the widget.
It never reads your credentials; the CLI handles its own login. Create a scheduled task that runs it every 30 minutes
(replace the path with yours; asking more often can get you HTTP 429 from the usage endpoint):

```
schtasks /Create /TN "ClaudeLimitUsage" /SC MINUTE /MO 30 /TR "wscript.exe C:\path\to\claude-limit-timer\fetch-usage.vbs" /F
```

Remove it with `schtasks /Delete /TN "ClaudeLimitUsage" /F`.

If the CLI does not answer or is not logged in, the last value stays; once it is over 2 hours old the line turns
grey and shows its age. After HTTP 429 the script pauses for at least an hour. A value saved before the previous reset
is ignored, and the widget shows only the pace.

## Files it writes

All in `%APPDATA%`: `claude-limit-timer.pos` (position), `claude-limit-timer.usage` (percentage),
`claude-limit-timer.log` (fetch log, only changes), `claude-limit-timer.retry` (pause after HTTP 429).

## Known limits

- Tested on one PC: Windows 11, primary monitor, taskbar at the bottom, weekly "all models" limit.
- The widget is a borderless always-on-top window placed over the taskbar; Windows 11 has no API for real taskbar toolbars.
  A full-screen app may cover it.
- `fetch-usage.ps1` parses the English text of `/usage` ("Current week (all models) … % used"). If Claude Code changes
  that text, automatic updates stop until the pattern is fixed.
- The interface is English or Ukrainian.

## Українською

Маленький віджет на панелі завдань Windows 11: скільки лишилось до обнулення тижневого ліміту Claude, скільки витрачено
і чи ви йдете швидше за рівномірний темп (100 % на 7 днів). Запуск — `start.vbs`. Свій день і годину обнулення задайте
параметрами `-ResetDay` і `-ResetHour` у `start.vbs`. Відсоток вводиться подвійним кліком або оновлюється сам через
завдання Планувальника Windows (команда вище). Неофіційний інструмент, зроблений у [ProPlat](https://proplat.biz).

## License

MIT
