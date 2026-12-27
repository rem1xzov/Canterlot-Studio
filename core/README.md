# Reproduce the local host

From the repository root, clone exactly the pinned owner-provided revision with
`python core/fetch.py --checkout ../ConexyAI-pinned --prepare` (or use
`python core/prepare.py PATH_TO_EXISTING_PINNED_CHECKOUT`) and run
`python core/build.py --restore` with .NET 9 SDK. No credential file or
upstream git history is published. Only Canterlot's own SDK project and
adapters are checked in. The generated engine and binaries stay ignored.
Preparation requires a fresh .upstream directory; do not erase an unrelated
workspace. Rebuilds can use the existing verified projection without fetching.

A framework-dependent output contains managed DLLs only; it needs the .NET
and ASP.NET Core 9 shared frameworks. The real application launches stdio;
starting the DLL alone and seeing a hello frame is only a smoke test, not
evidence of an agent task succeeding.
