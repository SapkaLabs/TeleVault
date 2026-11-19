use serde::Serialize;

use crate::{archive::AccountScope, policy::PeerKey, work::Controls};

#[derive(Clone, Copy, Debug, Eq, PartialEq, Serialize)]
#[serde(rename_all = "snake_case")]
#[repr(i64)]
pub enum Origin {
    Live = 1,
    Backfill = 2,
    Reconciliation = 3,
}

#[derive(Clone, Copy, Debug, Eq, PartialEq)]
pub enum Position {
    Common(i32),
    Channel { id: i64, pts: i32 },
}

impl Position {
    pub(crate) fn stored(self) -> (i64, i64, i32) {
        match self {
            Self::Common(pts) => (1, 0, pts),
            Self::Channel { id, pts } => (2, id, pts),
        }
    }
}

#[derive(Clone, Copy, Debug, Eq, PartialEq)]
pub enum Evidence {
    Transition(Position),
    Unordered,
}

#[derive(Clone, Debug, Eq, PartialEq)]
pub struct Sender {
    pub peer: PeerKey,
    pub display: Option<String>,
}

#[derive(Clone, Copy, Debug, Eq, PartialEq)]
#[repr(i64)]
pub enum MediaKind {
    Photo = 1,
    Document = 2,
    Other = 3,
}

pub struct Media {
    pub kind: MediaKind,
    pub source_id: Option<i64>,
    pub mime: Option<String>,
    pub filename: Option<String>,
    pub size: Option<i64>,
    /// Current-user protected source capability for this exact attachment.
    pub locator: Option<Vec<u8>>,
    pub metadata: Option<Vec<u8>>,
}

pub enum State {
    Present {
        text: String,
        sent_at: Option<i64>,
        edited_at: Option<i64>,
        outgoing: Option<bool>,
        reply_to: Option<i32>,
        sender: Option<Sender>,
        media: Vec<Media>,
    },
    Deleted,
}

pub struct Message {
    pub peer: PeerKey,
    pub id: i32,
    pub evidence: Evidence,
    /// Canonical source state, excluding refreshable access capabilities and directory names.
    pub identity: Vec<u8>,
    pub state: State,
}

pub enum Input {
    Message(Message),
    Unresolved {
        peer: Option<PeerKey>,
        message_id: Option<i32>,
        evidence: Vec<u8>,
    },
    OutsideMessageArchive,
}

#[derive(Clone, Copy, Debug, Eq, PartialEq, Serialize)]
#[serde(rename_all = "snake_case")]
#[repr(i64)]
pub enum ConnectionState {
    Connecting = 1,
    Receiving = 2,
    Interrupted = 3,
}

#[derive(Clone, Copy, Debug, Serialize)]
pub struct CaptureStatus {
    pub connection: ConnectionState,
    pub known_gap: bool,
}

#[derive(Clone, Copy, Debug, Eq, PartialEq)]
#[repr(i64)]
pub enum Coverage {
    Unverified = 1,
    Interrupted = 2,
    Ambiguous = 3,
}

#[derive(Clone)]
pub struct LiveAuthority {
    pub(crate) scope: AccountScope,
    pub(crate) controls: Controls,
    pub(crate) control_revision: i64,
    pub(crate) process_epoch: std::sync::Arc<str>,
}

#[derive(Default)]
pub struct Resume {
    pub receipt: i64,
    pub position: Vec<u8>,
    pub protected_peers: Vec<u8>,
}

pub struct Migration {
    pub predecessor: PeerKey,
    pub successor: PeerKey,
    pub access: MigrationAccess,
}

pub enum MigrationAccess {
    Verified { name: String },
    Unverified,
}

pub struct LiveBatch {
    pub authority: LiveAuthority,
    pub previous: i64,
    pub delivery: [u8; 16],
    pub position: Vec<u8>,
    pub protected_peers: Vec<u8>,
    pub coverage: Option<Coverage>,
    pub inputs: Vec<Input>,
    pub migrations: Vec<Migration>,
}

#[derive(Clone, Copy, Debug, Eq, PartialEq)]
pub struct HistoryRequest {
    pub peer: PeerKey,
    pub before: i32,
    pub upper_bound: i32,
}

pub enum HistoryContinuation {
    More { before: i32, upper_bound: i32 },
    Complete { upper_bound: i32 },
}

pub struct HistoryPage {
    pub request: HistoryRequest,
    pub inputs: Vec<Input>,
    pub migrations: Vec<Migration>,
    pub continuation: HistoryContinuation,
}

#[derive(Clone, Copy, Debug, Eq, PartialEq)]
pub enum Intake {
    Committed(i64),
    AlreadyCommitted(i64),
}

#[derive(Clone, Copy, Debug, Eq, PartialEq)]
#[repr(i64)]
pub(crate) enum Projection {
    Current = 1,
    Historical = 2,
    Repeated = 3,
    Unresolved = 4,
}

pub(crate) fn project(
    current: Evidence,
    incoming: Evidence,
    origin: Origin,
    same_state: bool,
    deleted: bool,
    incoming_deleted: bool,
) -> Projection {
    use std::cmp::Ordering;

    if let (Evidence::Transition(old), Evidence::Transition(new)) = (current, incoming) {
        let (old_kind, old_id, old_pts) = old.stored();
        let (new_kind, new_id, new_pts) = new.stored();
        if (old_kind, old_id) == (new_kind, new_id) {
            return match new_pts.cmp(&old_pts) {
                Ordering::Less => Projection::Historical,
                Ordering::Equal if same_state => Projection::Repeated,
                Ordering::Equal => Projection::Unresolved,
                Ordering::Greater if deleted && !incoming_deleted => Projection::Unresolved,
                Ordering::Greater => Projection::Current,
            };
        }
    }

    match (current, incoming, origin) {
        (_, Evidence::Unordered, Origin::Backfill | Origin::Reconciliation) if same_state => {
            Projection::Repeated
        }
        (_, Evidence::Unordered, Origin::Backfill | Origin::Reconciliation) if deleted => {
            Projection::Historical
        }
        (Evidence::Unordered, Evidence::Transition(_), _) if !deleted || incoming_deleted => {
            Projection::Current
        }
        _ => Projection::Unresolved,
    }
}
