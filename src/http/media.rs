use std::{io, ops::Range};

use axum::{
    Router,
    body::{Body, Bytes},
    extract::{Path, Query, State},
    http::{HeaderMap, Method, StatusCode, header},
    response::Response,
    routing::get,
};
use futures_util::stream;
use serde::Deserialize;
use tokio::sync::OwnedSemaphorePermit;

use crate::{
    access::Grant,
    archive::{AccountId, AccountScope, Archive, ArchiveError},
    media::{CHUNK_BYTES, MediaId, Original},
    windows::media::{PinnedOriginal, StoreError},
};

use super::{App, HttpError, bearer};

pub fn routes() -> Router<App> {
    Router::new().route(
        "/api/v1/accounts/{account}/media/{media}",
        get(open).head(open),
    )
}

#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
struct Options {
    preview: Option<u8>,
}

async fn open(
    State(app): State<App>,
    Path((account, id)): Path<(i64, i64)>,
    Query(options): Query<Options>,
    method: Method,
    headers: HeaderMap,
) -> Result<Response, HttpError> {
    let grant = app.access.authorize(bearer(&headers)?).await?;
    if account <= 0 || id <= 0 || options.preview.is_some_and(|value| value != 1) {
        return Err(HttpError(StatusCode::BAD_REQUEST));
    }
    let scope = AccountScope {
        workspace: grant.workspace(),
        account: AccountId(account),
    };
    let id = MediaId(id);
    let original = app.archive.retained_original(scope, id).await;
    if !grant.is_active().await {
        return Err(HttpError(StatusCode::UNAUTHORIZED));
    }
    let original = match original {
        Ok(original) => original,
        Err(ArchiveError::NotFound) => return Err(HttpError(StatusCode::NOT_FOUND)),
        Err(_) => return Err(HttpError(StatusCode::SERVICE_UNAVAILABLE)),
    };
    let etag = format!("\"{}\"", original.manifest);
    let (status, range) = match requested_range(&headers, original.length, &etag) {
        Ok(Some(range)) => (StatusCode::PARTIAL_CONTENT, range),
        Ok(None) => (StatusCode::OK, 0..original.length),
        Err(()) => {
            return Response::builder()
                .status(StatusCode::RANGE_NOT_SATISFIABLE)
                .header(
                    header::CONTENT_RANGE,
                    format!("bytes */{}", original.length),
                )
                .header(header::ACCEPT_RANGES, "bytes")
                .body(Body::empty())
                .map_err(|_| HttpError(StatusCode::INTERNAL_SERVER_ERROR));
        }
    };
    let inline = options
        .preview
        .is_some()
        .then_some(original.safe_type)
        .flatten();
    let disposition = disposition(inline.is_some(), original.filename.as_deref());
    let response_length = range.end - range.start;
    let chunk_start = range.start;
    let chunk_end = range.end;
    let length = original.length;

    let mut builder = Response::builder()
        .status(status)
        .header(header::ACCEPT_RANGES, "bytes")
        .header(header::ETAG, etag)
        .header(header::CONTENT_LENGTH, response_length.to_string())
        .header(header::CONTENT_DISPOSITION, disposition)
        .header(
            header::CONTENT_TYPE,
            inline.map_or("application/octet-stream", |kind| kind.mime()),
        );
    if status == StatusCode::PARTIAL_CONTENT {
        builder = builder.header(
            header::CONTENT_RANGE,
            format!("bytes {chunk_start}-{}/{length}", chunk_end - 1),
        );
    }

    let global = app
        .media_streams
        .try_acquire_owned()
        .map_err(|_| HttpError(StatusCode::TOO_MANY_REQUESTS))?;
    let tab = grant
        .stream_slots()
        .try_acquire_owned()
        .map_err(|_| HttpError(StatusCode::TOO_MANY_REQUESTS))?;
    let pinned = match tokio::task::block_in_place(|| app.media.read(&original.key, length)) {
        Ok(pinned) => pinned,
        Err(StoreError::Integrity) => {
            let _ = app.archive.mark_original_damaged(scope, id).await;
            return Err(HttpError(StatusCode::CONFLICT));
        }
        Err(_) => return Err(HttpError(StatusCode::SERVICE_UNAVAILABLE)),
    };

    let mut response = ReadOriginal {
        scope,
        original,
        archive: app.archive,
        grant,
        pinned,
        remaining: range,
        first: None,
        _global: global,
        _tab: tab,
    };
    if !response.grant.is_active().await {
        return Err(HttpError(StatusCode::UNAUTHORIZED));
    }
    if method == Method::HEAD {
        return builder
            .body(Body::empty())
            .map_err(|_| HttpError(StatusCode::INTERNAL_SERVER_ERROR));
    }
    response.first = match response.read_next().await {
        Ok(bytes) => bytes,
        Err(ReadError::Expired) => return Err(HttpError(StatusCode::UNAUTHORIZED)),
        Err(ReadError::Damaged) => return Err(HttpError(StatusCode::CONFLICT)),
        Err(ReadError::Unavailable) => return Err(HttpError(StatusCode::SERVICE_UNAVAILABLE)),
    };
    let stream = stream::try_unfold(response, |mut state| async move {
        let next = if state.first.is_some() {
            state.first.take()
        } else {
            state.read_next().await.map_err(io::Error::from)?
        };
        Ok::<_, io::Error>(next.map(|bytes| (bytes, state)))
    });
    builder
        .body(Body::from_stream(stream))
        .map_err(|_| HttpError(StatusCode::INTERNAL_SERVER_ERROR))
}

