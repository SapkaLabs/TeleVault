use serde::{Deserialize, Serialize};

#[derive(Clone, Copy, Debug, Deserialize, Eq, Hash, PartialEq, Serialize)]
#[serde(rename_all = "snake_case")]
#[repr(i64)]
pub enum PeerKind {
    Person = 1,
    Group = 2,
    Channel = 3,
}

impl PeerKind {
    pub(crate) fn from_db(value: i64) -> rusqlite::Result<Self> {
        match value {
            1 => Ok(Self::Person),
            2 => Ok(Self::Group),
            3 => Ok(Self::Channel),
            _ => Err(rusqlite::Error::IntegralValueOutOfRange(0, value)),
        }
    }
}

#[derive(Clone, Copy, Debug, Eq, Hash, PartialEq)]
pub struct PeerKey {
    pub kind: PeerKind,
    pub id: i64,
}

pub struct DiscoveredChat {
    pub key: PeerKey,
    pub name: String,
}

pub struct DiscoveryPage {
    pub chats: Vec<DiscoveredChat>,
    pub more: bool,
}

#[derive(Clone, Copy, Debug, Default, Serialize, PartialEq, Eq)]
pub struct Revisions {
    pub desired: i64,
    pub applied: i64,
}

#[derive(Clone, Copy, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct SelectionEdit {
    pub chat: crate::archive::ChatId,
    pub selected: bool,
}
#[derive(Serialize)]
pub struct Catalog {
    pub revisions: Revisions,
    pub chats: Vec<crate::archive::Chat>,
    pub next: Option<crate::archive::ChatId>,
}
