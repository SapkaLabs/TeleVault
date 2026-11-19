use axum::{
    Json, Router,
    extract::{Path, Query, State},
    http::{HeaderMap, StatusCode},
    routing::{get, post},
};
use serde::Deserialize;

use super::{App, HttpError, bearer};
use crate::{
    archive::{AccountId, ArchiveError},
    work::{JobId, JobView},
};

pub fn routes() -> Router<App> {
    Router::new()
        .route("/api/v1/work", get(list))
        .route("/api/v1/work/{id}/retry", post(retry))
        .route("/api/v1/work/{id}/recheck-storage", post(recheck_storage))
}

#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
struct WorkQuery {
    after: Option<JobId>,
    account: Option<AccountId>,
}

async fn list(
    State(app): State<App>,
    headers: HeaderMap,
    Query(query): Query<WorkQuery>,
) -> Result<Json<Vec<JobView>>, HttpError> {
    let grant = app.access.authorize(bearer(&headers)?).await?;
    let jobs = app
        .archive
        .jobs_for(
            grant.workspace(),
            query.account,
            query.after.unwrap_or(JobId(0)),
        )
        .await?;
    if !grant.is_active().await {
        return Err(HttpError(StatusCode::UNAUTHORIZED));
    }
    Ok(Json(jobs))
}

async fn retry(
    State(app): State<App>,
    headers: HeaderMap,
    Path(id): Path<JobId>,
) -> Result<StatusCode, HttpError> {
    let grant = app.access.authorize(bearer(&headers)?).await?;
    app.archive
        .retry_work(grant.workspace(), id, move || {
            grant.permit().map_err(|_| ArchiveError::AccessExpired)
        })
        .await?;
    Ok(StatusCode::NO_CONTENT)
}

async fn recheck_storage(
    State(app): State<App>,
    headers: HeaderMap,
    Path(id): Path<JobId>,
) -> Result<StatusCode, HttpError> {
    let grant = app.access.authorize(bearer(&headers)?).await?;
    let free = tokio::task::block_in_place(|| app.media.free_space())
        .map_err(|_| HttpError(StatusCode::CONFLICT))?;
    app.archive
        .recheck_media_wait(grant.workspace(), id, free, move || {
            grant.permit().map_err(|_| ArchiveError::AccessExpired)
        })
        .await?;
    Ok(StatusCode::NO_CONTENT)
}
