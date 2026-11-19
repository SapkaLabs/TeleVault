use std::{collections::BTreeMap, sync::Arc, time::Duration};

use tokio::sync::Mutex;

use crate::{
    access::{self, Grant},
    archive::{AccountId, Archive, ArchiveError},
};

use credentials::{Credentials, SecretIdentity};
use model::{
    AccountView, Control, LoginAction, Phase, Problem, Record, Registration, Secret, SetupView,
    now, valid_name, valid_phone,
};
use transport::{Ownership, Reply, Request, Transport, TransportFactory};

mod capture;
pub mod credentials;
mod discovery;
pub mod model;
mod session;
pub mod telegram;
pub mod transport;

#[cfg(test)]
pub(crate) mod tests;

const WORKSPACE: i64 = 1;
const MAX_ACCOUNTS: usize = 64;
const REQUEST_TIMEOUT: Duration = Duration::from_secs(35);

#[derive(Clone)]
pub struct Accounts {
    archive: Archive,
    credentials: Credentials,
    factory: Arc<dyn TransportFactory>,
    state: Arc<Mutex<State>>,
}

struct State {
    registration: Option<String>,
    mounted: Option<Registration>,
    entries: BTreeMap<AccountId, Entry>,
}

struct Entry {
    name: String,
    record: Record,
    transport: Option<Arc<dyn Transport>>,
    running: bool,
}

impl Entry {
    fn view(&self, id: AccountId) -> AccountView {
        AccountView {
            id,
            name: self.name.clone(),
            attempt: self.record.attempt.clone(),
            phase: self.record.phase.clone(),
            capture: None,
        }
    }
}

pub enum AccountError {
    InvalidInput,
    Conflict,
    NotFound,
    Unavailable,
    Archive(ArchiveError),
}

impl From<ArchiveError> for AccountError {
    fn from(error: ArchiveError) -> Self {
        Self::Archive(error)
    }
}

type Result<T> = std::result::Result<T, AccountError>;

impl Accounts {
    pub async fn open(
        archive: Archive,
        credentials: Credentials,
        factory: Arc<dyn TransportFactory>,
    ) -> std::result::Result<Self, ArchiveError> {
        let (registration, persisted) = archive.authorizations().await?;
        let mounted = registration.as_deref().and_then(|revision| {
            credentials
                .read::<Registration>(&registration_identity(revision))
                .ok()
                .flatten()
                .filter(Registration::validate)
        });
        let mut entries = BTreeMap::new();
        let mut restart = Vec::new();
        for saved in persisted {
            let id = saved.id;
            let mut record = saved.record;
            let previous_phase = record.phase.clone();
            let session = if record.phase.holds_session() {
                mounted
                    .as_ref()
                    .and_then(|registration_data| {
                        (record.registration.as_ref() == registration.as_ref())
                            .then_some(registration_data)
                    })
                    .zip(ownership(id, &record))
                    .and_then(|(registration_data, owner)| {
                        factory
                            .mount(credentials.clone(), owner, registration_data.clone(), false)
                            .ok()
                    })
            } else {
                None
            };

            let work = match (&record.phase, &session) {
                (Phase::Disconnected, _) => None,
                (Phase::Revoking { problem: None }, Some(_)) => Some(revoke(&record)),
                (Phase::Revoking { .. }, Some(_)) => None,
                (Phase::Revoking { .. }, None) => {
                    record.phase = Phase::Revoking {
                        problem: Some(Problem::RevocationUnconfirmed),
                    };
                    None
                }
                (_, None) => {
                    record.phase = Phase::Interrupted {
                        problem: Problem::FreshLoginRequired,
                    };
                    None
                }
                (Phase::Connected { paused }, Some(_)) => {
                    record.was_paused = *paused;
                    record.phase = Phase::Checking;
                    Some(Request::Verify)
                }
                (Phase::Checking, Some(_)) => Some(Request::Verify),
                (Phase::Requesting, Some(_)) => {
                    record.phase = Phase::Interrupted {
                        problem: Problem::OutcomeUnknown,
                    };
                    None
                }
                _ => None,
            };
            if record.phase != previous_phase {
                archive.save_authorization(id, &record, None).await?;
            }
            if let Some(work) = work.zip(session.as_ref()).map(|(request, session)| {
                Work::new(
                    id,
                    record.generation,
                    Arc::clone(session),
                    request,
                    previous_phase,
                )
            }) {
                restart.push(work);
            }
            let running = restart.last().is_some_and(|work| work.id == id);
            entries.insert(
                id,
                Entry {
                    record,
                    name: saved.name,
                    transport: session,
                    running,
                },
            );
        }
        let accounts = Self {
            archive,
            credentials,
            factory,
            state: Arc::new(Mutex::new(State {
                registration,
                mounted,
                entries,
            })),
        };
        for work in restart {
            accounts.schedule(work);
        }
        Ok(accounts)
    }

