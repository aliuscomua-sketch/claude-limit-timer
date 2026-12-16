# Decisions

- 2026-12-16 — poll `/usage` every 30 min instead of 10, pause at least 1 h after HTTP 429, show the value's age in the widget after 2 h — polling every 10 min ended in a permanent 429 and the widget silently showed a 3-day-old number — roll back: revert the commit, recreate the task with `/MO 10`
