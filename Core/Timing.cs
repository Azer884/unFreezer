using System.Diagnostics;
using System.Threading;

namespace UnFreezer.Core;

internal static class Timing
{
    /// <summary>Precise wait. Returns false if cancelled.</summary>
    public static bool Wait(double ms, CancellationToken t)
    {
        var sw = Stopwatch.StartNew();
        while (true)
        {
            if (t.IsCancellationRequested) return false;
            double rem = ms - sw.Elapsed.TotalMilliseconds;
            if (rem <= 0) return true;
            if (rem > 3) t.WaitHandle.WaitOne((int)(rem - 2));
            else Thread.Yield();
        }
    }
}
