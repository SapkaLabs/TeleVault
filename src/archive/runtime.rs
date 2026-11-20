use rusqlite::Connection;
use serde::Serialize;

use super::{Archive, Result, read_pragma};

#[derive(Serialize)]
pub struct SqliteRuntime {
    pub version: &'static str,
    pub journal_mode: String,
    pub synchronous: i64,
    pub foreign_keys: bool,
    pub fts5: bool,
    pub compile_options: Vec<String>,
}

impl Archive {
    pub async fn sqlite_runtime(&self) -> Result<SqliteRuntime> {
        self.execute(|connection| read_runtime(connection)).await
    }
}

fn read_runtime(connection: &Connection) -> Result<SqliteRuntime> {
    let compile_options = connection
        .prepare("SELECT compile_options FROM pragma_compile_options ORDER BY compile_options")?
        .query_map([], |row| row.get::<_, String>(0))?
        .collect::<rusqlite::Result<Vec<_>>>()?;
    let enabled = compile_options.iter().any(|option| option == "ENABLE_FTS5");
    if enabled {
        connection
            .prepare(
                "SELECT rowid FROM reader_message_fts WHERE reader_message_fts MATCH ?1 LIMIT 1",
            )?
            .exists(["televaultdiagnostic"])?;
    }
    Ok(SqliteRuntime {
        version: rusqlite::version(),
        journal_mode: read_pragma(connection, "journal_mode")?,
        synchronous: read_pragma(connection, "synchronous")?,
        foreign_keys: read_pragma(connection, "foreign_keys")?,
        fts5: enabled,
        compile_options,
    })
}
