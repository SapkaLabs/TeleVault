# Throwaway Windows local handoff probe

Question: can an already-running synthetic backend accept a same-user local launch, keep ownership of its pipe name between requests, and hand a parent-minted loopback URL back to the launcher? This is bounded evidence for [Prototype Windows browser authorization and local handoff](https://github.com/SapkaLabs/TeleVault/issues/20), not application code or completion of the [local-access contract](../../../specs/local-access.md) or [threat-model gates](../../../specs/windows-mvp-threat-model.md).

Observed on 2026-11-17: Windows version `10.0.26300.0`, .NET SDK `10.0.404`, runtime `10.0.15`, Python `3.12.10`. No packages, Windows users, credentials, persistent security settings, external installations or real Telegram data were used or changed. Build output is locally ignored.

## Run

From the repository root:

```powershell
dotnet build docs/prototypes/windows-browser-auth/ipc/PipeProbe.csproj --nologo
python docs/prototypes/windows-browser-auth/ipc/probe.py
```

Build produced zero warnings/errors. The first build had nullable warnings subsequently corrected. An initial probe assertion expected Win32 error 5 for a competing server; Windows actually returned 231 (all instances busy). The assertion was corrected to accept either documented first-instance denial or the single-instance limit. The final finite probe exited 0. This records the observed error rather than claiming that the first-instance flag alone caused it.

Bridge executable: `docs/prototypes/windows-browser-auth/ipc/bin/Debug/net10.0-windows/PipeProbe.exe`.

Start `PipeProbe.exe server <pipe-name>` with redirected standard streams. The nonsecret name permits ASCII letters, digits and hyphens, up to 100 characters. Standard output emits `READY` once its handle exists, then `LAUNCH` for each accepted request. On `LAUNCH`, the parent writes one `http://127.0.0.1:<port>/...` or `http://tv-<32 lowercase hex>.localhost:<port>/...` URL plus newline to standard input. The parent must first bind and own its actual loopback listener. The isolated `probe.py` only uses a synthetic URL and opens no browser/listener.

Run `PipeProbe.exe client <pipe-name>`. Its successful standard output is exactly the returned URL and newline, for the parent to open in the browser. Do not capture this output into persistent logs in a real implementation. Diagnostics use stderr and redact the account SID. The parent must terminate and reap the server in `finally`; `probe.py` demonstrates this. The bridge deliberately remains available while the parent needs it and does not become an installed daemon.

## Mechanism

- Server creation uses native `CreateNamedPipeW`, `PipeOptions.FirstPipeInstance` (the `FILE_FLAG_FIRST_PIPE_INSTANCE` value), overlapped I/O, maximum one instance and `PIPE_REJECT_REMOTE_CLIENTS`. Its explicit protected DACL has exactly one full-control allow ACE for the current Windows user. No default ACL is used. The safe handle is wrapped in `NamedPipeServerStream`.
- This is a **native equivalent of the server-side current-user restriction**, not a call to the managed server constructor with `PipeOptions.CurrentUserOnly`. The native call is necessary here to specify the remote-rejection flag, which the managed constructor does not expose. The restriction is checked again against the actual descriptor before `READY`.
- The client uses the actual managed `PipeOptions.CurrentUserOnly` flag and `TokenImpersonationLevel.Identification`; .NET validates the pipe owner before sending the request. Identification permits identity inspection without granting the server authority to act as the client against other resources.
- After reading the bounded command, `RunAsClient` obtains the connection's client identity. The server requires its own user SID, matching `TokenElevation`, and Identification level before emitting `LAUNCH`. Parent interaction runs after impersonation ends. No credentials or client-provided workspace identity participate.
- The command must be exactly `launch` followed by LF. There is a 32-byte request bound, 4,096-byte response bound and 10-second request/response deadline. The client acknowledges receipt, then the server disconnects and reuses the same handle. It never closes/recreates the pipe between requests.

## Actual observations

| Check | Result |
| --- | --- |
| Same-user launch | Three sequential launches returned each exact parent-supplied URL |
| Competing first-instance server | Rejected, Win32 231 |
| Competing server without first-instance flag | Rejected, Win32 231; maximum one instance enforced |
| Pipe name between launches | Competing server rejected after each of three handoffs |
| Actual DACL | Protected, current-user owner, exactly one explicit current-user full-control allow rule |
| Restricted-token connection | Denied, Win32 5; temporary `CreateRestrictedToken` with disabled maximum privileges and the Restricted Code restricting SID, then reverted/disposed |
| Invalid `launch extra` | Rejected; no `LAUNCH` emitted |
| Cleanup | Helper terminated/reaped; name could be created anew after exit |

Redacted descriptor actually retrieved through `GetAccessControl()`:

```text
O:<CURRENT_USER>D:P(A;;0x1f019f;;;<CURRENT_USER>)
```

The restricted-token observation exercises an actual Windows access check with an extra restricting SID absent from the allow list. It is **not a second Windows account test**. No separate account or alternate-elevation process was available or created. Different-user denial, client rejection of a different-owner server, alternate elevation and actual remote-host connections were not exercised. Remote rejection is explicitly configured through the documented native flag; that is configuration evidence, not a network test.

The trusted boundary remains the Windows user and host. A malicious process under that same user can pre-create a convincing pipe, edit its own ACLs or steal owner-process data; this probe provides no application identity authentication against the owner. Name preemption before startup fails the legitimate server closed, but same-user spoofing is outside the selected boundary. A production implementation still needs deterministic per-workspace name derivation, lifecycle integration, cancellation/availability behavior, separate-user and remote checks, supported Windows validation, and review of the complete browser/API protocol. This subprocess bridge does not establish any browser token lifetime, replay, history, origin, port-isolation or media/event control.

## Primary Microsoft references

Checked 2026-11-17:

- [CreateNamedPipeW](https://learn.microsoft.com/en-us/windows/win32/api/namedpipeapi/nf-namedpipeapi-createnamedpipew): first-instance, instance-count and remote-rejection flags.
- [Named pipe security and access rights](https://learn.microsoft.com/en-us/windows/win32/ipc/named-pipe-security-and-access-rights): explicit descriptors, default permissions and pipe-instance creation rights.
- [PipeOptions](https://learn.microsoft.com/en-us/dotnet/api/system.io.pipes.pipeoptions?view=net-10.0): managed current-user restrictions and first-instance flag.
- [TokenImpersonationLevel](https://learn.microsoft.com/en-us/dotnet/api/system.security.principal.tokenimpersonationlevel?view=net-10.0) and [RunAsClient](https://learn.microsoft.com/en-us/dotnet/api/system.io.pipes.namedpipeserverstream.runasclient?view=net-10.0): connection identity inspection and impersonation boundary.
- [CreateRestrictedToken](https://learn.microsoft.com/en-us/windows/win32/api/securitybaseapi/nf-securitybaseapi-createrestrictedtoken): temporary restricted access tokens.
