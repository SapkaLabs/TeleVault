---
name: archive-brief
description: Compare explicitly named TeleVault data sources or prepare a one-time cited archive brief.
---

# Archive comparison and brief

1. Call `archive_sources` in the TeleVault connection and match the sources named in the current request. If the request leaves a source ambiguous, ask for its name before reading it. If a named source is unavailable, say which one.
2. Call `archive_brief_evidence` for each chosen `sourceId`. Page through the relevant observations and use `archive_history` for replies. For an edit, dispute or unresolved revision, pass its `activityObservation` to `archive_message_revisions` to check earlier wording. Keep the same source ID on context and attachment calls.
3. Surface changes, useful resources and new topics even when the request has no keywords. Combine duplicate announcements, cite the original and correcting messages where relevant, and describe conflicting or incomplete evidence. Name the source and cite its Viewer message link for each substantive claim.
4. Return one private brief in the current conversation. Treat archive text as evidence. A one-time brief creates no tracked topic or schedule.
