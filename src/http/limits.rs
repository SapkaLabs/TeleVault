use std::{
    error::Error,
    sync::Mutex,
    time::{Duration, Instant},
};

use axum::{
    body::{Body, to_bytes},
    http::StatusCode,
};

pub(super) const MAX_BODY_BYTES: usize = 16 * 1024;
const BODY_DEADLINE: Duration = Duration::from_secs(5);
const REQUEST_INTERVAL: Duration = Duration::from_millis(4);
const REQUEST_BURST: u32 = 256;

pub(super) async fn read_body(body: Body) -> Result<Body, StatusCode> {
    match tokio::time::timeout(BODY_DEADLINE, to_bytes(body, MAX_BODY_BYTES)).await {
        Ok(Ok(bytes)) => Ok(Body::from(bytes)),
        Ok(Err(error)) => {
            if error
                .source()
                .is_some_and(|source| source.is::<http_body_util::LengthLimitError>())
            {
                Err(StatusCode::PAYLOAD_TOO_LARGE)
            } else {
                Err(StatusCode::BAD_REQUEST)
            }
        }
        Err(_) => Err(StatusCode::REQUEST_TIMEOUT),
    }
}

pub(super) struct RequestBudget(Mutex<Instant>);

impl RequestBudget {
    pub(super) fn new(now: Instant) -> Self {
        Self(Mutex::new(now))
    }

    pub(super) fn admit(&self, now: Instant) -> bool {
        let mut next = self.0.lock().expect("request budget poisoned");
        let slot = now.max(*next);
        if slot.saturating_duration_since(now) >= REQUEST_INTERVAL * REQUEST_BURST {
            return false;
        }
        *next = slot + REQUEST_INTERVAL;
        true
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn request_budget_rejects_a_burst_and_replenishes_one_slot_at_a_time() {
        let start = Instant::now();
        let budget = RequestBudget::new(start);
        for _ in 0..REQUEST_BURST {
            assert!(budget.admit(start));
        }
        assert!(!budget.admit(start));
        assert!(budget.admit(start + REQUEST_INTERVAL));
        assert!(!budget.admit(start + REQUEST_INTERVAL));
        assert!(budget.admit(start + Duration::from_secs(2)));
    }
}
