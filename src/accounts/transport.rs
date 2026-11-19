use std::{future::Future, io, pin::Pin, sync::Arc};

use crate::{
    archive::{Archive, ArchiveError},
    capture::{HistoryPage, HistoryRequest, LiveAuthority, Resume},
};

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

pub type HistoryResult<'a> =
    Pin<Box<dyn Future<Output = Result<HistoryPage, HistoryError>> + Send + 'a>>;
pub type CaptureResult<'a> = Pin<Box<dyn Future<Output = Result<(), CaptureError>> + Send + 'a>>;

pub type MediaResult<'a> =
    Pin<Box<dyn Future<Output = Result<crate::media::SourceChunk, MediaError>> + Send + 'a>>;

pub enum MediaError {
    Inaccessible,
    ReferenceExpired,
    Integrity,
    Temporary(Problem),
}

pub enum HistoryError {
    Inaccessible,
    Temporary(Problem),
}

pub enum CaptureError {
    Transport(Problem),
    Archive(ArchiveError),
}

impl From<ArchiveError> for CaptureError {
    fn from(error: ArchiveError) -> Self {
        Self::Archive(error)
    }
}

pub trait Transport: Send + Sync {
    fn capture(
        &self,
        _archive: Archive,
        _authority: LiveAuthority,
        _resume: Resume,
    ) -> CaptureResult<'_> {
        Box::pin(async { Err(CaptureError::Transport(Problem::ServiceUnavailable)) })
    }

    fn media<'a>(
        &'a self,
        _source: &'a crate::media::MediaSource,
        _offset: u64,
        _variant: Option<crate::media::BlobDigest>,
    ) -> MediaResult<'a> {
        Box::pin(async { Err(MediaError::Inaccessible) })
    }

    fn history(&self, _request: HistoryRequest) -> HistoryResult<'_> {
        Box::pin(async { Err(HistoryError::Inaccessible) })
    }
    fn discover(&self, restart: bool) -> DiscoveryResult<'_>;
    fn run(&self, request: Request) -> RemoteResult<'_>;
    fn retire(&self);
}

pub trait TransportFactory: Send + Sync {
    fn supports_capture(&self) -> bool {
        false
    }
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