    pub async fn view(&self) -> SetupView {
        let mut view = {
            let state = self.state.lock().await;
            SetupView {
                registered: state.mounted.is_some(),
                registration_unavailable: state.registration.is_some() && state.mounted.is_none(),
                accounts: state
                    .entries
                    .iter()
                    .map(|(&id, entry)| entry.view(id))
                    .collect(),
            }
        };
        if let Ok(states) = self
            .archive
            .capture_status(crate::archive::WorkspaceId::LOCAL)
            .await
        {
            let by_account: BTreeMap<_, _> = states.into_iter().collect();
            for account in &mut view.accounts {
                if matches!(account.phase, Phase::Connected { paused: false }) {
                    account.capture = by_account.get(&account.id).copied();
                }
            }
        }
        view
    }

    pub async fn register(&self, grant: Grant, data: Registration) -> Result<()> {
        if !data.validate() {
            return Err(AccountError::InvalidInput);
        }
        let mut state = self.state.lock().await;
        let in_use = state.entries.values().any(|entry| {
            entry.record.phase.holds_session()
                && !(entry.transport.is_none()
                    && matches!(
                        entry.record.phase,
                        Phase::Interrupted {
                            problem: Problem::FreshLoginRequired
                        }
                    ))
        });
        if in_use {
            return Err(AccountError::Conflict);
        }
        let revision = random_id()?;
        let sealed = registration_identity(&revision);
        self.credentials
            .write(&sealed, &data)
            .map_err(|_| AccountError::Unavailable)?;
        if let Err(error) = self
            .archive
            .save_registration(grant, revision.clone())
            .await
        {
            let _ = self.credentials.remove(&sealed);
            return Err(error.into());
        }
        if let Some(old) = state.registration.replace(revision) {
            let _ = self.credentials.remove(&registration_identity(&old));
        }
        state.mounted = Some(data);
        Ok(())
    }

    pub async fn add(&self, grant: Grant, name: String) -> Result<AccountView> {
        if !valid_name(&name) {
            return Err(AccountError::InvalidInput);
        }
        let mut state = self.state.lock().await;
        if state.entries.len() >= MAX_ACCOUNTS {
            return Err(AccountError::Conflict);
        }
        let id = self
            .archive
            .create_telegram_account(grant, name.clone())
            .await?;
        let entry = Entry {
            name,
            record: Record::default(),
            transport: None,
            running: false,
        };
        let view = entry.view(id);
        state.entries.insert(id, entry);
        Ok(view)
    }

    pub async fn begin(&self, grant: Grant, id: AccountId, phone: Secret) -> Result<AccountView> {
        if !valid_phone(&phone) {
            return Err(AccountError::InvalidInput);
        }
        let mut state = self.state.lock().await;
        let registration = state.mounted.clone().ok_or(AccountError::Conflict)?;
        let revision = state.registration.clone().ok_or(AccountError::Conflict)?;
        let entry = state.entries.get_mut(&id).ok_or(AccountError::NotFound)?;
        let previous = entry.record.phase.clone();
        if entry.running
            || !matches!(
                previous,
                Phase::Disconnected
                    | Phase::Interrupted {
                        problem: Problem::FreshLoginRequired
                    }
            )
        {
            return Err(AccountError::Conflict);
        }

        let mut record = entry.record.clone();
        record.generation = record
            .generation
            .checked_add(1)
            .ok_or(AccountError::Unavailable)?;
        record.attempt = Some(random_id()?);
        record.registration = Some(revision);
        record.phase = Phase::Requesting;
        record.unconfirmed_login = true;
        let owner = ownership(id, &record).ok_or(AccountError::Unavailable)?;
        let client = self
            .factory
            .mount(self.credentials.clone(), owner, registration, true)
            .map_err(|_| AccountError::Unavailable)?;
        if let Err(error) = self
            .archive
            .save_authorization(id, &record, Some(grant))
            .await
        {
            client.retire();
            return Err(error.into());
        }
        if let Some(old) = entry.transport.replace(Arc::clone(&client)) {
            // The previous authorization has already been proven unusable.
            old.retire();
        }
        entry.record = record;
        entry.running = true;
        let view = entry.view(id);
        self.schedule(Work::new(
            id,
            entry.record.generation,
            client,
            Request::SendCode(phone),
            previous,
        ));
        Ok(view)
    }

