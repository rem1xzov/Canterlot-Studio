# Release gates
1. Pinned upstream object and provenance verified; clean checkout builds without any Conexy deployment settings.
2. Run the separate upstream harness suite, Qt bridge tests, and real Qt/managed-host acceptance with synthetic credentials.
3. Verify on a native Windows machine: source setup, launch, cancellation, project approval, and vault/restart. Linux/Qt offscreen is not Windows verification.
4. No automatic release or artifact upload. Only prepare private QA by explicit request.
5. Before any public binary, review all engine, Qt, .NET, Python, dependency and asset rights and the exact binary manifest. A public source push is not that authorization.
