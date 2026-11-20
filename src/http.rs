use std::{
    convert::Infallible,
    sync::Arc,
    time::{Duration, Instant},
};

use axum::{
    Json, Router,
    extract::{DefaultBodyLimit, Path, Query, Request, State},
    http::{HeaderMap, HeaderName, HeaderValue, Method, StatusCode, header},
    middleware::{self, Next},
    response::{Html, IntoResponse, Response, Sse, sse::Event},
    routing::{delete, get, post},
};
use futures_util::stream;
use serde::{Deserialize, Serialize};
use tokio::sync::{OwnedSemaphorePermit, Semaphore, broadcast};

mod accounts;
mod limits;
mod media;
mod policy;
mod reader;
mod work;

use crate::{
    access::{Access, AccessError},
    accounts::Accounts,
    archive::{
        AccountId, Archive, ArchiveError, ChatId, ChatScope, Snapshot,
        events::{Cursor, Replay},
    },
};

#[derive(Clone)]
struct App {
    access: Arc<Access>,
    archive: Archive,
    accounts: Accounts,
    streams: Arc<Semaphore>,
    media: Arc<crate::windows::media::MediaStore>,
    media_streams: Arc<Semaphore>,
    requests: Arc<limits::RequestBudget>,
}

pub fn router(
    access: Arc<Access>,
    archive: Archive,
    accounts: Accounts,
    media: Arc<crate::windows::media::MediaStore>,
) -> Router {
    let state = App {
        access,
        archive,
        accounts,
        streams: Arc::new(Semaphore::new(8)),
        media,
        media_streams: Arc::new(Semaphore::new(4)),
        requests: Arc::new(limits::RequestBudget::new(Instant::now())),
    };
    Router::new()
        .merge(work::routes())
        .merge(media::routes())
        .merge(accounts::routes())
        .merge(policy::routes())
        .merge(reader::routes())
        .route("/", get(page))
        .route("/open/{navigation}", get(launch_page))
        .route(
            "/start.js",
            get(|| {
                asset(
                    "text/javascript; charset=utf-8",
                    include_str!("../web/start.js"),
                )
            }),
        )
        .route(
            "/app.js",
            get(|| {
                asset(
                    "text/javascript; charset=utf-8",
                    include_str!("../web/dist/app.js"),
                )
            }),
        )
        .route(
            "/app.css",
            get(|| asset("text/css; charset=utf-8", include_str!("../web/app.css"))),
        )
        .route(
            "/media-worker.js",
            get(|| {
                asset(
                    "text/javascript; charset=utf-8",
                    include_str!("../web/media-worker.js"),
                )
            }),
        )
        .route("/api/v1/access/bootstrap", post(exchange))
        .route("/api/v1/access", delete(revoke))
        .route("/api/v1/archive", get(overview))
        .route("/api/v1/accounts/{account}/chats/{chat}", get(conversation))
        .route("/api/v1/events", get(events))
        .layer(DefaultBodyLimit::max(1024))
        .layer(middleware::from_fn_with_state(state.clone(), protect))
        .with_state(state)
}

async fn protect(State(state): State<App>, request: Request, next: Next) -> Response {
    let trusted_host = request.uri().authority().is_none()
        && exactly(request.headers(), header::HOST, state.access.host());
    let trusted_origin = matches!(*request.method(), Method::GET | Method::HEAD)
        || exactly(request.headers(), header::ORIGIN, state.access.origin());
    let mut response = if !trusted_host || !trusted_origin {
        StatusCode::FORBIDDEN.into_response()
    } else if !state.access.is_accepting() {
        StatusCode::SERVICE_UNAVAILABLE.into_response()
    } else if !state.requests.admit(Instant::now()) {
        (
            StatusCode::TOO_MANY_REQUESTS,
            [(header::RETRY_AFTER, HeaderValue::from_static("1"))],
        )
            .into_response()
    } else {
        let (parts, body) = request.into_parts();
        match limits::read_body(body).await {
            Ok(body) => next.run(Request::from_parts(parts, body)).await,
            Err(status) => status.into_response(),
        }
    };

    let headers = response.headers_mut();
    headers.insert(header::CACHE_CONTROL, HeaderValue::from_static("no-store"));
    headers.insert(
        header::REFERRER_POLICY,
        HeaderValue::from_static("no-referrer"),
    );
    headers.insert(
        header::X_CONTENT_TYPE_OPTIONS,
        HeaderValue::from_static("nosniff"),
    );
    headers.insert(header::CONTENT_SECURITY_POLICY, HeaderValue::from_static(
        "default-src 'none'; script-src 'self'; style-src 'self'; connect-src 'self'; media-src 'self'; img-src 'self'; worker-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'",
    ));
    headers.insert(
        HeaderName::from_static("cross-origin-resource-policy"),
        HeaderValue::from_static("same-origin"),
    );
    response
}

