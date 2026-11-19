use std::{io, sync::Arc};

use grammers_client::{Client, client::DialogIter};
use grammers_crypto::two_factor_auth::{calculate_2fa, check_p_and_g};
use grammers_mtsender::{InvocationError, SenderPool, SenderPoolHandle};
use grammers_session::{
    Session,
    types::{PeerAuth, PeerInfo},
};
use grammers_tl_types as tl;
use num_bigint::BigUint;
use serde::{Deserialize, Serialize};
use tokio::task::JoinHandle;
use zeroize::{Zeroize, Zeroizing};

use super::{
    credentials::{Credentials, SecretIdentity},
    model::{CodePrompt, Delivery, Problem, Registration, Secret, now},
    session::ProtectedSession,
    transport::{Ownership, RemoteResult, Reply, Request, Transport, TransportFactory},
};
use crate::{
    access,
    policy::{DiscoveredChat, DiscoveryPage, PeerKey, PeerKind},
};

mod capture;
mod intake;
mod media;
mod migration;

pub struct Telegram;

impl TransportFactory for Telegram {
    fn supports_capture(&self) -> bool {
        true
    }

    fn mount(
        &self,
        credentials: Credentials,
        ownership: Ownership,
        registration: Registration,
        create: bool,
    ) -> io::Result<Arc<dyn Transport>> {
        let session = Arc::new(ProtectedSession::mount(
            credentials.clone(),
            ownership.session.clone(),
            create,
        )?);
        let pool = SenderPool::new(Arc::clone(&session), registration.api_id);
        let handle = pool.handle.thin.clone();
        let feed = capture::Feed {
            source: tokio::sync::Mutex::new(pool.updates),
            session: Arc::clone(&pool.handle.session),
            codec: intake::IntakeCodec::new(credentials.clone(), &ownership.session)?,
        };
        let client = Client::new(pool.handle);
        let runner = tokio::spawn(pool.runner.run());
        Ok(Arc::new(TelegramAccount {
            client,
            handle,
            session,
            runner,
            web_file_dc: tokio::sync::OnceCell::new(),
            feed,
            dialogs: tokio::sync::Mutex::new(None),
            credentials,
            challenge: ownership.challenge,
            registration,
        }))
    }
}

#[derive(Serialize, Deserialize)]
struct CodeSecret {
    phone: Secret,
    hash: Option<Secret>,
}

struct TelegramAccount {
    client: Client,
    handle: SenderPoolHandle,
    session: Arc<ProtectedSession>,
    runner: JoinHandle<()>,
    web_file_dc: tokio::sync::OnceCell<i32>,
    feed: capture::Feed,
    dialogs: tokio::sync::Mutex<Option<DialogIter>>,
    credentials: Credentials,
    challenge: SecretIdentity,
    registration: Registration,
}

