# Give .NET its own archive format

Accepted on 2026-11-21. TeleVault's C# implementation owns its database schema and media file layout. Use the product contracts and acceptance scenarios to judge the new archive. The earlier Rust compatibility and release cutover obligations are superseded. Keep history, media bytes, scope, atomic checkpoints and stale-write fences as defined by the baseline. A possible one-time MVP import has its own decision and does not constrain the schema. Verified moves and recovery of supported TeleVault archives still apply.
