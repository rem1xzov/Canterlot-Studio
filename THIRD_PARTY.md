# Source and distribution boundaries

The MIT LICENSE is for original Canterlot Studio UI, adapters, tests and tooling only. It is not a sublicense for the ConexyAI engine, Microsoft .NET/WPF, NuGet dependencies, character IP, official artwork or external model providers. This is an unofficial fan project, not affiliated with Hasbro; personal avatar files are not included.

The pinned [ConexyAI source](https://github.com/rem1xzov/ConexyAI/tree/ad30a756dcbf4645275d90815432a26a42fbe92b) is separate. This repository provides no new rights to its code; owner authorization is required to redistribute its compiled portions. The local build derives its source from the separately authorized exact checkout. The desktop/web directory includes adapted ConexyAI frontend components and styles from the same revision. The engine is built separately. Official trademark and character-art rights are not granted here.

## Windows portable EXE (0.3.0)

The EXE bundles .NET 10 shared frameworks and host files with LICENSE.txt and ThirdPartyNotices.txt under runtime. WebView2 Runtime is provided by the system. See desktop/assets/licenses for the WebView2 SDK and frontend notices. The bundled Harmony portrait sheet is fan artwork, excluded from the MIT grant. The application stores its unpacked files under the current Windows user profile.

## Legacy Windows ZIP (0.2.x)

The public framework-dependent ZIP requires official Microsoft .NET 10 Desktop Runtime and ASP.NET Core Runtime installers. The ZIP does not republish their shared frameworks, WPF native DirectX redistributables or single-file runtime. It includes the MIT-licensed .NET apphost stub, the original Canterlot and authorized Conexy assemblies, and managed dependencies from the original Conexy project. Individual dependency licenses continue to apply.

`DEPENDENCIES.txt` lists actual resolved dependency identities and the apphost pack, including build-transitive records which need no binary redistribution notice but are conservatively included. `notices/NOTICE-LOCK.json` names the original publisher sources, package hashes, and exact file hashes. The adjacent notice texts come unchanged from packages or pinned upstream license/notice files, including BCrypt source header and jBCrypt notice, PdfPig notices and Swagger UI's embedded license and notice. The locked notice inventory covers the legacy package dependencies.

Before packaging, the build fails on unexpected versions, NuGet content hash differences, changed/missing notice files, unmapped assemblies or any unexpected native DLL. This does not constitute a legal guarantee or replace checking rights for dependencies when updating them. Runtime installation and distribution are separately subject to Microsoft's official terms. See [Windows .NET licensing guidance](https://github.com/dotnet/core/blob/main/license-information-windows.md). Do not use the separately built private self-contained test archive for public distribution without evaluating its additional runtime terms and notices.
