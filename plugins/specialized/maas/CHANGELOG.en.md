## 0.5.0

- Provide complete Chinese and English configuration diagnostics (missing fields, defaults, targets, and interface imports) while preserving validation and repair previews.
- Bind task logs strictly to the upstream Monitor source, MonitorLog operation, and selected instance, ignoring matching text from other sources.
- Retain the bound source path on single-file configuration snapshots so stable instance identity and in-snapshot patch writes use their respective paths.
- Declare and enforce specialized instance launch, Android target, and configuration sync constraints consistently with Host coverage summaries.
- Use a single Chinese/English localization source for package, task, and diagnostic text, freezing task titles with the run plan.
