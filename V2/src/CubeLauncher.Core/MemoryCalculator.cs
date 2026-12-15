namespace CubeLauncher.Core;

/// <summary>Automatic memory sizing: leave headroom for the OS, cap 32-bit Java.</summary>
public static class MemoryCalculator
{
    public const int MinAllocatableMb = 512;
    public const int Max32BitMb = 1536;

    public sealed record Result(int AllocMb, int ReserveMb, int UsedMb, bool CappedBy32Bit);

    /// <param name="totalMb">Physical memory of the machine.</param>
    /// <param name="freeMb">Currently free physical memory.</param>
    /// <param name="is32BitJava">32-bit Java caps the heap at roughly 1.5 GB regardless.</param>
    public static Result Auto(long totalMb, long freeMb, bool is32BitJava)
    {
        if (totalMb <= 0) totalMb = 4096;
        if (freeMb < 0) freeMb = 0;

        // Reserve 1/4 of RAM for the OS, between 1.5 and 4 GB.
        var reserve = (long)Math.Round(Math.Clamp(totalMb / 4.0, 1536, 4096));
        var alloc = Math.Max(MinAllocatableMb, totalMb - reserve);

        // Never promise more than is actually free minus half the reserve.
        var ceiling = freeMb - reserve / 2;
        if (ceiling > 0) alloc = Math.Max(MinAllocatableMb, Math.Min(alloc, ceiling));

        var capped = false;
        if (is32BitJava && alloc > Max32BitMb)
        {
            alloc = Max32BitMb;
            capped = true;
        }

        return new Result((int)alloc, (int)reserve, (int)Math.Min(totalMb, totalMb - freeMb), capped);
    }
}