fn exactly(headers: &HeaderMap, name: HeaderName, expected: &str) -> bool {
    let mut values = headers.get_all(name).iter();
    values
        .next()
        .is_some_and(|value| value.as_bytes() == expected.as_bytes())
        && values.next().is_none()
}

async fn page() -> Html<&'static str> {
    Html(include_str!("../web/index.html"))
}

async fn launch_page(Path(navigation): Path<String>) -> Result<Html<&'static str>, HttpError> {
    if navigation.len() != 32 || !navigation.bytes().all(|byte| byte.is_ascii_hexdigit()) {
        return Err(HttpError(StatusCode::NOT_FOUND));
    }
    Ok(page().await)
}

async fn asset(content_type: &'static str, contents: &'static str) -> impl IntoResponse {
    ([(header::CONTENT_TYPE, content_type)], contents)
}

#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
struct Bootstrap {
    bootstrap: String,
}

#[derive(Serialize)]
struct BrowserGrant {
    bearer: String,
}

async fn exchange(
    State(state): State<App>,
    Json(input): Json<Bootstrap>,
) -> Result<Json<BrowserGrant>, HttpError> {
    let bearer = state.access.exchange(&input.bootstrap)?;
    Ok(Json(BrowserGrant { bearer }))
}

async fn revoke(State(state): State<App>, headers: HeaderMap) -> Result<StatusCode, HttpError> {
    state.access.revoke(bearer(&headers)?).await?;
    Ok(StatusCode::NO_CONTENT)
}

fn bearer(headers: &HeaderMap) -> Result<&str, HttpError> {
    let mut values = headers.get_all(header::AUTHORIZATION).iter();
    let token = values
        .next()
        .and_then(|value| value.to_str().ok())
        .and_then(|value| value.strip_prefix("Bearer "))
        .ok_or(HttpError(StatusCode::UNAUTHORIZED))?;
    if values.next().is_some() {
        return Err(HttpError(StatusCode::UNAUTHORIZED));
    }
    Ok(token)
}

async fn overview(
    State(state): State<App>,
    headers: HeaderMap,
) -> Result<Json<Snapshot>, HttpError> {
    let grant = state.access.authorize(bearer(&headers)?).await?;
    let view = state.archive.snapshot(grant.workspace(), None).await?;
    if !grant.is_active().await {
        return Err(HttpError(StatusCode::UNAUTHORIZED));
    }
    Ok(Json(view))
}

async fn conversation(
    State(state): State<App>,
    headers: HeaderMap,
    Path((account, chat)): Path<(AccountId, ChatId)>,
) -> Result<Json<Snapshot>, HttpError> {
    let grant = state.access.authorize(bearer(&headers)?).await?;
    let view = state
        .archive
        .snapshot(grant.workspace(), Some(ChatScope { account, chat }))
        .await?;
    if !grant.is_active().await {
        return Err(HttpError(StatusCode::UNAUTHORIZED));
    }
    Ok(Json(view))
}

