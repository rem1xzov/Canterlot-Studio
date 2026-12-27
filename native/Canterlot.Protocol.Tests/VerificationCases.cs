using Canterlot.Studio;
using System.Text.Json;

internal static class VerificationCases
{
    internal static void Run(Action<bool,string> check){
        const string tap="exit 0\n# tests 3\n# suites 1\n# pass 3\n# fail 0\n# cancelled 0\n# skipped 0\n# todo 0\n";
        static JsonElement Cmd(string cmd)=>JsonSerializer.SerializeToElement(new{command=cmd});
        static bool Pass(string cmd,string output,bool err=false,bool executed=true)=>ProjectTestCommand.Passed(Cmd(cmd),output,err,executed);
        check(Pass("node --test",tap)&&Pass("npm test",tap.Replace("# ","ℹ ").Replace("\n","\r\n")),"Node TAP/spec: positive suite, zero failures, no skipped tests");
        check(!Pass("echo ok",tap)&&!Pass("node --test || echo ok",tap)&&!Pass("npm test -- --help",tap)&&!Pass("node --test",tap,true)&&!Pass("node --test",tap,false,false),"a shell echo, compound/filtered command, rejected or failed launch is not a test receipt");
        check(!Pass("node --test",tap.Replace("3","0"))&&!Pass("node --test",tap.Replace("pass 3","pass 2"))&&!Pass("node --test",tap.Replace("skipped 0","skipped 1"))&&!Pass("node --test","exit 0\nAll tests passed"),"empty, incomplete, skipped or unstructured summary cannot recover a missing report");
        check(Pass("dotnet test","exit 0\nPassed!  - Failed:     0, Passed:     8, Skipped:     0, Total:     8, Duration: 12 ms\n") &&
              !Pass("dotnet test","exit 0\nNo test is available"),"VSTest: positive executed counts, not a build-only success");
        check(Pass("pytest -q","exit 0\n... [100%]\n3 passed in 0.02s\n")&&
            Pass("cargo test","exit 0\ntest result: ok. 8 passed; 0 failed; 0 ignored; 0 measured; 0 filtered out; finished in 0.00s\n") &&
            Pass("go test -v ./...","exit 0\n=== RUN   TestThing\n--- PASS: TestThing (0.00s)\nPASS\nok  testpkg\n"),"known test runner summaries, not arbitrary zero exit");
    }
}
