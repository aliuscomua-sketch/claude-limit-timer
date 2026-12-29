# Decisions

- 2026-12-29 — rewritten as one C#/WPF program instead of a PowerShell window + scheduled task + two .vbs launchers; CLI timeout 60 s → 240 s, retry 5 min after a failure — the CLI often needs over 60 s on a busy PC, so the old widget showed hours-old numbers — roll back: `git revert` the commit, put a shortcut to `start.vbs` into `shell:startup`, recreate the `ClaudeLimitUsage` task (command in the old README)

- 2026-12-16 — poll `/usage` every 30 min instead of 10, pause at least 1 h after HTTP 429, show the value's age in the widget after 2 h — polling every 10 min ended in a permanent 429 and the widget silently showed a 3-day-old number — roll back: revert the commit, recreate the task with `/MO 10`