async fn events(
    State(state): State<App>,
    headers: HeaderMap,
    Query(cursor): Query<Cursor>,
) -> Result<impl IntoResponse, HttpError> {
    let grant = state.access.authorize(bearer(&headers)?).await?;
    let instance_slot = Arc::clone(&state.streams)
        .try_acquire_owned()
        .map_err(|_| HttpError(StatusCode::SERVICE_UNAVAILABLE))?;
    let grant_slot = grant
        .stream_slots()
        .try_acquire_owned()
        .map_err(|_| HttpError(StatusCode::TOO_MANY_REQUESTS))?;
    let notifications = state.archive.subscribe();

    let initial = state
        .archive
        .replay(grant.workspace(), cursor.clone())
        .await;
    if !grant.is_active().await {
        return Err(HttpError(StatusCode::UNAUTHORIZED));
    }
    match initial? {
        Replay::Event(_) | Replay::Current => {}
        Replay::Resnapshot => return Err(HttpError(StatusCode::GONE)),
        Replay::Foreign => return Err(HttpError(StatusCode::FORBIDDEN)),
        Replay::Future => return Err(HttpError(StatusCode::CONFLICT)),
        Replay::Malformed => return Err(HttpError(StatusCode::BAD_REQUEST)),
    }

    let feed = EventFeed {
        state,
        notifications,
        cursor,
        pending: true,
        initial: true,
        terminal: false,
        revoked: grant.revoked(),
        grant,
        _instance_slot: instance_slot,
        _grant_slot: grant_slot,
    };
    Ok(Sse::new(stream::unfold(feed, |mut feed| async move {
        let event = feed.next().await?;
        Some((Ok::<_, Infallible>(event), feed))
    })))
}

struct EventFeed {
    state: App,
    grant: crate::access::Grant,
    revoked: tokio::sync::watch::Receiver<bool>,
    notifications: broadcast::Receiver<()>,
    cursor: Cursor,
    pending: bool,
    initial: bool,
    terminal: bool,
    _instance_slot: OwnedSemaphorePermit,
    _grant_slot: OwnedSemaphorePermit,
}

impl EventFeed {
    async fn next(&mut self) -> Option<Event> {
        loop {
            if self.terminal || !self.grant.is_active().await {
                return None;
            }
            if self.pending {
                match self
                    .state
                    .archive
                    .replay(self.grant.workspace(), self.cursor.clone())
                    .await
                    .ok()?
                {
                    Replay::Event(item) => {
                        if !self.grant.is_active().await {
                            return None;
                        }
                        self.initial = false;
                        self.cursor = item.cursor.clone();
                        return Event::default()
                            .event("archive")
                            .id(item.cursor.sequence.to_string())
                            .json_data(item)
                            .ok();
                    }
                    Replay::Current => {
                        self.pending = false;
                    }
                    Replay::Resnapshot => {
                        self.terminal = true;
                        return self.grant.is_active().await.then(|| {
                            Event::default()
                                .event("resnapshot")
                                .data("retention_or_epoch")
                        });
                    }
                    Replay::Foreign | Replay::Future | Replay::Malformed => return None,
                }
            }

            if std::mem::take(&mut self.initial) {
                return self
                    .grant
                    .is_active()
                    .await
                    .then(|| Event::default().comment("connected"));
            }

            tokio::select! {
                _ = self.revoked.changed() => return None,
                _ = tokio::time::sleep(self.grant.remaining().min(Duration::from_secs(10))) => {
                    if !self.grant.is_active().await { return None; }
                    self.pending = true; // Recheck the retained floor even when the archive is idle.
                    return Some(Event::default().comment("connected"));
                }
                hint = self.notifications.recv() => {
                    match hint {
                        Ok(()) => { self.pending = true; }
                        Err(broadcast::error::RecvError::Lagged(_)) => {
                            self.terminal = true;
                            return self.grant.is_active().await
                                .then(|| Event::default().event("resnapshot").data("slow_reader"));
                        }
                        Err(broadcast::error::RecvError::Closed) => return None,
                    }
                }
            }
        }
    }
}
struct HttpError(StatusCode);

impl IntoResponse for HttpError {
    fn into_response(self) -> Response {
        self.0.into_response()
    }
}

impl From<AccessError> for HttpError {
    fn from(error: AccessError) -> Self {
        Self(match error {
            AccessError::Expired => StatusCode::UNAUTHORIZED,
            AccessError::Capacity => StatusCode::TOO_MANY_REQUESTS,
            AccessError::Entropy(_) => StatusCode::SERVICE_UNAVAILABLE,
        })
    }
}

impl From<ArchiveError> for HttpError {
    fn from(error: ArchiveError) -> Self {
        Self(match error {
            ArchiveError::NotFound => StatusCode::NOT_FOUND,
            ArchiveError::AccessExpired => StatusCode::UNAUTHORIZED,
            ArchiveError::InvalidWork => StatusCode::BAD_REQUEST,
            ArchiveError::StaleWork => StatusCode::CONFLICT,
            _ => StatusCode::SERVICE_UNAVAILABLE,
        })
    }
}