    pub async fn advance(
        &self,
        grant: Grant,
        id: AccountId,
        attempt: &str,
        action: LoginAction,
    ) -> Result<AccountView> {
        let mut state = self.state.lock().await;
        let entry = state.entries.get_mut(&id).ok_or(AccountError::NotFound)?;
        if entry.record.attempt.as_deref() != Some(attempt) {
            return Err(AccountError::NotFound);
        }
        let previous = entry.record.phase.clone();
        if matches!(action, LoginAction::Cancel) {
            if matches!(
                previous,
                Phase::Connected { .. } | Phase::Disconnected | Phase::Revoking { .. }
            ) || (entry.record.telegram_user.is_some() && matches!(previous, Phase::Checking))
            {
                return Err(AccountError::Conflict);
            }
            return self.begin_revocation(id, entry, grant).await;
        }
        if entry.running || previous.waits_for_telegram() {
            return Err(AccountError::Conflict);
        }

        let request = match (action, &previous) {
            (LoginAction::Code { code }, Phase::Code { prompt, problem })
                if *problem != Some(Problem::CodeExpired)
                    && code.len() == prompt.digits
                    && code.bytes().all(|byte| byte.is_ascii_digit()) =>
            {
                Request::Code(code)
            }
            (LoginAction::Password { password }, Phase::Password { .. })
                if !password.is_empty() && password.len() <= 512 =>
            {
                Request::Password(password)
            }
            (LoginAction::Resend, Phase::Code { prompt, .. })
                if prompt.resend_at.is_some_and(|time| time <= now()) =>
            {
                Request::Resend
            }
            (
                LoginAction::RetrySend,
                Phase::Interrupted {
                    problem: Problem::Wait { .. },
                },
            ) => Request::RetrySend,
            (LoginAction::Code { .. }, Phase::Code { .. })
            | (LoginAction::Password { .. }, Phase::Password { .. }) => {
                return Err(AccountError::InvalidInput);
            }
            _ => return Err(AccountError::Conflict),
        };
        self.begin_request(id, entry, grant, request, Phase::Requesting)
            .await
    }

    pub async fn control(
        &self,
        grant: Grant,
        id: AccountId,
        control: Control,
    ) -> Result<AccountView> {
        let mut state = self.state.lock().await;
        let entry = state.entries.get_mut(&id).ok_or(AccountError::NotFound)?;
        let previous = entry.record.phase.clone();
        match (control, &previous) {
            (Control::Pause | Control::Resume, Phase::Connected { .. }) => {
                let paused = matches!(control, Control::Pause);
                let mut record = entry.record.clone();
                record.was_paused = paused;
                record.phase = Phase::Connected { paused };
                self.archive
                    .save_authorization(id, &record, Some(grant))
                    .await?;
                entry.record = record;
                Ok(entry.view(id))
            }
            (
                Control::Disconnect,
                Phase::Connected { .. } | Phase::Checking | Phase::Interrupted { .. },
            ) => self.begin_revocation(id, entry, grant).await,
            (Control::RetryRevocation, Phase::Revoking { .. })
                if !entry.running && !previous.waits_for_telegram() =>
            {
                self.begin_revocation(id, entry, grant).await
            }
            (
                Control::RetryVerification,
                Phase::Interrupted {
                    problem:
                        Problem::OutcomeUnknown | Problem::ServiceUnavailable | Problem::Wait { .. },
                },
            ) if !entry.running && !previous.waits_for_telegram() => {
                self.begin_request(id, entry, grant, Request::Verify, Phase::Checking)
                    .await
            }
            _ => Err(AccountError::Conflict),
        }
    }

