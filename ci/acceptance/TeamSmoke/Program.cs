if(args.Length!=1)throw new ArgumentException("Supply published Harmony.ConexyHost executable or DLL.");
using var limit=new CancellationTokenSource(TimeSpan.FromMinutes(3));
await using var f=new Fixture(args[0]); await f.Start(); await RepeatCase.Run(f,limit.Token);
await TeamCases.Schedules(limit.Token);
await TeamCases.Wire(f,limit.Token);
await ProjectCases.Run(f,limit.Token);
await WorkerGuardCase.Run(f,limit.Token);
await QaCommandCase.Run(f,limit.Token);

await StrategyCase.Run(f,limit.Token);
await RecoveryCase.Run(f,limit.Token);