struct ReadOriginal {
    scope: AccountScope,
    original: Original,
    archive: Archive,
    grant: Grant,
    pinned: PinnedOriginal,
    remaining: Range<u64>,
    first: Option<Bytes>,
    _global: OwnedSemaphorePermit,
    _tab: OwnedSemaphorePermit,
}

enum ReadError {
    Expired,
    Damaged,
    Unavailable,
}

impl From<ReadError> for io::Error {
    fn from(_: ReadError) -> Self {
        io::ErrorKind::Interrupted.into()
    }
}

impl ReadOriginal {
    async fn read_next(&mut self) -> Result<Option<Bytes>, ReadError> {
        if self.remaining.is_empty() {
            return Ok(None);
        }
        if !self.grant.is_active().await {
            return Err(ReadError::Expired);
        }
        let offset = self.remaining.start - self.remaining.start % CHUNK_BYTES as u64;
        let expected = self
            .archive
            .retained_chunk(self.scope, self.original.id, offset)
            .await;
        let chunk = match expected {
            Ok(chunk) => chunk,
            Err(ArchiveError::NotFound) => return self.damaged().await,
            Err(_) => return Err(ReadError::Unavailable),
        };
        let bytes = match tokio::task::block_in_place(|| self.pinned.chunk(chunk)) {
            Ok(bytes) => bytes,
            Err(StoreError::Integrity) => return self.damaged().await,
            Err(_) => return Err(ReadError::Unavailable),
        };
        let start = (self.remaining.start - chunk.offset) as usize;
        let end = bytes
            .len()
            .min((self.remaining.end - chunk.offset).min(CHUNK_BYTES as u64) as usize);
        if start >= end {
            return self.damaged().await;
        }
        if !self.grant.is_active().await {
            return Err(ReadError::Expired);
        }
        self.remaining.start = chunk.offset + end as u64;
        Ok(Some(Bytes::from(bytes).slice(start..end)))
    }

    async fn damaged(&self) -> Result<Option<Bytes>, ReadError> {
        let _ = self
            .archive
            .mark_original_damaged(self.scope, self.original.id)
            .await;
        Err(ReadError::Damaged)
    }
}

fn requested_range(headers: &HeaderMap, length: u64, etag: &str) -> Result<Option<Range<u64>>, ()> {
    let mut values = headers.get_all(header::RANGE).iter();
    let Some(range) = values.next() else {
        return Ok(None);
    };
    if values.next().is_some() {
        return Err(());
    }
    if headers.contains_key(header::IF_RANGE) && !super::exactly(headers, header::IF_RANGE, etag) {
        return Ok(None);
    }
    let range = range.to_str().map_err(|_| ())?;
    let (unit, limits) = range.split_once('=').ok_or(())?;
    if !unit.eq_ignore_ascii_case("bytes") || length == 0 {
        return Err(());
    }
    let (first, last) = limits.split_once('-').ok_or(())?;
    match (first.is_empty(), last.is_empty()) {
        (true, true) => Err(()),
        (true, false) => {
            let suffix = number(last)?;
            if suffix == 0 {
                return Err(());
            }
            Ok(Some(length.saturating_sub(suffix)..length))
        }
        (false, _) => {
            let start = number(first)?;
            let end = if last.is_empty() {
                length
            } else {
                number(last)?.saturating_add(1).min(length)
            };
            if start >= end {
                return Err(());
            }
            Ok(Some(start..end))
        }
    }
}

fn number(text: &str) -> Result<u64, ()> {
    if text.is_empty() || !text.bytes().all(|byte| byte.is_ascii_digit()) {
        return Err(());
    }
    text.parse().map_err(|_| ())
}

fn disposition(inline: bool, filename: Option<&str>) -> String {
    let action = if inline { "inline" } else { "attachment" };
    let Some(name) = filename
        .and_then(|name| name.rsplit(['/', '\\']).next())
        .filter(|name| !name.trim().is_empty())
    else {
        return format!("{action}; filename=original");
    };
    let safe = name
        .chars()
        .filter(|character| !character.is_control())
        .take(100)
        .collect::<String>();
    if safe.is_empty() || safe == "." || safe == ".." {
        return format!("{action}; filename=original");
    }
    let encoded = safe
        .bytes()
        .map(|byte| {
            if byte.is_ascii_alphanumeric() || matches!(byte, b'-' | b'_' | b'.') {
                char::from(byte).to_string()
            } else {
                format!("%{byte:02X}")
            }
        })
        .collect::<String>();
    format!("{action}; filename=original; filename*=UTF-8''{encoded}")
}
