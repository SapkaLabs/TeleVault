use axum::{
    Json, Router,
    extract::{DefaultBodyLimit, Path, Query, State, rejection::JsonRejection},
    http::{HeaderMap, StatusCode},
    routing::{get, post, put},
};
use serde::{Deserialize, Serialize};

use super::{App, HttpError, bearer};
use crate::{
    archive::{AccountId, AccountScope, ArchiveError, ChatId, ChatScope},
    policy::{Catalog, Revisions, SelectionEdit},
};

pub fn routes() -> Router<App> {
    Router::new()
        .route(
            "/api/v1/telegram/accounts/{account}/selection",
            put(select_many).layer(DefaultBodyLimit::max(super::limits::MAX_BODY_BYTES)),
        )
        .route("/api/v1/telegram/accounts/{account}/policy", get(catalog))
        .route(
            "/api/v1/telegram/accounts/{account}/discovery",
            post(discover),
        )
        .route(
            "/api/v1/accounts/{account}/chats/{chat}/selection",
            put(select),
        )
}

#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
struct CatalogQuery {
    after: Option<ChatId>,
    search: Option<String>,
}

async fn catalog(
    State(app): State<App>,
    headers: HeaderMap,
    Path(account): Path<AccountId>,
    Query(query): Query<CatalogQuery>,
) -> Result<Json<Catalog>, HttpError> {
    let grant = app.access.authorize(bearer(&headers)?).await?;
    let scope = AccountScope {
        workspace: grant.workspace(),
        account,
    };
    let result = app
        .archive
        .catalog(
            scope,
            query.after.unwrap_or(ChatId(0)),
            query.search.unwrap_or_default(),
        )
        .await?;
    if !grant.is_active().await {
        return Err(HttpError(StatusCode::UNAUTHORIZED));
    }
    Ok(Json(result))
}

#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
struct Discover {
    restart: bool,
}

#[derive(Serialize)]
struct PageResult {
    more: bool,
}

async fn discover(
    State(app): State<App>,
    headers: HeaderMap,
    Path(account): Path<AccountId>,
    request: Result<Json<Discover>, JsonRejection>,
) -> Result<Json<PageResult>, HttpError> {
    let grant = app.access.authorize(bearer(&headers)?).await?;
    let Json(input) = request.map_err(|_| HttpError(StatusCode::BAD_REQUEST))?;
    let more = app.accounts.discover(grant, account, input.restart).await?;
    Ok(Json(PageResult { more }))
}

#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
struct Selection {
    selected: bool,
    expected_revision: i64,
}

async fn select(
    State(app): State<App>,
    headers: HeaderMap,
    Path((account, chat)): Path<(AccountId, ChatId)>,
    request: Result<Json<Selection>, JsonRejection>,
) -> Result<Json<Revisions>, HttpError> {
    let grant = app.access.authorize(bearer(&headers)?).await?;
    let Json(input) = request.map_err(|_| HttpError(StatusCode::BAD_REQUEST))?;
    let committed = app
        .archive
        .save_selection(
            grant.workspace(),
            ChatScope { account, chat },
            input.expected_revision,
            input.selected,
            move || grant.permit().map_err(|_| ArchiveError::AccessExpired),
        )
        .await?;
    Ok(Json(committed))
}

#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
struct SelectionBatch {
    expected_revision: i64,
    edits: Vec<SelectionEdit>,
}

async fn select_many(
    State(app): State<App>,
    headers: HeaderMap,
    Path(account): Path<AccountId>,
    request: Result<Json<SelectionBatch>, JsonRejection>,
) -> Result<Json<Revisions>, HttpError> {
    let grant = app.access.authorize(bearer(&headers)?).await?;
    let Json(input) = request.map_err(|_| HttpError(StatusCode::BAD_REQUEST))?;
    let scope = AccountScope {
        workspace: grant.workspace(),
        account,
    };
    let committed = app
        .archive
        .save_selections(scope, input.expected_revision, input.edits, move || {
            grant.permit().map_err(|_| ArchiveError::AccessExpired)
        })
        .await?;
    Ok(Json(committed))
}
