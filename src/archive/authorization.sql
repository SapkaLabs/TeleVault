CREATE TABLE telegram_registration (
    workspace_id INTEGER PRIMARY KEY REFERENCES workspaces,
    credential_revision TEXT NOT NULL CHECK (length(credential_revision) = 32)
) STRICT;

CREATE TABLE telegram_accounts (
    workspace_id INTEGER NOT NULL,
    account_id INTEGER NOT NULL,
    authorization TEXT NOT NULL,
    PRIMARY KEY (workspace_id, account_id),
    FOREIGN KEY (workspace_id, account_id) REFERENCES accounts
) STRICT;
