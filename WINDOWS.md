# Windows x64 build

Install Microsoft's official x64 [.NET 10 Desktop Runtime and ASP.NET Core Runtime](https://dotnet.microsoft.com/en-us/download/dotnet/10.0). Both are required once for the framework-dependent public ZIP; Desktop already provides the base .NET runtime. Use the latest supported 10.0 security patch. If Microsoft .NET 10 SDK/runtime is installed as part of Visual Studio, check `dotnet --list-runtimes` first; install only absent frameworks. The program does not download or silently execute an installer.

For building, use Git, PowerShell 7.4+ and the pinned .NET 10 SDK (10.0.405). In a checkout, run `pwsh ./build.ps1 -Fetch`. If you already have the exact ConexyAI source revision, pass `-Upstream PATH` without `-Fetch`. Use a new `-Output` path to retain previous builds. See [core](core/README.md) and [acceptance](ci/acceptance/README.md).

The Windows ZIP layout is root `Canterlot.Studio.exe`, helper `Canterlot.UpdateHelper.exe` and companion .NET DLL/deps/runtimeconfig files, `canterlot.install.json` listing version and inventory, and `core-host/Harmony.ConexyHost.exe`. Extract the archive into a new dedicated directory owned by the user; do not extract directly into Downloads, Program Files or a project folder. Use a separate folder for projects, settings and personal art.

Canonical release contract: stable tag `vX.Y.Z`, exactly named `Canterlot-Studio-X.Y.Z-win-x64.zip` asset with GitHub SHA-256 digest; no application update on draft, prerelease, missing digest or incompatible format. A local candidate is not a GitHub Release. Publication is gated by an explicit owner release/v0.2.0 branch push (same SHA as main) or manual dispatch on owner main and successful exact-package native tests; no binary is uploaded on PR or failed run.