    async fn begin_request(
        &self,
        id: AccountId,
        entry: &mut Entry,
        grant: Grant,
        request: Request,
        phase: Phase,
    ) -> Result<AccountView> {
        let previous = entry.record.phase.clone();
        let client = entry
            .transport
            .as_ref()
            .cloned()
            .ok_or(AccountError::Conflict)?;
        let mut record = entry.record.clone();
        if !matches!(request, Request::Verify) {
            record.unconfirmed_login = true;
        }
        record.phase = phase;
        self.archive
            .save_authorization(id, &record, Some(grant))
            .await?;
        entry.record = record;
        entry.running = true;
        self.schedule(Work::new(
            id,
            entry.record.generation,
            client,
            request,
            previous,
        ));
        Ok(entry.view(id))
    }

    async fn begin_revocation(
        &self,
        id: AccountId,
        entry: &mut Entry,
        grant: Grant,
    ) -> Result<AccountView> {
        let mut record = entry.record.clone();
        let transport = entry.transport.as_ref().cloned();
        record.phase = Phase::Revoking {
            problem: if transport.is_none() {
                Some(Problem::RevocationUnconfirmed)
            } else {
                None
            },
        };
        self.archive
            .save_authorization(id, &record, Some(grant))
            .await?;
        entry.record = record;
        if !entry.running
            && let Some(client) = transport
        {
            entry.running = true;
            self.schedule(Work::new(
                id,
                entry.record.generation,
                client,
                revoke(&entry.record),
                entry.record.phase.clone(),
            ));
        }
        Ok(entry.view(id))
    }

    fn schedule(&self, work: Work) {
        let accounts = self.clone();
        tokio::spawn(async move {
            let mut pending = Some(work);
            while let Some(work) = pending {
                let completion = work.run().await;
                pending = accounts.finish(completion).await;
            }
        });
    }

    async fn finish(&self, completed: Completion) -> Option<Work> {
        let Completion {
            id,
            generation,
            client,
            previous,
            kind,
            mut result,
        } = completed;
        let mut state = self.state.lock().await;
        let duplicate = if let Ok(Reply::Authorized(user)) = &result {
            state
                .entries
                .iter()
                .any(|(&other, entry)| other != id && entry.record.telegram_user == Some(*user))
        } else {
            false
        };
        let entry = state.entries.get_mut(&id)?;
        if entry.record.generation != generation || !entry.running {
            return None;
        }

        let mut record = entry.record.clone();
        if kind == WorkKind::Verify
            && record.unconfirmed_login
            && matches!(result, Err(Problem::FreshLoginRequired))
        {
            result = Err(Problem::OutcomeUnknown);
        }
        if kind == WorkKind::Login {
            record.unconfirmed_login = matches!(
                result,
                Err(Problem::OutcomeUnknown | Problem::IdentityMismatch)
            );
        } else if matches!(result, Ok(Reply::Authorized(_) | Reply::Revoked)) {
            record.unconfirmed_login = false;
        }

        if matches!(record.phase, Phase::Revoking { .. }) && kind != WorkKind::Revoke {
            if self
                .archive
                .save_authorization(id, &record, None)
                .await
                .is_ok()
            {
                entry.record = record;
            }
            return Some(Work::new(
                id,
                generation,
                client,
                revoke(&entry.record),
                entry.record.phase.clone(),
            ));
        }
        record.phase = match result {
            Ok(Reply::Authorized(user))
                if duplicate
                    || record
                        .telegram_user
                        .is_some_and(|expected| expected != user) =>
            {
                let phase = Phase::Revoking {
                    problem: Some(Problem::IdentityMismatch),
                };
                record.phase = phase.clone();
                if self
                    .archive
                    .save_authorization(id, &record, None)
                    .await
                    .is_ok()
                {
                    entry.record = record;
                    return Some(Work::new(
                        id,
                        generation,
                        client,
                        revoke(&entry.record),
                        phase,
                    ));
                }
                entry.running = false;
                entry.record.phase = Phase::Interrupted {
                    problem: Problem::OutcomeUnknown,
                };
                return None;
            }
            Ok(Reply::Authorized(user)) => {
                record.telegram_user = Some(user);
                Phase::Connected {
                    paused: record.was_paused,
                }
            }
            Ok(Reply::Code(prompt)) => Phase::Code {
                prompt,
                problem: None,
            },
            Ok(Reply::Password) => Phase::Password { problem: None },
            Ok(Reply::Revoked) => {
                record.attempt = None;
                record.registration = None;
                if matches!(
                    previous,
                    Phase::Revoking {
                        problem: Some(Problem::IdentityMismatch)
                    }
                ) {
                    Phase::Interrupted {
                        problem: Problem::FreshLoginRequired,
                    }
                } else {
                    Phase::Disconnected
                }
            }
            Err(problem) => failure_phase(kind, previous, problem),
        };
        entry.running = false;
        if self
            .archive
            .save_authorization(id, &record, None)
            .await
            .is_err()
        {
            entry.record.phase = if kind == WorkKind::Revoke {
                Phase::Revoking {
                    problem: Some(Problem::RevocationUnconfirmed),
                }
            } else {
                Phase::Interrupted {
                    problem: Problem::OutcomeUnknown,
                }
            };
            return None;
        }

        let retired = record.registration.is_none()
            || matches!(
                record.phase,
                Phase::Interrupted {
                    problem: Problem::FreshLoginRequired
                }
            );
        entry.record = record;
        if retired {
            client.retire();
            entry.transport = None;
        }
        None
    }
}

