use serde::{Deserialize, Serialize};
use std::time::{SystemTime, UNIX_EPOCH};
use zeroize::Zeroizing;

use crate::archive::AccountId;

pub type Secret = Zeroizing<String>;

#[derive(Clone, Deserialize, Serialize)]
#[serde(deny_unknown_fields)]
pub struct Registration {
    pub api_id: i32,
    pub api_hash: Secret,
}

impl Registration {
    pub fn validate(&self) -> bool {
        self.api_id > 0
            && self.api_hash.len() == 32
            && self.api_hash.bytes().all(|byte| byte.is_ascii_hexdigit())
    }
}

#[derive(Clone, Copy, Debug, Deserialize, Serialize, PartialEq, Eq)]
#[serde(rename_all = "snake_case")]
pub enum Delivery {
    Telegram,
    Sms,
    Call,
}

#[derive(Clone, Copy, Debug, Deserialize, Serialize, PartialEq, Eq)]
#[serde(rename_all = "snake_case", tag = "kind")]
pub enum Problem {
    InvalidCode,
    CodeExpired,
    WrongPassword,
    UnsupportedChallenge,
    ServiceUnavailable,
    OutcomeUnknown,
    FreshLoginRequired,
    IdentityMismatch,
    RevocationUnconfirmed,
    Wait { retry_at: u64 },
}

#[derive(Clone, Debug, Deserialize, Serialize, PartialEq, Eq)]
pub struct CodePrompt {
    pub delivery: Delivery,
    pub digits: usize,
    pub next_delivery: Option<Delivery>,
    pub resend_at: Option<u64>,
}

#[derive(Clone, Debug, Deserialize, Serialize, PartialEq, Eq)]
#[serde(rename_all = "snake_case", tag = "kind")]
pub enum Phase {
    Disconnected,
    Requesting,
    Code {
        prompt: CodePrompt,
        problem: Option<Problem>,
    },
    Password {
        problem: Option<Problem>,
    },
    Checking,
    Connected {
        paused: bool,
    },
    Interrupted {
        problem: Problem,
    },
    Revoking {
        problem: Option<Problem>,
    },
}

impl Phase {
    pub fn holds_session(&self) -> bool {
        !matches!(self, Phase::Disconnected)
    }

    pub fn waits_for_telegram(&self) -> bool {
        match self {
            Phase::Code {
                problem: Some(Problem::Wait { retry_at }),
                ..
            }
            | Phase::Password {
                problem: Some(Problem::Wait { retry_at }),
            }
            | Phase::Interrupted {
                problem: Problem::Wait { retry_at },
            }
            | Phase::Revoking {
                problem: Some(Problem::Wait { retry_at }),
            } => *retry_at > now(),
            _ => false,
        }
    }
}

#[derive(Clone, Debug, Deserialize, Serialize)]
pub struct Record {
    pub generation: i64,
    pub attempt: Option<String>,
    pub registration: Option<String>,
    pub telegram_user: Option<i64>,
    // Retain the previous capture pause while a restart verifies the same identity.
    pub was_paused: bool,
    #[serde(default)]
    pub unconfirmed_login: bool,
    pub phase: Phase,
}

impl Default for Record {
    fn default() -> Self {
        Self {
            generation: 0,
            attempt: None,
            registration: None,
            telegram_user: None,
            was_paused: false,
            unconfirmed_login: false,
            phase: Phase::Disconnected,
        }
    }
}

#[derive(Clone, Serialize)]
pub struct AccountView {
    pub id: AccountId,
    pub name: String,
    pub attempt: Option<String>,
    pub phase: Phase,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub capture: Option<crate::capture::CaptureStatus>,
}

#[derive(Serialize)]
pub struct SetupView {
    pub registered: bool,
    pub registration_unavailable: bool,
    pub accounts: Vec<AccountView>,
}

#[derive(Deserialize)]
#[serde(rename_all = "snake_case", tag = "kind", deny_unknown_fields)]
pub enum LoginAction {
    Code { code: Secret },
    Password { password: Secret },
    RetrySend,
    Resend,
    Cancel,
}

#[derive(Clone, Copy, Deserialize)]
#[serde(rename_all = "snake_case")]
pub enum Control {
    Pause,
    Resume,
    Disconnect,
    RetryRevocation,
    RetryVerification,
}

pub fn now() -> u64 {
    SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .unwrap_or_default()
        .as_secs()
}

pub fn valid_name(name: &str) -> bool {
    name == name.trim()
        && !name.is_empty()
        && name.len() <= 96
        && !name.chars().any(char::is_control)
}

pub fn valid_phone(phone: &str) -> bool {
    phone.strip_prefix('+').is_some_and(|digits| {
        (7..=15).contains(&digits.len())
            && !digits.starts_with('0')
            && digits.bytes().all(|b| b.is_ascii_digit())
    })
}
