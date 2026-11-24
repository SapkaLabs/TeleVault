# Host one .NET archive worker on the desktop and on servers

Historical MVP decision. The shared worker and installed-runtime development contract carry forward. [ADR 0004](0004-independent-dotnet-archive.md) replaces the compatibility gate, [ADR 0005](0005-ef-core-archive-operations.md) refines persistence and [ADR 0006](0006-cross-platform-desktop-host.md) replaces the desktop toolkit direction.

The owner selected C# and .NET 11 for the next implementation. A Windows 11 GUI owns the worker lifetime on the desktop. A later headless service host runs the same archive operations and web administration without a desktop dependency. The development build uses installed shared frameworks. This choice incurs a port of the proven capture, recovery and desktop behavior in exchange for a shared .NET implementation across hosts.

The writer and media store have independent provider interfaces so that SQLite with local files can serve one desktop and PostgreSQL with separately deployed binary storage can serve larger installations. The Windows MVP originally used reference parity and qualified diagnostic logging as gates for the first one-account collection. See [ADR 0008](0008-overhaul-scope-and-final-qualification.md) for current qualification sequencing. [Architecture and provider contracts](../specs/architecture.md) · [Decision map](https://github.com/SapkaLabs/TeleVault/issues/1)
