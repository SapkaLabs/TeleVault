# Issue tracker: GitHub

Target repository: **SapkaLabs/dialog-vault**. Verify `git remote -v` and `gh repo view --json nameWithOwner` from the current clone before publishing. Repository visibility is private at preparation time. No map or decision issues were created by the baseline preparation.

The locally installed reference for tracker mechanics is `C:/Users/Bonda/.agents/skills/setup-matt-pocock-skills/issue-tracker-github.md`. Check available CLI flags with `gh --version` and the command's help rather than assuming a version. Use a temporary UTF-8 body file with `--body-file` for multiline issue text.

## Wayfinding operations

- Create the map as an issue labeled `wayfinder:map` when the user invokes the Wayfinder prompt. It indexes resolved decisions and carries the destination, notes, unresolved fog, and excluded scope.
- Create decision tickets labeled `wayfinder:research`, `wayfinder:prototype`, `wayfinder:grilling`, or `wayfinder:task`. Establish parent/sub-issue relationships using supported GitHub operations.
- Wire dependencies after all participating issues have real IDs. Prefer native blocking relationships; verify them by reading back. Use the documented body fallback only if the tracker genuinely lacks the feature.
- Find the frontier among the map's open children: exclude assigned issues and issues with open blockers. Claim a ticket by assigning it to the driving developer before working it.
- Resolve with a comment recording evidence and decision, close the ticket, then add a titled link and short gist to the map. A ticket is the authoritative decision detail; the map is an index.
- Human-facing references use linked issue titles. Wayfinder tickets carry only the `wayfinder:` labels, not implementation-ready labels.
- Follow the installed Wayfinder limit on decisions per session and its rules for human-in-the-loop tickets. Live human answers cannot be fabricated from an agent's preferences.

Map/ticket publication belongs to a future explicit Wayfinder invocation. This document supplies the target and mechanics; it does not request issue creation on its own.
