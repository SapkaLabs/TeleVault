use std::{future::Future, io, pin::Pin, sync::Arc};

use super::{
    credentials::{Credentials, SecretIdentity},
    model::{CodePrompt, Problem, Registration, Secret},
};

pub type RemoteResult<'a> = Pin<Box<dyn Future<Output = Result<Reply, Problem>> + Send + 'a>>;

pub struct Ownership {
    pub session: SecretIdentity,
    pub challenge: SecretIdentity,
}

pub type DiscoveryResult<'a> =
    Pin<Box<dyn Future<Output = Result<crate::policy::DiscoveryPage, Problem>> + Send + 'a>>;

pub trait Transport: Send + Sync {
    fn discover(&self, restart: bool) -> DiscoveryResult<'_>;
    fn run(&self, request: Request) -> RemoteResult<'_>;
    fn retire(&self);
}

pub trait TransportFactory: Send + Sync {
    fn mount(
        &self,
        credentials: Credentials,
        ownership: Ownership,
        registration: Registration,
        create: bool,
    ) -> io::Result<Arc<dyn Transport>>;
}

pub enum Request {
    SendCode(Secret),
    RetrySend,
    Resend,
    Code(Secret),
    Password(Secret),
    Verify,
    Revoke { unconfirmed_login: bool },
}

pub enum Reply {
    Code(CodePrompt),
    Password,
    Authorized(i64),
    Revoked,
}
