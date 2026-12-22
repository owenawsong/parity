using WPods.Nearby;
using Failure = WPods.Nearby.NearbyScanRecovery.Failure;

var pair = new NearbyReconnect();
void Check(bool held, string scenario)
{
    if (pair.Held != held) throw new InvalidOperationException(scenario);
    Console.WriteLine(scenario);
}

pair.ObserveLid(true);
Check(false, "Normal first discovery can auto-connect");
pair.Hold(knownClosed: false);
pair.ObserveLid(true);
pair.ObserveLid(true);
Check(true, "Rediscovering an open case after radio silence respects Disconnect");
pair.ObserveLid(false);
Check(true, "A closed case keeps the disconnect hold");
pair.ObserveLid(true);
Check(false, "A witnessed close and reopen allows the next connection");
pair.Hold(knownClosed: true);
pair.ObserveLid(true);
Check(false, "Opening a case known closed at disconnect allows the next connection");
pair.Hold(knownClosed: true);
pair.Hold(knownClosed: false);
pair.ObserveLid(true);
Check(true, "A newer Disconnect supersedes an older closing");
pair.EndHeadphoneVisit();
Check(false, "Lidless headphones can auto-connect on their next visit");

var signal = new CaseSignalTrend();
string? trend = null;
for (int i = 0; i < 9; i++)
    trend = signal.Update(1, true, i * 1000, i < 5 ? -80 : -70, i * 1000);
if (trend != "stronger" || signal.Update(1, true, 8000, -70, 13000) != null)
    throw new Exception("Signal trend or expiry");
for (int i = 20; i < 29; i++)
    trend = signal.Update(1, true, i * 1000, i < 25 ? -62 : -76, i * 1000);
if (trend != "weaker" || signal.Update(1, false, 29000, -95, 29000) != null)
    throw new Exception("Trend mixed the case with an earbud");
for (int i = 0; i < 15; i++)
    if (signal.Update(2, false, 30000, -95, 30000 + i*200) != null)
        throw new Exception("Repeated polls counted as packets");
Console.WriteLine("Case signal trends distinguish fresh sustained changes, signal source and duplicate polls.");

var scan = new NearbyScanRecovery();
long tick = 0;
NearbyScanRecovery.Retry Fail(Failure reason, int expectedMs, int duration = 1, bool active = false, bool received = false)
{
    tick += duration;
    var scheduled = scan.Schedule(tick, reason, active, received);
    if (scheduled is not { } retry || retry.DelayMs != expectedMs || !scan.IsCurrent(retry))
        throw new Exception($"Unexpected recovery delay for {reason}: {scheduled}");
    if (scan.Schedule(tick, reason, active, received) != null)
        throw new Exception("Repeated stop notification queued a second restart.");
    return retry;
}
void Retry(NearbyScanRecovery.Retry ticket)
{
    tick += ticket.DelayMs;
    if (!scan.IsCurrent(ticket)) throw new Exception("Lost the scheduled retry.");
    scan.Begin(tick, retry: true, resetAdapter: false);
    if (scan.IsCurrent(ticket)) throw new Exception("Consumed retry could fire twice.");
}

scan.Begin(tick, retry: false, resetAdapter: true);
Retry(Fail(Failure.Start, 750)); // Both Windows and the native fallback rejected startup.
Retry(Fail(Failure.CleanStop, 1500));
if (scan.LegacyOnly || scan.CheckAdapter) throw new Exception("A single stop disabled extended scans.");
Retry(Fail(Failure.CleanStop, 3000));
if (!scan.LegacyOnly || !scan.CheckAdapter) throw new Exception("Repeated empty starts never changed strategy.");
Retry(Fail(Failure.NoAdapter, 60_000));
foreach (int delay in new[] { 12_000, 24_000, 48_000, 60_000 })
    Retry(Fail(Failure.Stopped, delay));
var pending = Fail(Failure.Stopped, 60_000);
if (pending.Report) throw new Exception("Idle retries kept flooding the log.");
scan.Begin(tick + 1, retry: false, resetAdapter: true);
if (scan.IsCurrent(pending) || scan.LegacyOnly || scan.PassiveOnly || scan.CheckAdapter)
    throw new Exception("The new adapter inherited a pending retry or old radio restrictions.");
Retry(Fail(Failure.Unsupported, 750, active: true));
if (!scan.LegacyOnly || scan.PassiveOnly) throw new Exception("Finder lost active scanning prematurely.");
Retry(Fail(Failure.Unsupported, 1500, active: true));
if (!scan.PassiveOnly) throw new Exception("Unsupported active scans didn't fall back to passive.");
Retry(Fail(Failure.Stopped, 750, duration: 18_000));
Retry(Fail(Failure.CleanStop, 750, received: true));
var beforeWake = Fail(Failure.Stopped, 1500);
scan.Begin(tick + 1, retry: false, resetAdapter: true);
if (scan.IsCurrent(beforeWake) || scan.PassiveOnly) throw new Exception("Wake didn't invalidate a stale retry.");
Console.WriteLine("BLE retry passed aborted startup, duplicate stops, missing radio, compatibility fallback, adapter return and wake.");
