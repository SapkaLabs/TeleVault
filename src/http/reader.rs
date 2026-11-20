use axum::{
    Json, Router,
    extract::{Path, Query, State, rejection::JsonRejection},
    http::{HeaderMap, StatusCode},
    routing::{get, post},
};
use serde::{Deserialize, Serialize};

use super::{App, HttpError, bearer};
use crate::{
    access::Grant,
    archive::{AccountId, AccountScope, ArchiveError, ChatId, Roster, RosterCursor},
    reader::{
        Anchor, History, PreferenceChange, Preferences, ReaderAccount, SearchQuery, SearchResult,
        SharedMedia, SourceMessage, Timeline, TimelineQuery,
    },
};

pub fn routes() -> Router<App> {
    Router::new()
        .route("/api/v1/reader/accounts", get(accounts))
        .route("/api/v1/reader/accounts/{account}/chats", get(roster))
        .route(
            "/api/v1/reader/accounts/{account}/chats/{chat}",
            post(timeline),
        )
        .route(
            "/api/v1/reader/accounts/{account}/chats/{chat}/messages/{message}/history",
            get(history),
        )
        .route(
            "/api/v1/reader/accounts/{account}/chats/{chat}/messages/{message}/retained",
            get(retained),
        )
        .route("/api/v1/reader/accounts/{account}/search", post(search))
        .route(
            "/api/v1/reader/accounts/{account}/chats/{chat}/media",
            get(shared_media),
        )
        .route(
            "/api/v1/reader/preferences",
            get(preferences).put(save_preference),
        )
        .route("/api/v1/reader/storage", get(storage))
        .route("/api/v1/reader/storage/runtime", get(sqlite_runtime))
}

async fn authorize(app: &App, headers: &HeaderMap) -> Result<Grant, HttpError> {
    Ok(app.access.authorize(bearer(headers)?).await?)
}

fn scoped(grant: &Grant, account: AccountId) -> AccountScope {
    AccountScope {
        workspace: grant.workspace(),
        account,
    }
}

async fn reply<T>(grant: &Grant, value: T) -> Result<Json<T>, HttpError> {
    if !grant.is_active().await {
        return Err(HttpError(StatusCode::UNAUTHORIZED));
    }
    Ok(Json(value))
}

fn body<T>(request: Result<Json<T>, JsonRejection>) -> Result<T, HttpError> {
    request
        .map(|Json(value)| value)
        .map_err(|_| HttpError(StatusCode::BAD_REQUEST))
}

async fn accounts(
    State(app): State<App>,
    headers: HeaderMap,
) -> Result<Json<Vec<ReaderAccount>>, HttpError> {
    let grant = authorize(&app, &headers).await?;
    reply(
        &grant,
        app.archive.reader_accounts(grant.workspace()).await?,
    )
    .await
}

#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
struct RosterQuery {
    time: Option<i64>,
    chat: Option<ChatId>,
}

async fn roster(
    State(app): State<App>,
    headers: HeaderMap,
    Path(account): Path<AccountId>,
    Query(query): Query<RosterQuery>,
) -> Result<Json<Roster>, HttpError> {
    let grant = authorize(&app, &headers).await?;
    let after = match (query.time, query.chat) {
        (None, None) => None,
        (Some(time), Some(chat)) => Some(RosterCursor { time, chat }),
        _ => return Err(HttpError(StatusCode::BAD_REQUEST)),
    };
    reply(
        &grant,
        app.archive
            .reader_roster(scoped(&grant, account), after)
            .await?,
    )
    .await
}

async fn timeline(
    State(app): State<App>,
    headers: HeaderMap,
    Path((account, chat)): Path<(AccountId, ChatId)>,
    request: Result<Json<TimelineQuery>, JsonRejection>,
) -> Result<Json<Timeline>, HttpError> {
    let grant = authorize(&app, &headers).await?;
    reply(
        &grant,
        app.archive
            .reader_timeline(scoped(&grant, account), chat, body(request)?)
            .await?,
    )
    .await
}

