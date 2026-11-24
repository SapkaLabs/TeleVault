# Start with a fresh archive

Accepted on 2026-11-22. Part 3 creates the new schema with migrations from an empty database. The owner chose a fresh archive, so Part 3 has no MVP archive importer. Leave existing archives available to the versions that created them. A newer application must refuse an incompatible archive before writing. Supported local recovery and later portable export/import remain separate contracts. [Independent archive](0004-independent-dotnet-archive.md) · [Portable ownership #15](https://github.com/SapkaLabs/TeleVault/issues/15)
