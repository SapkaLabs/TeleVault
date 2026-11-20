# Host one .NET archive worker on the desktop and on servers

The owner selected C# and .NET 11 for the next implementation. A Windows 11 GUI owns the worker lifetime on the desktop. A later headless service host runs the same archive operations and web administration without a desktop dependency. The development build uses installed shared frameworks. This choice incurs a port of the proven capture, recovery and desktop behavior in exchange for a shared .NET implementation across hosts.

The writer and media store have independent provider interfaces so that SQLite with local files can serve one desktop and PostgreSQL with separately deployed binary storage can serve larger installations. Windows parity and qualified diagnostic logging gate the first one-account collection. [Architecture and provider contracts](../specs/architecture.md) · [Decision map](https://github.com/SapkaLabs/TeleVault/issues/1)
