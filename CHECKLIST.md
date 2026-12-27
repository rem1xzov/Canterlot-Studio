# Release gates
1. Fetch the exact upstream revision and verify the source projection. Never include upstream source, private settings, user files, or model keys in the public source tree.
2. Run the protocol, storage, web and update suites. Run host tests against a loopback model fixture, without spending API credit.
3. Verify the packaged WPF window on a real Windows runner, including opening a workspace, Send and receiving the answer. Verify Windows credentials survive restarting the application.
4. For an update of an installed version, test older installation → detect stable release → user accepts → digest validation → actual app restarts. An offline transaction test is not a live GitHub upgrade.
5. The MIT grant covers the original shell only. Check engine and transitive binary redistribution rights/NOTICE files before publishing a combined release. No official portraits or music in any package.