fn failure_phase(kind: WorkKind, previous: Phase, problem: Problem) -> Phase {
    if kind == WorkKind::Revoke {
        return Phase::Revoking {
            problem: Some(match problem {
                wait @ Problem::Wait { .. } => wait,
                _ => Problem::RevocationUnconfirmed,
            }),
        };
    }
    match (previous, problem) {
        (
            Phase::Code { prompt, .. },
            Problem::InvalidCode | Problem::CodeExpired | Problem::Wait { .. },
        ) => Phase::Code {
            prompt,
            problem: Some(problem),
        },
        (Phase::Password { .. }, Problem::WrongPassword | Problem::Wait { .. }) => {
            Phase::Password {
                problem: Some(problem),
            }
        }
        (_, problem) => Phase::Interrupted { problem },
    }
}

#[derive(Clone, Copy, PartialEq, Eq)]
enum WorkKind {
    Login,
    Verify,
    Revoke,
}

struct Work {
    id: AccountId,
    generation: i64,
    client: Arc<dyn Transport>,
    request: Request,
    previous: Phase,
}

impl Work {
    fn new(
        id: AccountId,
        generation: i64,
        client: Arc<dyn Transport>,
        request: Request,
        previous: Phase,
    ) -> Self {
        Self {
            id,
            generation,
            client,
            request,
            previous,
        }
    }

    async fn run(self) -> Completion {
        let kind = match self.request {
            Request::Revoke { .. } => WorkKind::Revoke,
            Request::Verify => WorkKind::Verify,
            _ => WorkKind::Login,
        };
        let result = tokio::time::timeout(REQUEST_TIMEOUT, self.client.run(self.request))
            .await
            .unwrap_or(Err(Problem::OutcomeUnknown));
        Completion {
            id: self.id,
            generation: self.generation,
            client: self.client,
            previous: self.previous,
            kind,
            result,
        }
    }
}

struct Completion {
    id: AccountId,
    generation: i64,
    client: Arc<dyn Transport>,
    previous: Phase,
    kind: WorkKind,
    result: std::result::Result<Reply, Problem>,
}

fn random_id() -> Result<String> {
    access::random::<16>()
        .map(hex::encode)
        .map_err(|_| AccountError::Unavailable)
}

fn revoke(record: &Record) -> Request {
    Request::Revoke {
        unconfirmed_login: record.unconfirmed_login,
    }
}

fn registration_identity(revision: &str) -> SecretIdentity {
    SecretIdentity::Registration {
        workspace: WORKSPACE,
        revision: revision.into(),
    }
}

fn ownership(account: AccountId, record: &Record) -> Option<Ownership> {
    let registration = record.registration.clone()?;
    let attempt = record.attempt.clone()?;
    let session = SecretIdentity::Session {
        workspace: WORKSPACE,
        account: account.0,
        generation: record.generation,
        registration: registration.clone(),
        attempt: attempt.clone(),
    };
    let challenge = SecretIdentity::Challenge {
        workspace: WORKSPACE,
        account: account.0,
        generation: record.generation,
        registration,
        attempt,
    };
    Some(Ownership { session, challenge })
}
