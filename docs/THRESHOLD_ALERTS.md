# In-app threshold alerts

In **Composition details**, select **Preview threshold** on a Text row backed by a measured percentage. Try the threshold and quiet hours, then select **In-app alert (session only)**. Alerts start off; loading or saving a preset never enables one.

Cerith copies the current draft when you enable the alert. To change it, switch it off and enable it again with the new settings. While armed, the row shows its threshold and then the latest match with its local date and time. A match is a past event, not an assertion that the sensor is still above the threshold. Uncheck the same control to clear it. Closing the preview does not disarm the row. Closing the widget or rebuilding its live layout, including an explicit **Save and apply**, clears all session alerts.

Only new Fresh, Measured percentage readings on the row's existing subscription can match. The same five-second hold, five-point clear level, thirty-second cooldown and optional local quiet hours apply as in the preview. Quiet hours, stale readings, gaps and missing or incompatible data break the hold. A silent subscription cannot match on a timer. An unchanged match does not repeat.

The alert only updates that row in Cerith. It does not open a window or notify outside the app, enable a source, run a command, change recording or persist the alert or its events. A separate Text row, even one showing the same metric, does not inherit the alert.

The tests cover timing and state with synthetic readings. Hidden native control checks with synthetic data exercised the opt-in, a match after closing the preview, no repeat while matched and removal of the alert. Examples: [light](assets/threshold-alert-light.png) and [dark](assets/threshold-alert-dark.png). Scroll for the entire help text at the smaller height. These are control captures, not a live flyout or an account session. Physical focus, screen-reader announcements and scaling remain to be verified on Windows.
