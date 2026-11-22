# Qualify only Windows for the MVP desktop

Accepted on 2026-11-22. Windows 11 x64 is the Part 4 and final MVP desktop qualification target. Choosing a cross-platform toolkit remains part of the design. Linux and macOS desktop validation, including the fallback non-Windows desktop compile checks in the Part 4 brief, move to post-MVP. Part 2's Linux build and tests for the platform-neutral modules still apply.

Use the Windows development host and a documented clean Windows guest or profile for packaging, default-browser and OS behavior checks. Ubuntu 24.04 x64 with WSLg is available for later smoke tests. Native Linux behavior needs a full desktop session, either a VM or hardware. An Apple Silicon Mac is the identified later macOS candidate. Its T3 connection and toolchain need verification before use.

The owner also deferred long-running diagnostics checks, including a real UTC date rollover, to post-MVP. Retain the bounded synthetic checks for diagnostics, redaction, age/size limits and orderly shutdown before live collection. The [post-MVP validation work](../planning/staged-delivery.md#post-mvp-validation-work) records both platform follow-ups and the diagnostics soak.
