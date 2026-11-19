use axum::{
    Json, Router,
    extract::{Path, State, rejection::JsonRejection},
    http::{HeaderMap, StatusCode},
    routing::{get, post},
};
use serde::Deserialize;

use super::{App, HttpError, bearer};
use crate::{
    accounts::{
        AccountError,
        model::{AccountView, Control, LoginAction, Registration, Secret, SetupView},
    },
    archive::AccountId,
};

pub fn routes() -> Router<App> {
    Router::new()
        .route("/api/v1/telegram/setup", get(view).put(register))
        .route("/api/v1/telegram/accounts", post(add))
        .route(
            "/api/v1/telegram/accounts/{account}/login-attempts",
            post(begin),
        )
        .route(
            "/api/v1/telegram/accounts/{account}/login-attempts/{attempt}",
            post(advance),
        )
        .route("/api/v1/telegram/accounts/{account}/control", post(control))
}

async fn view(State(app): State<App>, headers: HeaderMap) -> Result<Json<SetupView>, HttpError> {
    let grant = app.access.authorize(bearer(&headers)?).await?;
    let setup = app.accounts.view().await;
    if !grant.is_active().await {
        return Err(HttpError(StatusCode::UNAUTHORIZED));
    }
    Ok(Json(setup))
}

async fn register(
    State(app): State<App>,
    headers: HeaderMap,
    payload: Result<Json<Registration>, JsonRejection>,
) -> Result<StatusCode, HttpError> {
    let grant = app.access.authorize(bearer(&headers)?).await?;
    let registration = parse(payload)?;
    admitted(async move { app.accounts.register(grant, registration).await }).await?;
    Ok(StatusCode::NO_CONTENT)
}

#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
struct NewAccount {
    name: String,
}

async fn add(
    State(app): State<App>,
    headers: HeaderMap,
    payload: Result<Json<NewAccount>, JsonRejection>,
) -> Result<(StatusCode, Json<AccountView>), HttpError> {
    let grant = app.access.authorize(bearer(&headers)?).await?;
    let name = parse(payload)?.name;
    let view = admitted(async move { app.accounts.add(grant, name).await }).await?;
    Ok((StatusCode::CREATED, Json(view)))
}

#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
struct Begin {
    phone: Secret,
}

async fn begin(
    State(app): State<App>,
    headers: HeaderMap,
    Path(account): Path<AccountId>,
    payload: Result<Json<Begin>, JsonRejection>,
) -> Result<(StatusCode, Json<AccountView>), HttpError> {
    let grant = app.access.authorize(bearer(&headers)?).await?;
    let phone = parse(payload)?.phone;
    let view = admitted(async move { app.accounts.begin(grant, account, phone).await }).await?;
    Ok((StatusCode::ACCEPTED, Json(view)))
}

async fn advance(
    State(app): State<App>,
    headers: HeaderMap,
    Path((account, attempt)): Path<(AccountId, String)>,
    payload: Result<Json<LoginAction>, JsonRejection>,
) -> Result<(StatusCode, Json<AccountView>), HttpError> {
    let grant = app.access.authorize(bearer(&headers)?).await?;
    let action = parse(payload)?;
    let view =
        admitted(async move { app.accounts.advance(grant, account, &attempt, action).await })
            .await?;
    Ok((StatusCode::ACCEPTED, Json(view)))
}

async fn control(
    State(app): State<App>,
    headers: HeaderMap,
    Path(account): Path<AccountId>,
    payload: Result<Json<Control>, JsonRejection>,
) -> Result<(StatusCode, Json<AccountView>), HttpError> {
    let grant = app.access.authorize(bearer(&headers)?).await?;
    let action = parse(payload)?;
    let view = admitted(async move { app.accounts.control(grant, account, action).await }).await?;
    Ok((StatusCode::ACCEPTED, Json(view)))
}

async fn admitted<T: Send + 'static>(
    operation: impl Future<Output = Result<T, AccountError>> + Send + 'static,
) -> Result<T, HttpError> {
    // A network disconnect can abandon the HTTP response. Keep accepted account
    // writes and their runtime publication together until the application operation ends.
    Ok(tokio::spawn(operation)
        .await
        .map_err(|_| HttpError(StatusCode::SERVICE_UNAVAILABLE))??)
}

fn parse<T>(payload: Result<Json<T>, JsonRejection>) -> Result<T, HttpError> {
    // Parser errors can include the rejected payload. Return the status alone.
    payload.map(|Json(data)| data).map_err(|error| {
        if error.status() == StatusCode::PAYLOAD_TOO_LARGE {
            HttpError(StatusCode::PAYLOAD_TOO_LARGE)
        } else {
            HttpError(StatusCode::BAD_REQUEST)
        }
    })
}

impl From<AccountError> for HttpError {
    fn from(error: AccountError) -> Self {
        match error {
            AccountError::InvalidInput => Self(StatusCode::BAD_REQUEST),
            AccountError::Conflict => Self(StatusCode::CONFLICT),
            AccountError::NotFound => Self(StatusCode::NOT_FOUND),
            AccountError::Unavailable => Self(StatusCode::SERVICE_UNAVAILABLE),
            AccountError::Archive(error) => error.into(),
        }
    }
}
