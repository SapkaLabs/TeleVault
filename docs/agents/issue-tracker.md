# Issue tracker: GitHub

Issues and specifications live in **SapkaLabs/TeleVault** GitHub Issues. Use the authenticated `gh` CLI with `--repo SapkaLabs/TeleVault`.

Before publishing, verify `git remote -v` and `gh repo view --json nameWithOwner` identify this repository. Check the installed command's help before relying on flags. Use temporary UTF-8 files and `--body-file` for multiline bodies and comments.

## Conventions

- Create: `gh issue create --repo SapkaLabs/TeleVault --title "..." --body-file <file>`.
- Read: `gh issue view <number> --repo SapkaLabs/TeleVault --json number,title,body,state,labels,assignees,comments`.
- List: `gh issue list --repo SapkaLabs/TeleVault --state open --json number,title,labels,assignees`; scope queries to the relevant labels or map.
- Edit: `gh issue edit <number> --repo SapkaLabs/TeleVault --body-file <file>`. Read the current body immediately before updating it and preserve unrelated edits.
- Comment: `gh issue comment <number> --repo SapkaLabs/TeleVault --body-file <file>`.
- Label: `gh issue edit <number> --repo SapkaLabs/TeleVault --add-label <name>` or `--remove-label <name>`. Implementation triage uses the [label mapping](triage-labels.md).
- Close: post the resolution comment first, then `gh issue close <number> --repo SapkaLabs/TeleVault`. Comment separately even when the issue is already closed.

When a skill says to publish to the tracker, create a GitHub issue; when it says to fetch a ticket, read that issue. Issue and PR numbers share a namespace; identify the item before acting on it.

## Pull requests as a triage surface

**PRs as a request surface: no.**

## Wayfinding operations

The canonical map is [TeleVault: route to an implementation-ready specification](https://github.com/SapkaLabs/TeleVault/issues/1). Resume it rather than creating another map for the same destination. The [handoff prompt](../planning/wayfinder-prompt.md) supplies baseline context; the map and its tickets hold ongoing decisions.

- A map carries only `wayfinder:map`. Its decision tickets carry only their `wayfinder:research`, `wayfinder:prototype`, `wayfinder:grilling` or `wayfinder:task` label. Keep these out of implementation triage.
- Create all participating tickets first. In a second pass, set native parents with `gh issue edit <child> --repo SapkaLabs/TeleVault --parent <map>` and native blockers with `--add-blocked-by <blocker-numbers>`. Write cross-references using real issue IDs and linked titles.
- Verify children through `gh api repos/SapkaLabs/TeleVault/issues/<map>/sub_issues` and blockers through `gh api repos/SapkaLabs/TeleVault/issues/<child>/dependencies/blocked_by`; paginate when needed.
- If CLI flags are absent, use the supported GitHub REST sub-issue/dependency endpoints with numeric issue database IDs. Use body conventions only if the tracker genuinely lacks native relationships.
- The frontier is the map's open children, in sub-issue order, with no assignee and no open blocker. `issue_dependencies_summary.blocked_by` counts open blockers. Claim a ticket with `gh issue edit <number> --repo SapkaLabs/TeleVault --add-assignee @me` before work.
- Resolve in a comment, close the ticket, then append only its linked title and a one-line gist to the map's Decisions so far. Keep detailed evidence in the ticket and linked artifacts. Refresh the map body before each serialized index update.
- Follow installed Wayfinder's workflow and session limits: charting resolves no human decision; a working session resolves at most one non-research ticket. Human-in-the-loop decisions require the human's answer.
- Publish decision tickets only in an explicitly invoked Wayfinder session. Use synthetic examples and preserve the repository's privacy, source-provenance and external-installation boundaries.
