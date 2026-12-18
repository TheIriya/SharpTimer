using SharpTimer;

int passed = 0;
void Check(bool condition, string message)
{
    if (!condition) throw new Exception(message);
    passed++;
}

var startup = new ReplayBotStartup();
int attempts = 0, delays = 0, prepared = 0;
bool result = await startup.Run(() => { prepared++; return Task.FromResult(true); },
    () => Task.FromResult(++attempts == 4), () => { delays++; return Task.CompletedTask; }, CancellationToken.None);
Check(result && prepared == 1 && attempts == 4 && delays == 3,
    "Slow pawn creation retries readiness without spawning extra bots");

attempts = 0;
result = await startup.Run(() => Task.FromResult(true),
    () => Task.FromResult(++attempts == 60), () => Task.CompletedTask, CancellationToken.None);
Check(result && attempts == 60,
    "Map startup can finish after the previous four-second readiness window");

attempts = delays = 0;
result = await startup.Run(() => Task.FromResult(true), () => { attempts++; return Task.FromResult(false); },
    () => { delays++; return Task.CompletedTask; }, CancellationToken.None, maxAttempts: 5);
Check(!result && attempts == 5 && delays == 4, "A missing or dead bot times out instead of waiting forever");

attempts = 0;
result = await startup.Run(() => Task.FromResult(false), () => { attempts++; return Task.FromResult(true); },
    () => throw new Exception("Unexpected delay"), CancellationToken.None);
Check(!result && attempts == 0, "A disabled or invalid setup stops readiness polling");

bool botPrepared = false;
result = await startup.Run(() => { botPrepared = true; return Task.FromResult(true); },
    () => Task.FromResult(true), () => Task.CompletedTask, CancellationToken.None);
Check(result && botPrepared, "The dedicated bot can finish startup and idle while the map has no replay");

var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
Task<bool> active = startup.Run(async () => { entered.SetResult(); await release.Task; return true; },
    () => Task.FromResult(true), () => Task.CompletedTask, CancellationToken.None);
await entered.Task;
bool duplicatePrepared = false;
Task<bool> overlapping = startup.Run(() => { duplicatePrepared = true; return Task.FromResult(true); },
    () => Task.FromResult(true), () => Task.CompletedTask, CancellationToken.None);
Check(!await overlapping && !duplicatePrepared,
    "An overlapping retry cannot queue another bot add while startup is active");
release.SetResult();
Check(await active && !duplicatePrepared, "The active startup completes without a queued duplicate");

using var cancellation = new CancellationTokenSource();
attempts = 0;
try
{
    await startup.Run(() => Task.FromResult(true), () => { attempts++; return Task.FromResult(false); },
        () => { cancellation.Cancel(); return Task.CompletedTask; }, cancellation.Token);
    throw new Exception("Canceled readiness polling completed");
}
catch (OperationCanceledException) { Check(attempts == 1, "Disabling or changing maps stops readiness retries"); }

using var duringPreparation = new CancellationTokenSource();
attempts = 0;
try
{
    await startup.Run(() => { duringPreparation.Cancel(); return Task.FromResult(true); },
        () => { attempts++; return Task.FromResult(true); }, () => Task.CompletedTask, duringPreparation.Token);
    throw new Exception("Canceled preparation started playback");
}
catch (OperationCanceledException) { Check(attempts == 0, "Cancellation during bot creation cannot start playback afterward"); }

try
{
    await startup.Run(() => Task.FromResult(true), () => throw new IOException("Replay failed to load"),
        () => Task.CompletedTask, CancellationToken.None);
    throw new Exception("Read failure was ignored");
}
catch (IOException) { Check(true, "Replay read errors reach the startup error handler"); }
Check(await startup.Run(() => Task.FromResult(true), () => Task.FromResult(true),
    () => Task.CompletedTask, CancellationToken.None), "Startup can be retried after timeout, cancellation or read errors");

Console.WriteLine($"Passed {passed} replay bot startup checks.");
