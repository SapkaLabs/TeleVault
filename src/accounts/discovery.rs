use std::{sync::Arc, time::Duration};

use super::{AccountError, Accounts, Result, model::Phase};
use crate::{
    access::Grant,
    archive::{AccountId, AccountScope},
    policy::DiscoveryPage,
};

impl Accounts {
    pub async fn discover(&self, grant: Grant, id: AccountId, restart: bool) -> Result<bool> {
        let (generation, transport) = {
            let state = self.state.lock().await;
            let entry = state.entries.get(&id).ok_or(AccountError::NotFound)?;
            if !matches!(entry.record.phase, Phase::Connected { paused: false }) {
                return Err(AccountError::Conflict);
            }
            let transport = entry
                .transport
                .as_ref()
                .map(Arc::clone)
                .ok_or(AccountError::Unavailable)?;
            (entry.record.generation, transport)
        };
        let DiscoveryPage { chats, more } =
            tokio::time::timeout(Duration::from_secs(25), transport.discover(restart))
                .await
                .map_err(|_| AccountError::Unavailable)?
                .map_err(|_| AccountError::Unavailable)?;
        let scope = AccountScope {
            workspace: grant.workspace(),
            account: id,
        };
        self.archive
            .apply_discovery(scope, generation, chats, grant)
            .await?;
        Ok(more)
    }
}
