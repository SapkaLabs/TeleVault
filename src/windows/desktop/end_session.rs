use std::{
    sync::{
        Condvar, Mutex,
        atomic::{AtomicBool, Ordering},
    },
    time::Duration,
};

use tokio::sync::Notify;

// Windows can terminate a hidden application after five seconds. Leave time
// for the window to return from WM_ENDSESSION even if a disk is stalled.
const CLEANUP_BUDGET: Duration = Duration::from_secs(4);

#[derive(Default)]
pub(in crate::windows) struct EndSession {
    committed: AtomicBool,
    requested: Notify,
    finished: Mutex<bool>,
    cleanup: Condvar,
}

impl EndSession {
    pub fn committed(&self) -> bool {
        self.committed.load(Ordering::Acquire)
    }

    pub fn commit_and_wait(&self) {
        if self.committed.swap(true, Ordering::AcqRel) {
            return;
        }
        self.requested.notify_one();
        let finished = self.finished.lock().expect("end-session lock");
        drop(
            self.cleanup
                .wait_timeout_while(finished, CLEANUP_BUDGET, |finished| !*finished)
                .expect("end-session lock"),
        );
    }

    pub async fn requested(&self) {
        self.requested.notified().await;
    }

    pub fn completed(&self) {
        *self.finished.lock().expect("end-session lock") = true;
        self.cleanup.notify_all();
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[tokio::test]
    async fn committed_end_session_wakes_the_controller_and_waits_for_cleanup() {
        let session = std::sync::Arc::new(EndSession::default());
        let window_session = session.clone();
        let window = tokio::task::spawn_blocking(move || window_session.commit_and_wait());
        tokio::time::timeout(Duration::from_secs(2), session.requested())
            .await
            .unwrap();
        assert!(session.committed());
        assert!(!window.is_finished());
        session.completed();
        tokio::time::timeout(Duration::from_secs(2), window)
            .await
            .unwrap()
            .unwrap();
    }
}