impl Transport for TelegramAccount {
    fn media<'a>(
        &'a self,
        source: &'a crate::media::MediaSource,
        offset: u64,
        variant: Option<crate::media::BlobDigest>,
    ) -> super::transport::MediaResult<'a> {
        Box::pin(self.media_chunk(source, offset, variant))
    }

    fn capture(
        &self,
        archive: crate::archive::Archive,
        authority: crate::capture::LiveAuthority,
        resume: crate::capture::Resume,
    ) -> super::transport::CaptureResult<'_> {
        Box::pin(self.capture_messages(archive, authority, resume))
    }

    fn history(
        &self,
        request: crate::capture::HistoryRequest,
    ) -> super::transport::HistoryResult<'_> {
        Box::pin(self.read_history(request))
    }

    fn discover(&self, restart: bool) -> super::transport::DiscoveryResult<'_> {
        Box::pin(async move {
            let mut cursor = self
                .dialogs
                .try_lock()
                .map_err(|_| Problem::ServiceUnavailable)?;
            if restart {
                *cursor = Some(self.client.iter_dialogs());
            }
            let Some(iter) = cursor.as_mut() else {
                return Ok(DiscoveryPage {
                    chats: Vec::new(),
                    more: false,
                });
            };

            let mut chats = Vec::with_capacity(64);
            for _ in 0..64 {
                let Some(dialog) = iter.next().await.map_err(problem)? else {
                    *cursor = None;
                    return Ok(DiscoveryPage { chats, more: false });
                };
                let peer = dialog.peer();
                let source = peer.id();
                let Some(id) = source.bare_id().filter(|&value| value > 0) else {
                    continue;
                };
                use grammers_session::types::PeerKind as Kind;
                let (kind, fallback) = match source.kind() {
                    Kind::User => (PeerKind::Person, "Telegram person"),
                    Kind::Chat => (PeerKind::Group, "Telegram group"),
                    Kind::Channel => (PeerKind::Channel, "Telegram channel"),
                };
                let name: String = peer
                    .name()
                    .filter(|value| !value.trim().is_empty())
                    .unwrap_or(fallback)
                    .chars()
                    .take(256)
                    .collect();
                chats.push(DiscoveredChat {
                    key: PeerKey { kind, id },
                    name,
                });
            }
            Ok(DiscoveryPage { chats, more: true })
        })
    }
    fn run(&self, request: Request) -> RemoteResult<'_> {
        Box::pin(async move {
            match request {
                Request::SendCode(phone) => self.send(phone).await,
                Request::RetrySend => {
                    let saved = self.code_secret()?;
                    self.send(saved.phone).await
                }
                Request::Resend => self.resend().await,
                Request::Code(code) => self.sign_in(code).await,
                Request::Password(password) => self.check_password(password).await,
                Request::Verify => self.verify(None).await,
                Request::Revoke { unconfirmed_login } => self.revoke(unconfirmed_login).await,
            }
        })
    }

    fn retire(&self) {
        self.runner.abort();
        self.session.forget();
        let _ = self.credentials.remove(&self.challenge);
    }
}

impl Drop for TelegramAccount {
    fn drop(&mut self) {
        self.runner.abort();
    }
}

impl TelegramAccount {
    fn code_secret(&self) -> Result<CodeSecret, Problem> {
        self.credentials
            .read(&self.challenge)
            .map_err(|_| Problem::ServiceUnavailable)?
            .ok_or(Problem::FreshLoginRequired)
    }

    async fn send(&self, phone: Secret) -> Result<Reply, Problem> {
        let mut secret = CodeSecret { phone, hash: None };
        self.credentials
            .write(&self.challenge, &secret)
            .map_err(|_| Problem::ServiceUnavailable)?;

        let mut request = tl::functions::auth::SendCode {
            phone_number: secret.phone.to_string(),
            api_id: self.registration.api_id,
            api_hash: self.registration.api_hash.to_string(),
            settings: tl::types::CodeSettings {
                allow_flashcall: false,
                current_number: false,
                allow_app_hash: false,
                allow_missed_call: false,
                allow_firebase: false,
                logout_tokens: None,
                token: None,
                app_sandbox: None,
                unknown_number: false,
            }
            .into(),
        };
        let response = self.send_with_migration(&request).await;
        request.phone_number.zeroize();
        request.api_hash.zeroize();
        self.sent(&mut secret, response.map_err(problem)?).await
    }

    async fn send_with_migration(
        &self,
        request: &tl::functions::auth::SendCode,
    ) -> Result<tl::enums::auth::SentCode, InvocationError> {
        match self.client.invoke(request).await {
            Err(InvocationError::Rpc(ref rpc))
                if rpc.is("PHONE_MIGRATE")
                    || rpc.is("NETWORK_MIGRATE")
                    || rpc.is("USER_MIGRATE") =>
            {
                let previous = self.session.home_dc_id().map_err(session_fault)?;
                let target = rpc
                    .value
                    .and_then(|id| i32::try_from(id).ok())
                    .filter(|&id| id > 0 && id != previous)
                    .ok_or(InvocationError::InvalidDc)?;
                if self
                    .session
                    .dc_option(target)
                    .map_err(session_fault)?
                    .is_none()
                {
                    return Err(InvocationError::InvalidDc);
                }
                self.session
                    .set_home_dc_id(target)
                    .await
                    .map_err(session_fault)?;
                self.handle.disconnect_from_dc(previous);
                self.client.invoke(request).await
            }
            result => result,
        }
    }

