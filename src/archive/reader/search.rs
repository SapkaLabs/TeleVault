use super::*;

use crate::reader::{ChatHit, SearchHit, SearchQuery, SearchResult};

const SEARCH_PAGE: usize = 30;
const CHAT_RESULTS: usize = 20;

impl Archive {
    pub async fn reader_search(
        &self,
        scope: AccountScope,
        query: SearchQuery,
    ) -> Result<SearchResult> {
        let text = query.text.trim();
        if text.is_empty()
            || text.len() > 256
            || text.split_whitespace().count() > 16
            || query.after.is_some_and(|key| key <= 0)
            || query.chat_after.is_some_and(|id| id.0 <= 0)
            || (query.after.is_some() && query.chat_after.is_some())
        {
            return Err(ArchiveError::InvalidWork);
        }
        let message_query = literal(text, false);
        let chat_query = literal(text, true);
        self.execute(move |connection| {
            let tx = connection.transaction()?;
            ensure_account(&tx, scope)?;
            if let Some(chat) = query.chat { ensure_chat(&tx, scope, chat)?; }
            let mut result = SearchResult {
                account: scope.account, chats: Vec::new(), messages: Vec::new(),
                message_count: 0, chat_count: 0, chat_next: None, next: None,
            };
            if message_query.is_empty() {
                return Ok(result);
            }
            let chat = query.chat.map(|id| id.0);
            result.message_count = tx.query_row(
                "SELECT COUNT(*) FROM reader_message_fts
                 JOIN reader_documents document ON document.id = reader_message_fts.rowid
                 WHERE reader_message_fts MATCH ?1 AND document.workspace_id = ?2 AND document.account_id = ?3
                   AND (?4 IS NULL OR document.chat_id = ?4)",
                params![message_query, scope.workspace.0, scope.account.0, chat], |row| row.get(0),
            )?;
            result.messages = tx.prepare(
                "SELECT document.id, document.chat_id, document.message_id, document.observation, chat.name,
                        snippet(reader_message_fts, 0, '', '', ' … ', 16), document.sent_at, document.deleted
                 FROM reader_message_fts JOIN reader_documents document ON document.id = reader_message_fts.rowid
                 JOIN chats chat ON chat.workspace_id = document.workspace_id AND chat.account_id = document.account_id
                   AND chat.id = document.chat_id
                 WHERE reader_message_fts MATCH ?1 AND document.workspace_id = ?2 AND document.account_id = ?3
                   AND (?4 IS NULL OR document.chat_id = ?4) AND (?5 IS NULL OR document.id < ?5)
                 ORDER BY document.id DESC LIMIT ?6",
            )?.query_map(params![message_query, scope.workspace.0, scope.account.0, chat, query.after,
                    (SEARCH_PAGE + 1) as i64], |row| Ok(SearchHit {
                key: row.get(0)?, anchor: Anchor { chat: ChatId(row.get(1)?), message: SourceMessage(row.get(2)?) },
                observation: row.get(3)?, chat_name: row.get(4)?, text: row.get(5)?,
                sent_at: row.get(6)?, deleted: row.get(7)?,
            }))?.collect::<rusqlite::Result<Vec<_>>>()?;
            result.next = (result.messages.len() > SEARCH_PAGE).then(|| result.messages[SEARCH_PAGE - 1].key);
            result.messages.truncate(SEARCH_PAGE);

            let named = "FROM reader_chat_fts JOIN chats chat ON chat.rowid = reader_chat_fts.rowid
                         WHERE reader_chat_fts MATCH ?1 AND chat.workspace_id = ?2 AND chat.account_id = ?3
                           AND (?4 IS NULL OR chat.id = ?4) AND (
                             chat.selected OR EXISTS (SELECT 1 FROM reader_documents document
                                WHERE document.workspace_id = chat.workspace_id AND document.account_id = chat.account_id
                                  AND document.chat_id = chat.id)
                           )";
            let predicate = params![chat_query, scope.workspace.0, scope.account.0, chat];
            result.chat_count = tx.query_row(&format!("SELECT COUNT(*) {named}"), predicate, |row| row.get(0))?;
            if query.after.is_none() {
                result.chats = tx.prepare(&format!(
                    "SELECT chat.id, chat.name {named} AND (?5 IS NULL OR chat.id > ?5) ORDER BY chat.id LIMIT ?6",
                ))?.query_map(params![chat_query, scope.workspace.0, scope.account.0, chat,
                    query.chat_after.map(|id| id.0), (CHAT_RESULTS + 1) as i64],
                    |row| Ok(ChatHit { id: ChatId(row.get(0)?), name: row.get(1)? }),
                )?.collect::<rusqlite::Result<Vec<_>>>()?;
                result.chat_next = (result.chats.len() > CHAT_RESULTS).then(|| result.chats[CHAT_RESULTS - 1].id);
                result.chats.truncate(CHAT_RESULTS);
            }
            tx.commit()?;
            Ok(result)
        }).await
    }
}

fn literal(input: &str, prefix: bool) -> String {
    let suffix = if prefix { "*" } else { "" };
    input
        .split_whitespace()
        .filter(|word| word.chars().any(char::is_alphanumeric))
        .map(|word| format!("\"{}\"{suffix}", word.replace('"', "\"\"")))
        .collect::<Vec<_>>()
        .join(" AND ")
}
