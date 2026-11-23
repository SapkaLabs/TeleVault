# Use a cross-platform .NET desktop host

Accepted on 2026-11-21. Replace the Windows-only desktop toolkit with a cross-platform .NET host. The native window keeps the lifecycle, tray, browser launch and folder Settings responsibilities, and the existing reader and administration stay in the browser. Avalonia is the candidate. Part 4 qualifies the candidate against the lifecycle and local access contracts before accepting a framework. This supersedes the toolkit selection in the former architecture and updates the desktop portion of [ADR 0003](0003-dotnet-worker-hosts.md).

The [Part 4 framework decision](0013-avalonia-desktop-host.md) records the toolkit and Windows prototype results. [Qualification scope](0009-windows-only-mvp-desktop-qualification.md)
