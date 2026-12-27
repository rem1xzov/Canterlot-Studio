# Canterlot Studio: Conexy core acceptance

These checks exercise a published host and a real Qt window. They make **no paid model calls**. The two HTTP servers are deterministic OpenAI-compatible test doubles bound to local loopback; credential retrieval is replaced with isolated synthetic values. A transparent Popen observer calls the original function unchanged and records child PIDs; on Linux the test verifies the process actually maps the packaged ConexyAI.dll. Passing is evidence of integration, not of any particular model's reasoning quality, a native OS key vault check, or an OS-level network policy.

Prerequisites: private owner-authorized ConexyAI checkout on commit `ad30a756dcbf4645275d90815432a26a42fbe92b`, .NET 9 SDK/runtime, Node with `node --test` on PATH, Python with this project's Qt dependencies, generated core projection and published host. Follow the main host build instructions first. For portable testing, ensure the built host is the same one actually shipped to users. Tests use disposable profiles and workspaces, never a user's files/keys. Do not copy Conexy sources or output binaries to a public repository.

From Canterlot checkout, with Conexy checked out as a sibling:

```text
dotnet build ../ConexyAI/ConexyAI.Tests/ConexyAI.Tests.csproj -c Release
dotnet ../ConexyAI/ConexyAI.Tests/bin/Release/net9.0/ConexyAI.Tests.dll harness
python ci/acceptance/conexy_provenance.py --harmony . --upstream ../ConexyAI
python ci/acceptance/conexy_ui_acceptance.py --harmony . --upstream ../ConexyAI --original-tests ../ConexyAI/ConexyAI.Tests/bin/Release/net9.0/ConexyAI.Tests.dll
```

If dotnet is not on PATH, add its installation directory to PATH or use the application's self-contained core; `--dotnet` selects which runtime should run the upstream scorer. Qt defaults to offscreen for automation. On Windows this tests the app code on Windows; it does not install an application or test the embedded distribution unless you point it there.

The functional test creates the original ConexyAI `fix-mean-bug` fixture and verifies that the **upstream scorer reports a genuine failure first**. It then clicks Send, rejects one real edit dialog and verifies zero change, starts a new session, permits the proposed edit plus a test run, and checks the final upstream score, unchanged test source, exact one-line file change, user-visible result, and streaming. It changes pony/provider profiles and checks chat-only capability boundaries, distinct key/model routing and isolated turn history; then it stops a pending HTTP call while the provider remains stalled. The synthetic keys must never appear in the transcript or test profile files. Assertions do not depend on diagnostic paths, runtime network access, user shell config, or a particular external API.