    async fn resend(&self) -> Result<Reply, Problem> {
        let mut secret = self.code_secret()?;
        let mut request = tl::functions::auth::ResendCode {
            phone_number: secret.phone.to_string(),
            phone_code_hash: secret
                .hash
                .as_ref()
                .ok_or(Problem::FreshLoginRequired)?
                .to_string(),
            reason: None,
        };
        let response = self.client.invoke(&request).await;
        request.phone_number.zeroize();
        request.phone_code_hash.zeroize();
        self.sent(&mut secret, response.map_err(problem)?).await
    }

    async fn sent(
        &self,
        secret: &mut CodeSecret,
        response: tl::enums::auth::SentCode,
    ) -> Result<Reply, Problem> {
        use tl::enums::auth::SentCode;
        match response {
            SentCode::Code(code) => {
                secret.hash = Some(Zeroizing::new(code.phone_code_hash));
                self.credentials
                    .write(&self.challenge, secret)
                    .map_err(|_| Problem::OutcomeUnknown)?;
                Ok(Reply::Code(code_prompt(
                    code.r#type,
                    code.next_type,
                    code.timeout,
                )?))
            }
            SentCode::Success(success) => self.authorized(success.authorization).await,
            SentCode::PaymentRequired(payment) => {
                secret.hash = Some(Zeroizing::new(payment.phone_code_hash));
                self.credentials
                    .write(&self.challenge, secret)
                    .map_err(|_| Problem::OutcomeUnknown)?;
                Err(Problem::UnsupportedChallenge)
            }
        }
    }

    async fn sign_in(&self, code: Secret) -> Result<Reply, Problem> {
        let secret = self.code_secret()?;
        let mut request = tl::functions::auth::SignIn {
            phone_number: secret.phone.to_string(),
            phone_code_hash: secret
                .hash
                .as_ref()
                .ok_or(Problem::FreshLoginRequired)?
                .to_string(),
            phone_code: Some(code.to_string()),
            email_verification: None,
        };
        let response = self.client.invoke(&request).await;
        request.phone_number.zeroize();
        request.phone_code_hash.zeroize();
        request.phone_code.zeroize();
        match response {
            Err(error) if error.is("SESSION_PASSWORD_NEEDED") => Ok(Reply::Password),
            Ok(response) => self.authorized(response).await,
            Err(error) => Err(problem(error)),
        }
    }

    async fn check_password(&self, password: Secret) -> Result<Reply, Problem> {
        let tl::enums::account::Password::Password(parameters) = self
            .client
            .invoke(&tl::functions::account::GetPassword {})
            .await
            .map_err(problem)?;
        let proof = tokio::task::spawn_blocking(move || password_proof(parameters, password))
            .await
            .map_err(|_| Problem::ServiceUnavailable)??;
        self.authorized(self.client.invoke(&proof).await.map_err(problem)?)
            .await
    }

    async fn authorized(&self, response: tl::enums::auth::Authorization) -> Result<Reply, Problem> {
        match response {
            tl::enums::auth::Authorization::Authorization(value) => {
                if let tl::enums::User::User(user) = value.user {
                    self.verify(Some(user.id)).await
                } else {
                    Err(Problem::IdentityMismatch)
                }
            }
            tl::enums::auth::Authorization::SignUpRequired(_) => Err(Problem::UnsupportedChallenge),
        }
    }

