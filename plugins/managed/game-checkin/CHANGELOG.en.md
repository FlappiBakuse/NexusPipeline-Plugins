## 0.5.0

- Align the empty-task card height, font sizes, and weights with the shared Host empty state.
- Retain only edited drafts and prompt to save or cancel when reopening them; highlight changed fields only on restored existing tasks. Saving updates the baseline, while cancellation and session disposal clear the drafts.
- Synchronize the task page from state events, reuse revisions when state is unchanged, and stop subscriptions when hidden or closed.
- Render task items as compact rounded cards with vertically centered icons, text, and actions, keeping only the page title and description.
- Validate candidate credentials inside the live login window, allowing retries or refreshes on rejection and returning the draft only after verification and cleanup succeed.
- Support 14 regional game combinations across six platforms with multi-task schedules, manual runs, per-game results, and Host durable-effect deduplication.
- Use client-private in-memory credential drafts, six-field atomic publication, task quiescence, and verified historical writer proofs.
- Expose explicit operation access and IDs in the production frontend, separating read-only login availability checks from interactive login authority.
- Connect the check-in service, standalone page, and five official isolated browser login flows with dedicated login origins, complete candidate groups, account verification, and drained cancellation.
- Default saved credentials to keep with an empty draft, requiring explicit confirmation on supported local clients before revealing values; cancelled confirmations and remote manual edits send no disclosure request.
- Preserve prototype-backed SDK Surface methods and live visibility across editor hide, restore, and cancellation.
- Release per-row locale subscriptions cleanly, restore weekday 09:00 defaults and localized platform names, and allow disabled tasks to keep an empty game selection.
- Reuse validated snapshots and join Host facts by task ID to eliminate redundant full validations and nested scans.
