# Event types and system settings

Added in one step:

- `SystemSettings` table (key / value, `HasOwnScreen` flag) and the page `/sysadmin/settings`.
  Seeded: `DistanceCutoffMetres` = 300, `HasOwnScreen` = true (shown in the Detection group, hidden from "Other settings").
- `EventGroups`, `EventTypes`, `EventTypeCompanies` tables and the page `/sysadmin/event-types`.
  Seeded once, when both lists are empty: 6 groups and 22 event types, no distance overrides.
- One global event type list, kept by system admin only. A type belongs to exactly one group.
- A type with no rows in `EventTypeCompanies` is for every company.
- `Unknown` is locked: always on, always for every company.
- Moment or Span can be changed on the Event types page. A Moment has no own distance (cleared when switching to Moment). A Span's own distance is empty = use the global cut-off.
- `requiredEvidence` is not part of this step.

Not in this step: the analysis that uses these tables.

After applying: run the "Add migration" workflow on the branch (for example name `EventTypesAndSettings`), then deploy.
