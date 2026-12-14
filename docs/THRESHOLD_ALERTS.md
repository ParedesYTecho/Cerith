# In-app threshold alerts

In **Composition details**, select **Preview threshold** on a Text row backed by a measured percentage. Try the threshold and quiet hours, then select **In-app alert (session only)**. Alerts start off; loading or saving a preset never enables one.

Cerith copies the current draft when you enable the alert. To change it, switch it off and enable it again with the new settings. While armed, the row shows its threshold and then the latest match with its local date and time. A match is a past event, not an assertion that the sensor is still above the threshold. Uncheck the same control to clear it. Closing the preview does not disarm the row. Closing the widget or rebuilding its live layout, including an explicit **Save and apply**, clears all session alerts.

**Last check** explains the most recent evaluation of the armed rule, not the draft in the preview. A stale reading can interrupt a hold without erasing a previous match. Hold and cooldown times describe the last update, not a running clock. If the source goes silent, the line stays unchanged. Only the separate match notice uses a live region.

Only new Fresh, Measured percentage readings on the row's existing subscription can match. The same five-second hold, five-point clear level, thirty-second cooldown and optional local quiet hours apply as in the preview. Quiet hours, stale readings, gaps and missing or incompatible data break the hold. A silent subscription cannot match on a timer. An unchanged match does not repeat.

The alert only updates that row in Cerith. It does not open a window or notify outside the app, enable a source, run a command, change recording or persist the alert or its events. A separate Text row, even one showing the same metric, does not inherit the alert.

The tests cover timing and state with synthetic readings. Hidden native control checks exercised opt-in, a match after closing the preview, no repeat while matched and removal of the alert. Compare the last match with a later [stale reading](assets/threshold-check-light.png) or [cooldown](assets/threshold-check-dark.png). The earlier [light](assets/threshold-alert-light.png) and [dark](assets/threshold-alert-dark.png) preview examples predate the Last check line. Scroll for the entire help text at the smaller height. These are synthetic control captures, not a live flyout or an account session. Physical focus, screen-reader announcements and scaling remain to be verified on Windows.