    async fn verify(&self, expected: Option<i64>) -> Result<Reply, Problem> {
        let mut users = self
            .client
            .invoke(&tl::functions::users::GetUsers {
                id: vec![tl::enums::InputUser::UserSelf],
            })
            .await
            .map_err(problem)?;
        if users.len() != 1 {
            return Err(Problem::IdentityMismatch);
        }
        let Some(tl::enums::User::User(user)) = users.pop() else {
            return Err(Problem::IdentityMismatch);
        };
        if !user.is_self
            || user.bot
            || user.deleted
            || user.id <= 0
            || expected.is_some_and(|id| id != user.id)
        {
            return Err(Problem::IdentityMismatch);
        }
        self.session
            .cache_peer(PeerInfo::User {
                id: user.id,
                auth: user.access_hash.map(PeerAuth::from_hash),
                is_self: Some(true),
                bot: Some(false),
            })
            .await
            .map_err(|_| Problem::OutcomeUnknown)?;
        // Challenge data is useful for pending login/cancellation only.
        self.credentials
            .remove(&self.challenge)
            .map_err(|_| Problem::OutcomeUnknown)?;
        Ok(Reply::Authorized(user.id))
    }

    async fn revoke(&self, unconfirmed_login: bool) -> Result<Reply, Problem> {
        if let Some(CodeSecret {
            phone,
            hash: Some(hash),
        }) = self
            .credentials
            .read(&self.challenge)
            .map_err(|_| Problem::RevocationUnconfirmed)?
        {
            let mut request = tl::functions::auth::CancelCode {
                phone_number: phone.to_string(),
                phone_code_hash: hash.to_string(),
            };
            let result = self.client.invoke(&request).await;
            request.phone_number.zeroize();
            request.phone_code_hash.zeroize();
            let confirmed_challenge = matches!(result, Ok(true));
            let cancelled = match result {
                Ok(value) => value,
                Err(error) => error.is("PHONE_CODE_EXPIRED") || error.is("PHONE_CODE_HASH_INVALID"),
            };
            // A valid authorization may have arrived after cancellation. Try logout even if cancel failed.
            match self.client.sign_out().await {
                Ok(_) => return Ok(Reply::Revoked),
                Err(error)
                    if already_invalid(&error)
                        && (confirmed_challenge || (!unconfirmed_login && cancelled)) =>
                {
                    return Ok(Reply::Revoked);
                }
                Err(error) if !already_invalid(&error) => return Err(revocation_problem(error)),
                Err(_) => return Err(Problem::RevocationUnconfirmed),
            }
        }
        match self.client.sign_out().await {
            Ok(_) => Ok(Reply::Revoked),
            Err(error) if already_invalid(&error) && !unconfirmed_login => Ok(Reply::Revoked),
            Err(error) => Err(revocation_problem(error)),
        }
    }
}

fn session_fault(error: io::Error) -> InvocationError {
    InvocationError::Session(Box::new(error))
}

fn code_prompt(
    current: tl::enums::auth::SentCodeType,
    next: Option<tl::enums::auth::CodeType>,
    timeout: Option<i32>,
) -> Result<CodePrompt, Problem> {
    use tl::enums::auth::{CodeType, SentCodeType};
    let (delivery, length) = match current {
        SentCodeType::App(code) => (Delivery::Telegram, code.length),
        SentCodeType::Sms(code) => (Delivery::Sms, code.length),
        SentCodeType::Call(code) => (Delivery::Call, code.length),
        _ => return Err(Problem::UnsupportedChallenge),
    };
    let digits = usize::try_from(length)
        .ok()
        .filter(|len| (1..=12).contains(len))
        .ok_or(Problem::UnsupportedChallenge)?;
    let next_delivery = match next {
        Some(CodeType::Sms) => Some(Delivery::Sms),
        Some(CodeType::Call) => Some(Delivery::Call),
        _ => None,
    };
    let resend_at = next_delivery
        .and_then(|_| timeout.and_then(|seconds| u64::try_from(seconds).ok()))
        .map(|seconds| now().saturating_add(seconds));
    Ok(CodePrompt {
        delivery,
        digits,
        next_delivery,
        resend_at,
    })
}

