# Native acceptance

Build the actual private Windows package with `pwsh ./build.ps1 -Fetch` from the repository root. CI only verifies it; it does not retain or publish the ZIP.

1. `dotnet run --project ci/acceptance/CoreSmoke -c Release -- wire artifacts/private/package/core-host/Harmony.ConexyHost.exe` verifies the pinned Conexy handshake, SSE response, a real tool round trip, and the final reply over a new loopback-only provider. Its deterministic response is **not** a test of a real paid model.
2. On a disposable native Windows desktop user, run these from the root (not your everyday profile). The test clicks the packaged app, configures its model, sends a request and checks the **visible final answer after an actual workspace read**. It briefly creates local app settings and chat history in that user's profile. Does not read/write credentials or use cloud models. A unique loopback port avoids collisions.
   ```powershell
   $env:CANTERLOT_DISPOSABLE_USER = '1'
   powershell -STA -NoProfile -File ci/acceptance/WindowsUI.ps1 -Package artifacts/private/package -ProviderDll ci/acceptance/CoreSmoke/bin/Release/net9.0/CoreSmoke.dll
   ```
3. Independent upstream test: `dotnet build ../ConexyAI-pinned/ConexyAI.Tests -c Release`, then `dotnet ../ConexyAI-pinned/ConexyAI.Tests/bin/Release/net9.0/ConexyAI.Tests.dll harness`. The production editor does not need the tests, SDK, Node, or PowerShell.

These checks do not prove all workflows, paid-provider compatibility or write permission at every Windows installation location. A Linux cross-build is not a native Windows run. Stable binary release requires review of exact binary rights/notices, native Windows acceptance, and update/relaunch proof with the final package. Read-only CI publishes nothing.
