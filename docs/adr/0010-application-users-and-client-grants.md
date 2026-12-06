# Use workspace memberships and explicit account grants

Accepted on 2026-11-22. Local owner launch stays the local sign-in path. Later non-local sign-in uses an administrator-configured OpenID Connect provider. Access maps verified issuer and subject to an application user, then derives one workspace principal from durable TeleVault membership and grants. An application user may hold memberships in multiple workspaces. External identity claims convey no archive authorization. [OpenID Connect Core](https://openid.net/specs/openid-connect-core-1_0.html)

An **Owner** manages memberships, grants and sensitive workspace administration and can act as Operator or Reader where granted. An **Operator** manages assigned Telegram accounts, capture and jobs, and can read permitted accounts. A **Reader** only reads assigned archive data. All three roles remain limited by account grants for account-scoped operations. Creating a Telegram account is a separate workspace operation. Revoke memberships or grants before admitting further commands, pages, event frames or media ranges, and cancel active delivery.

A verified Telegram identity has at most one active workspace binding across an installation. Multiple connected identities can operate independently in each workspace. Sharing is disabled. Delivery of any later transfer requires an explicit design and operation. Changing a binding cannot silently move, merge or expose an existing account archive.

A later MCP client needs its own revocable grant for workspace, Telegram accounts and operations. Default to read-only scopes. Start with stdio and review remote HTTP separately. Browser login does not grant MCP access. Sign-in provisioning/recovery, consent and audit access/retention, detailed MCP tools and optional future transfer remain in [#19](https://github.com/SapkaLabs/TeleVault/issues/19). Remote sign-in and MCP code are deferred. The [Access module](../specs/module-interfaces.md#access) implements the foundation.

The subsequent [local endpoint decision](https://github.com/SapkaLabs/TeleVault/issues/265) selects loopback Streamable HTTP with an MCP bearer token.
