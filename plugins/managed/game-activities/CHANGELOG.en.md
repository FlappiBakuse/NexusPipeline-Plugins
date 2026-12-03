## 0.5.0

- Apply activity subscriptions, progression, order, and rotation interval on Save, discard edits on Cancel or Close, and reconcile lost responses read-only against the original submission.
- Synchronize activity state via subscriptions, load only selected feeds on startup, and reuse valid caches without polling unchanged state.
- Reuse loaded covers immediately when returning to the page and switch carousel navigation buttons to narrow SVG chevrons.
- Retry failed covers on manual refresh, allow verified image origins, retain the background when no cover is present, and center toolbar icons.
- Refresh up to four text feeds concurrently with per-feed publication, single-flight deduplication, subscription generation checks, and manual refresh throttling.
- Add eleven SRA feeds across eight games with full ordering and progression settings for Blue Archive and Neverness to Everness.
- Integrate Host Documents, Http, and frontend transport for persistent caching, CAS settings, scheduled refreshes, and rate-limited manual refreshes.
- Interpret offset-free timestamps from the eleven known sources as UTC+8 while preferring explicit offsets, preserve unknown sources, display verified instants in the local time zone, and retain text and last-good data when cover fetches fail.
- Enforce bounded cover origins, response sizes, memory caches, and activation cleanup.
- Fetch cover cache misses outside the short cache lock with up to four concurrent requests and reject stale-generation results.