#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
struct HistoryQuery {
    after: Option<i64>,
}

async fn shared_media(
    State(app): State<App>,
    headers: HeaderMap,
    Path((account, chat)): Path<(AccountId, ChatId)>,
    Query(query): Query<HistoryQuery>,
) -> Result<Json<SharedMedia>, HttpError> {
    let grant = authorize(&app, &headers).await?;
    reply(
        &grant,
        app.archive
            .reader_shared_media(scoped(&grant, account), chat, query.after)
            .await?,
    )
    .await
}

async fn history(
    State(app): State<App>,
    headers: HeaderMap,
    Path((account, chat, message)): Path<(AccountId, ChatId, SourceMessage)>,
    Query(query): Query<HistoryQuery>,
) -> Result<Json<History>, HttpError> {
    let grant = authorize(&app, &headers).await?;
    reply(
        &grant,
        app.archive
            .reader_history(
                scoped(&grant, account),
                Anchor { chat, message },
                query.after,
            )
            .await?,
    )
    .await
}

#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
struct RetainedQuery {
    observation: Option<i64>,
}

async fn retained(
    State(app): State<App>,
    headers: HeaderMap,
    Path((account, chat, message)): Path<(AccountId, ChatId, SourceMessage)>,
    Query(query): Query<RetainedQuery>,
) -> Result<Json<History>, HttpError> {
    let grant = authorize(&app, &headers).await?;
    let key = Anchor { chat, message };
    reply(
        &grant,
        app.archive
            .reader_retained(scoped(&grant, account), key, query.observation)
            .await?,
    )
    .await
}

async fn search(
    State(app): State<App>,
    headers: HeaderMap,
    Path(account): Path<AccountId>,
    request: Result<Json<SearchQuery>, JsonRejection>,
) -> Result<Json<SearchResult>, HttpError> {
    let grant = authorize(&app, &headers).await?;
    reply(
        &grant,
        app.archive
            .reader_search(scoped(&grant, account), body(request)?)
            .await?,
    )
    .await
}

async fn preferences(
    State(app): State<App>,
    headers: HeaderMap,
) -> Result<Json<Preferences>, HttpError> {
    let grant = authorize(&app, &headers).await?;
    reply(
        &grant,
        app.archive.reader_preferences(grant.workspace()).await?,
    )
    .await
}

async fn save_preference(
    State(app): State<App>,
    headers: HeaderMap,
    request: Result<Json<PreferenceChange>, JsonRejection>,
) -> Result<Json<Preferences>, HttpError> {
    let grant = authorize(&app, &headers).await?;
    let saved = app
        .archive
        .save_reader_preference(grant.workspace(), body(request)?, {
            let grant = grant.clone();
            move || grant.permit().map_err(|_| ArchiveError::AccessExpired)
        })
        .await?;
    reply(&grant, saved).await
}

#[derive(Serialize)]
struct Storage {
    folder: String,
    free_bytes: Option<u64>,
    low_space: bool,
    version: &'static str,
}

async fn storage(State(app): State<App>, headers: HeaderMap) -> Result<Json<Storage>, HttpError> {
    let grant = authorize(&app, &headers).await?;
    let free_bytes = tokio::task::block_in_place(|| app.media.free_space()).ok();
    reply(
        &grant,
        Storage {
            folder: app.archive.directory().to_string_lossy().into_owned(),
            free_bytes,
            low_space: free_bytes.is_some_and(|value| value < crate::media::STORE_RESERVE),
            version: env!("CARGO_PKG_VERSION"),
        },
    )
    .await
}

async fn sqlite_runtime(
    State(app): State<App>,
    headers: HeaderMap,
) -> Result<Json<crate::archive::SqliteRuntime>, HttpError> {
    let grant = authorize(&app, &headers).await?;
    reply(&grant, app.archive.sqlite_runtime().await?).await
}
