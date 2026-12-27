# Native acceptance

Build the actual private Windows package with `pwsh ./build.ps1 -Fetch` from the repository root. Normal push and PR CI only verify the archive. An explicit owner release/v0.2.0 branch push (or workflow-dispatch with publish=true on main) can publish after all checks. The release commit must equal the current main head.

1. `dotnet build ci/acceptance/CoreSmoke -c Release; dotnet ci/acceptance/CoreSmoke/bin/Release/net10.0/CoreSmoke.dll wire artifacts/private/package/core-host/Harmony.ConexyHost.exe` verifies the pinned Conexy handshake, SSE response, a real tool round trip, and the final reply over a new loopback-only provider. Its deterministic response is **not** a test of a real paid model.
2. On a disposable native Windows desktop user, run these from the root (not your everyday profile). The test clicks the packaged app, configures its model, sends a request and checks the **visible final answer after an actual workspace read**. It briefly creates local app settings and chat history in that user's profile. Does not read/write credentials or use cloud models. A unique loopback port avoids collisions.
   ```powershell
   $env:CANTERLOT_DISPOSABLE_USER = '1'
   powershell -STA -NoProfile -File ci/acceptance/WindowsUI.ps1 -Package artifacts/private/package -ProviderDll ci/acceptance/CoreSmoke/bin/Release/net10.0/CoreSmoke.dll
   ```
3. Independent upstream test: `dotnet build ../ConexyAI-pinned/ConexyAI.Tests -c Release`, then `dotnet --fx-version 10.0.16 ../ConexyAI-pinned/ConexyAI.Tests/bin/Release/net9.0/ConexyAI.Tests.dll harness`. The production editor needs the official .NET 10 shared frameworks, but not the tests, SDK, Node, or PowerShell.

These checks do not prove all workflows, paid-provider compatibility or write permission at every Windows installation location. A Linux cross-build is not a native Windows run. Stable binary release requires review of exact binary rights/notices, native Windows acceptance, and update/relaunch proof with the final package. Push and PR CI publish nothing; a explicit owner release/v0.2.0 branch push or workflow-dispatch with publish=true on main publishes only after native verification.