fn password_proof(
    parameters: tl::types::account::Password,
    password: Secret,
) -> Result<tl::functions::auth::CheckPassword, Problem> {
    use tl::enums::PasswordKdfAlgo::Sha256Sha256Pbkdf2Hmacsha512iter100000Sha256ModPow;
    let (Some(Sha256Sha256Pbkdf2Hmacsha512iter100000Sha256ModPow(algo)), Some(public_b), Some(id)) =
        (parameters.current_algo, parameters.srp_b, parameters.srp_id)
    else {
        return Err(Problem::UnsupportedChallenge);
    };
    if algo.p.len() != 256
        || algo.p[0] < 128
        || algo.salt1.len() > 256
        || algo.salt2.len() > 256
        || !public_value(&public_b, &algo.p)
        || !check_p_and_g(&algo.p, &algo.g)
    {
        return Err(Problem::UnsupportedChallenge);
    }

    let nonce = access::random::<256>().map_err(|_| Problem::ServiceUnavailable)?;
    let (mut proof, mut public_a) = calculate_2fa(
        &algo.salt1,
        &algo.salt2,
        &algo.p,
        &algo.g,
        public_b,
        nonce.to_vec(),
        password.as_bytes(),
    );
    let valid = public_value(&public_a, &algo.p);
    let request = valid.then(|| tl::functions::auth::CheckPassword {
        password: tl::types::InputCheckPasswordSrp {
            srp_id: id,
            a: public_a.to_vec(),
            m1: proof.to_vec(),
        }
        .into(),
    });
    proof.zeroize();
    public_a.zeroize();
    request.ok_or(Problem::UnsupportedChallenge)
}

fn public_value(bytes: &[u8], prime: &[u8]) -> bool {
    if bytes.len() > 256 {
        return false;
    }
    let value = BigUint::from_bytes_be(bytes);
    let prime = BigUint::from_bytes_be(prime);
    let margin = BigUint::from(1u8) << 1984;
    value >= margin && value < prime && prime - value >= margin
}

fn already_invalid(error: &InvocationError) -> bool {
    error.is("AUTH_KEY_UNREGISTERED")
        || error.is("SESSION_REVOKED")
        || error.is("SESSION_EXPIRED")
        || error.is("AUTH_KEY_INVALID")
}

fn revocation_problem(error: InvocationError) -> Problem {
    match problem(error) {
        wait @ Problem::Wait { .. } => wait,
        _ => Problem::RevocationUnconfirmed,
    }
}

fn problem(error: InvocationError) -> Problem {
    if let InvocationError::Rpc(rpc) = &error {
        if (rpc.is("FLOOD_WAIT") || rpc.is("FLOOD_PREMIUM_WAIT"))
            && let Some(seconds) = rpc.value
        {
            return Problem::Wait {
                retry_at: now().saturating_add(u64::from(seconds)),
            };
        }
        if rpc.is("PHONE_CODE_INVALID") || rpc.is("PHONE_CODE_EMPTY") {
            return Problem::InvalidCode;
        }
        if rpc.is("PHONE_CODE_EXPIRED") || rpc.is("PHONE_CODE_HASH_INVALID") {
            return Problem::CodeExpired;
        }
        if rpc.is("PASSWORD_HASH_INVALID") {
            return Problem::WrongPassword;
        }
        if rpc.is("PHONE_NUMBER_INVALID")
            || rpc.is("API_ID_INVALID")
            || rpc.is("PHONE_NUMBER_BANNED")
        {
            return Problem::UnsupportedChallenge;
        }
        if already_invalid(&error) {
            return Problem::FreshLoginRequired;
        }
    }
    Problem::OutcomeUnknown
}

#[cfg(test)]
#[path = "telegram_tests.rs"]
mod tests;
