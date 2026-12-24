using System;
using System.Globalization;
using System.IO;
using System.Threading;
using StudyBible.Data;

// Helper process driven by ModuleCacheEvictionRaceTests. Modes:
//   evict <dir>  -- calls ModuleCache.Evict(cache, 1) until .done exists
//   reader <dir> -- calls ModuleReader.Open(source, cache, 1) until .done exists
//   idle <dir>   -- stays alive without touching any cache directory until .done exists
var mode = args[0];
var dir = args[1];
var cache = Path.Combine(dir, "cache");
var source = Path.Combine(dir, "worker.sbz");
var ready = Path.Combine(dir, "worker.ready");
var done = Path.Combine(dir, "worker.done");
var count = Path.Combine(dir, "worker." + mode + ".count");
var failure = Path.Combine(dir, "worker.failure");

File.WriteAllText(ready, "1");
var ops = 0;
try
{
    while (!File.Exists(done))
    {
        if (mode == "idle")
        {
            ops = 1;
            PublishCount();
            Thread.Sleep(20);
            continue;
        }
        if (mode == "evict")
        {
            ModuleCache.Evict(cache, 1L);
        }
        else
        {
            using var reader = ModuleReader.Open(source, cache, 1L);
            if (reader.Meta.Id != "oracle-test")
            {
                throw new InvalidDataException("unexpected module id " + reader.Meta.Id);
            }
        }
        ops++;
        // Atomic rename so the parent never reads a truncated counter.
        PublishCount();
    }
}
catch (Exception e)
{
    File.WriteAllText(failure, e.GetType().FullName + ": " + e.Message);
    return 1;
}
PublishCount();
return 0;

void PublishCount()
{
    var tmp = count + ".tmp." + Environment.ProcessId;
    for (var attempt = 0; ; attempt++)
    {
        try
        {
            File.WriteAllText(tmp, ops.ToString(CultureInfo.InvariantCulture));
            File.Move(tmp, count, overwrite: true);
            return;
        }
        catch (Exception e) when (attempt < 25 && e is IOException or UnauthorizedAccessException)
        {
            // On Windows the parent may still have the counter open for reading.
            Thread.Sleep(5);
        }
    }
}
