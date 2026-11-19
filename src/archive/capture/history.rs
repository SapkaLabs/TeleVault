use super::*;

use crate::{
    capture::{HistoryContinuation, HistoryPage, HistoryRequest},
    policy::PeerKind,
    work::{Lease, Outcome, Publication},
};

const HISTORY_PAGE_LIMIT: usize = 64;

impl Archive {
    pub async fn history_request(&self, lease: &Lease) -> Result<HistoryRequest> {
        let lease = lease.clone();
        self.execute(move |connection| request(connection, &lease))
            .await
    }

    pub async fn finish_history(&self, lease: Lease, page: HistoryPage) -> Result<Publication> {
        let origin = match lease.kind {
            WorkKind::Backfill => Origin::Backfill,
            WorkKind::Reconciliation => Origin::Reconciliation,
            _ => return Err(ArchiveError::InvalidWork),
        };
        let cursor = page.request;
        if page.inputs.len() > HISTORY_PAGE_LIMIT || page.migrations.len() > HISTORY_PAGE_LIMIT {
            return Err(ArchiveError::InvalidBatch);
        }

        let (next, bound, outcome) = match page.continuation {
            HistoryContinuation::More {
                before,
                upper_bound,
            } if before > 0
                && before <= upper_bound
                && (cursor.before == 0 || before < cursor.before) =>
            {
                let progress = lease
                    .progress
                    .checked_add(1)
                    .ok_or(ArchiveError::InvalidWork)?;
                (before, upper_bound, Outcome::Progress(progress))
            }
            HistoryContinuation::Complete { upper_bound } if upper_bound >= 0 => {
                (0, upper_bound, Outcome::Complete)
            }
            _ => return Err(ArchiveError::InvalidBatch),
        };
        if cursor.upper_bound != 0 && cursor.upper_bound != bound {
            return Err(ArchiveError::InvalidBatch);
        }
        let mut delivery = [0; 16];
        getrandom::fill(&mut delivery).map_err(|_| ArchiveError::WriterUnavailable)?;
        self.finish_with(lease, outcome, move |connection, lease| {
            if request(connection, lease)? != cursor {
                return Err(ArchiveError::StaleWork);
            }

            let scope = lease.scope;
            let observed_at = utc_now();
            let batch = start_batch(
                connection,
                scope,
                lease.controls,
                origin,
                &delivery,
                observed_at,
                None,
            )?;
            let mut changed = false;
            let mut ambiguous = false;
            for (ordinal, input) in page.inputs.into_iter().enumerate() {
                match &input {
                    Input::Message(message)
                        if message.peer == cursor.peer
                            && message.id <= bound
                            && (cursor.before == 0 || message.id < cursor.before) => {}
                    Input::Unresolved { peer, .. } if *peer == Some(cursor.peer) => {}
                    _ => return Err(ArchiveError::InvalidBatch),
                }
                let result = record_input(connection, scope, batch, ordinal as i64, input, origin)?;
                changed |= result == InputOutcome::Captured;
                ambiguous |= result == InputOutcome::Unresolved;
            }
            connection.execute(
                "INSERT INTO history_page (job_id, next_before, upper_bound) VALUES (?1, ?2, ?3)
                 ON CONFLICT (job_id) DO UPDATE SET next_before = excluded.next_before,
                   upper_bound = excluded.upper_bound",
                params![lease.job.0, next, bound],
            )?;
            super::migration::record(connection, scope, batch, lease.controls, &page.migrations)?;
            if ambiguous {
                observe_coverage(
                    connection,
                    scope,
                    Coverage::Ambiguous,
                    observed_at,
                    Some(batch),
                )?;
            }
            if changed || ambiguous {
                events::append(
                    connection,
                    scope.workspace,
                    Some(scope.account),
                    events::Resource::Archive,
                )?;
            }
            Ok(())
        })
        .await
    }
}

fn request(connection: &Connection, lease: &Lease) -> Result<HistoryRequest> {
    if !matches!(lease.kind, WorkKind::Backfill | WorkKind::Reconciliation)
        || work::gate(connection, lease.scope)? != Some(lease.controls)
        || !lease.controls.source_enabled
        || lease.controls.paused
    {
        return Err(ArchiveError::StaleWork);
    }
    let scope = lease.scope;
    connection.query_row(
        "SELECT source.peer_kind, source.peer_id, COALESCE(page.next_before, 0), COALESCE(page.upper_bound, 0)
         FROM work_chat AS bound
         JOIN chat_source AS source ON source.workspace_id = bound.workspace_id
           AND source.account_id = bound.account_id AND source.chat_id = bound.chat_id
         JOIN live_capture_interest AS selected ON selected.workspace_id = bound.workspace_id
           AND selected.account_id = bound.account_id AND selected.chat_id = bound.chat_id
         LEFT JOIN history_page AS page ON page.job_id = bound.job_id
         WHERE bound.job_id = ?1 AND bound.workspace_id = ?2 AND bound.account_id = ?3",
        params![lease.job.0, scope.workspace.0, scope.account.0],
        |row| Ok(HistoryRequest {
            peer: PeerKey { kind: PeerKind::from_db(row.get(0)?)?, id: row.get(1)? },
            before: row.get(2)?,
            upper_bound: row.get(3)?,
        }),
    ).optional()?.ok_or(ArchiveError::StaleWork)
}
