// Checks the registry pins the host declares against contracts.lock.json, the
// one place a system's pins are decided (ADR 0017 of Intropy.Topology).
//
// `task check` runs it with the host's graph on stdin. The topology checks a
// pin's shape only, so a pin re-pinned in the lock but not in Messages.cs, or
// declared with the wrong version, validates there; this fails it here:
//
//   - a message the host declares with a pin the lock does not hold,
//   - a pinned message the host declares without its pin,
//   - a pinned message the host declares with another version.
//
// A pin no declared message uses is not drift: the lock may pin ahead of the
// components. A system without a lock pins nothing. `intropy sys update`
// renders the pins from the lock, which is the fix for any drift reported.
#:property PublishAot=false
#:property ManagePackageVersionsCentrally=false
#:property TreatWarningsAsErrors=false

using System.Text.Json;

if (args.Length != 1)
{
    Console.Error.WriteLine("usage: <graph JSON on stdin> | check-pins <contracts.lock.json>");
    return 2;
}
var lockFile = args[0];

var pins = new Dictionary<string, string>(StringComparer.Ordinal);
if (File.Exists(lockFile))
{
    using var lockDoc = JsonDocument.Parse(File.ReadAllText(lockFile));
    foreach (var pin in lockDoc.RootElement.GetProperty("messages").EnumerateArray())
        pins[pin.GetProperty("message").GetString()!] = pin.GetProperty("schemaVersion").GetString()!;
}

using var graph = JsonDocument.Parse(Console.In.ReadToEnd());
var drift = new List<string>();
var declared = 0;
foreach (var group in graph.RootElement.GetProperty("messagegroups").EnumerateArray())
foreach (var message in group.GetProperty("messages").EnumerateArray())
{
    var name = message.GetProperty("name").GetString()!;
    var schema = message.TryGetProperty("schema", out var s) ? s.GetString() ?? "" : "";
    var pinned = pins.TryGetValue(name, out var pinVersion);
    if (schema != "")
        declared++;
    if (!pinned && schema != "")
        drift.Add($"host declares {name} @ {schema}, which contracts.lock.json does not pin");
    else if (pinned && schema == "")
        drift.Add($"host declares {name} without its pin; the system pins {pinVersion} in contracts.lock.json");
    else if (pinned && schema != pinVersion)
        drift.Add($"host declares {name} @ {schema}; the system pins {pinVersion} in contracts.lock.json");
}

if (drift.Count > 0)
{
    foreach (var d in drift)
        Console.Error.WriteLine($"error: {d}");
    Console.Error.WriteLine("Run `intropy sys update` to render the pins from contracts.lock.json.");
    return 1;
}
Console.WriteLine($"ok: {declared} registry pin(s) match contracts.lock.json.");
return 0;
