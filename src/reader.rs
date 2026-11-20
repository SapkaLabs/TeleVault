use serde::{Deserialize, Serialize};

use crate::archive::{AccountId, Chat, ChatId};

#[derive(Clone, Copy, Debug, Deserialize, Eq, PartialEq, Serialize)]
#[serde(transparent)]
pub struct SourceMessage(pub i64);

#[derive(Clone, Copy, Debug, Deserialize, Eq, PartialEq, Serialize)]
#[serde(deny_unknown_fields)]
pub struct Anchor {
    pub chat: ChatId,
    pub message: SourceMessage,
}

#[derive(Clone, Copy, Debug, Deserialize, Eq, PartialEq)]
#[serde(tag = "page", rename_all = "snake_case", deny_unknown_fields)]
pub enum TimelineQuery {
    Latest,
    Before { anchor: Anchor },
    After { anchor: Anchor },
    Around { anchor: Anchor },
}

#[derive(Serialize)]
pub struct ReaderChat {
    #[serde(flatten)]
    pub summary: Chat,
    pub preview: Option<String>,
    pub source_time: Option<i64>,
}

#[derive(Serialize)]
pub struct ReaderAccount {
    pub id: AccountId,
    pub name: String,
}

#[derive(Serialize)]
pub struct ReaderMessage {
    pub anchor: Anchor,
    pub observation: i64,
    pub text: Option<String>,
    pub sent_at: Option<i64>,
    pub edited_at: Option<i64>,
    pub observed_at: Option<i64>,
    pub sender: Option<String>,
    pub outgoing: Option<bool>,
    pub reply_to: Option<SourceMessage>,
    pub deleted: bool,
    pub revisions: i64,
    pub media: Vec<ReaderMedia>,
}

#[derive(Serialize)]
pub struct Timeline {
    pub account: AccountId,
    pub chat: ChatId,
    pub summary: Chat,
    pub rows: Vec<ReaderMessage>,
    pub older: bool,
    pub newer: bool,
    pub newest: Option<Anchor>,
    pub migration: Option<crate::archive::MigrationView>,
}

#[derive(Clone, Copy, Debug, Serialize)]
#[serde(rename_all = "snake_case")]
pub enum Availability {
    Pending,
    Downloading,
    Waiting,
    Paused,
    Repair,
    Unavailable,
    Available,
}

#[derive(Serialize)]
pub struct ReaderMedia {
    pub id: i64,
    pub name: Option<String>,
    pub preview: Option<&'static str>,
    pub state: Availability,
}

#[derive(Serialize)]
pub struct SharedMedia {
    pub groups: Vec<SharedMediaGroup>,
    pub next: Option<i64>,
}

#[derive(Serialize)]
pub struct SharedMediaGroup {
    pub anchor: Anchor,
    pub observation: i64,
    pub media: Vec<ReaderMedia>,
}

#[derive(Serialize)]
pub struct Revision {
    pub id: i64,
    pub text: Option<String>,
    pub sent_at: Option<i64>,
    pub edited_at: Option<i64>,
    pub seen_at: Option<i64>,
    pub sender: Option<String>,
    pub provenance: Provenance,
    pub resolution: Resolution,
    pub deleted: bool,
    pub media: Vec<ReaderMedia>,
}

#[derive(Clone, Copy, Debug, Serialize)]
#[serde(rename_all = "snake_case")]
pub enum Provenance {
    Live,
    Backfill,
    Reconciliation,
    Legacy,
}

#[derive(Clone, Copy, Debug, Serialize)]
#[serde(rename_all = "snake_case")]
pub enum Resolution {
    Confirmed,
    Historical,
    Unresolved,
}

#[derive(Serialize)]
pub struct History {
    pub account: AccountId,
    pub anchor: Anchor,
    pub revisions: Vec<Revision>,
    pub next: Option<i64>,
}

#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
pub struct SearchQuery {
    pub text: String,
    pub chat: Option<ChatId>,
    pub after: Option<i64>,
    pub chat_after: Option<ChatId>,
}

#[derive(Serialize)]
pub struct SearchHit {
    pub key: i64,
    pub anchor: Anchor,
    pub observation: i64,
    pub chat_name: String,
    pub text: String,
    pub sent_at: Option<i64>,
    pub deleted: bool,
}

#[derive(Serialize)]
pub struct ChatHit {
    pub id: ChatId,
    pub name: String,
}

#[derive(Serialize)]
pub struct SearchResult {
    pub account: AccountId,
    pub chats: Vec<ChatHit>,
    pub messages: Vec<SearchHit>,
    pub message_count: i64,
    pub chat_count: i64,
    pub chat_next: Option<ChatId>,
    pub next: Option<i64>,
}

#[derive(Clone, Copy, Debug, Default, Deserialize, Eq, PartialEq, Serialize)]
#[serde(rename_all = "snake_case")]
#[repr(i64)]
pub enum Theme {
    #[default]
    System = 1,
    Light = 2,
    Dark = 3,
}

#[derive(Serialize)]
pub struct Preferences {
    pub account: Option<AccountId>,
    pub chat: Option<ChatId>,
    pub missing_target: bool,
    pub theme: Theme,
    pub theme_revision: i64,
}

#[derive(Deserialize)]
#[serde(tag = "kind", rename_all = "snake_case", deny_unknown_fields)]
pub enum PreferenceChange {
    Location {
        account: AccountId,
        chat: Option<ChatId>,
    },
    Theme {
        theme: Theme,
        expected_revision: i64,
    },
}
