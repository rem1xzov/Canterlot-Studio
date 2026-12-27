# Pinned local Coder engine

All adapters and build tools in this tree are C#. No Canterlot server, model subscription, interpreter or web entry point is involved. Build from the repository root with Git, PowerShell 7.4+ and a .NET 10 SDK. Use a separate source directory, not the user's coding workspace.

```powershell
./build.ps1 -Fetch
# Or with an existing checkout, without changing its tracked files:
./build.ps1 -Upstream C:\src\ConexyAI-pinned -Output C:\temp\canterlot-new
```

Source revision: `ad30a756dcbf4645275d90815432a26a42fbe92b`. The projection reads Git blobs, not working files. Its allowlist is C# and project files in ConexyAI and ConexyAI.Shared, excluding the web entry point. Configuration, credentials, history and unrelated source are never projected. Reuses all 502 required files; 499 exact, 3 with local-host-only additions (the same boundary used by the earlier host). `verify` rereads Git objects and compares full bytes, including adapted sources; do not distribute the ignored projection or raw build trees. Tests build from a clean checkout. For diagnostics:

```console
dotnet run --project core/Projection -- prepare ../ConexyAI-pinned core/.upstream
dotnet run --project core/Projection -- verify ../ConexyAI-pinned core/.upstream
```

`core-host/Harmony.ConexyHost.exe` is the included framework-dependent .NET process. Its stdio handshake alone doesn't prove a functioning agent; see [native acceptance](../ci/acceptance/README.md).
