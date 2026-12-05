// The machine's calibration for tools/Performance-Tests.ps1 (compiled by Add-Type, run in the script's own process: nothing
// of it is in ShareX). A fixed amount of work of each kind, timed, so the test can scale its time limits by how fast the
// machine is right now (its clock state, its power source, its disk). Each measure is the best of several rounds after
// a first one not counted: the work is fixed, so the fastest round is the machine's speed, the others its noise.
// - CpuMs: integer work on one thread, in the first level cache (the processor's clock).
// - MemoryMs: a copy through a buffer larger than the processor's caches, and a chain of dependent reads across it (the
//   memory's bandwidth and its latency: what loading a process's code and data waits on).
// - DiskMs: a file read past the system's file cache (the disk itself).

using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

public static class ShareXCalibration
{
    private const int Rounds = 7;

    // Larger than any laptop or desktop processor's last level cache.
    private const int MemoryBytes = 64 << 20;

    // The file read past the cache needs aligned buffers and offsets.
    private const int DiskBytes = 32 << 20;
    private const int DiskChunk = 1 << 20;

    // FILE_FLAG_NO_BUFFERING, which FileOptions does not name.
    private const FileOptions NoBuffering = (FileOptions)0x20000000;

    /// <summary>CpuMs, MemoryMs and DiskMs; the disk's file goes in the given folder (on the runs' volume).</summary>
    public static unsafe double[] Run(string folder)
    {
        var cpu = BestOf(() => CpuWork());

        var source = (byte*)NativeMemory.AlignedAlloc(MemoryBytes, 4096);
        var target = (byte*)NativeMemory.AlignedAlloc(MemoryBytes, 4096);
        var file = Path.Combine(folder, "calibration.bin");
        try
        {
            PrepareMemory(source);
            var memory = BestOf(() => MemoryWork(source, target));

            // The file written once and flushed to the disk, then read past the cache in each round.
            new Span<byte>(source, DiskBytes).Fill(0x5A);
            using (var handle = File.OpenHandle(file, FileMode.Create, FileAccess.Write, FileShare.None, FileOptions.WriteThrough))
            {
                RandomAccess.Write(handle, new ReadOnlySpan<byte>(source, DiskBytes), 0);
                RandomAccess.FlushToDisk(handle);
            }

            var disk = BestOf(() => DiskWork(file, target));
            return new[] { cpu, memory, disk };
        }
        finally
        {
            NativeMemory.AlignedFree(source);
            NativeMemory.AlignedFree(target);
            File.Delete(file);
        }
    }

    private static double BestOf(Func<long> work)
    {
        var best = double.MaxValue;
        long sink = 0;
        for (var round = 0; round < Rounds; ++round)
        {
            var start = Stopwatch.GetTimestamp();
            sink += work();
            var elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            if (round > 0)
            {
                best = Math.Min(best, elapsed);
            }
        }

        GC.KeepAlive(sink);
        return best;
    }

    // A pseudo-random sequence (xorshift), multiplications, a table read and a branch that depends on the data, each step
    // on the previous one. Optimized from its first call (no tiered compilation between rounds).
    [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
    private static long CpuWork()
    {
        Span<uint> table = stackalloc uint[256];
        for (var i = 0; i < table.Length; ++i)
        {
            table[i] = (uint)i * 2654435761u;
        }

        uint x = 2463534242;
        uint sum = 0;
        for (var i = 0; i < 40_000_000; ++i)
        {
            x ^= x << 13;
            x ^= x >> 17;
            x ^= x << 5;
            var value = table[(int)(x & 0xFF)] * (x | 1);
            sum = (x & 0x100) != 0 ? sum + value : sum ^ (value >> 3);
        }

        return sum;
    }

    // Each int slot holds the index of the next one to read, in a single random cycle through all of them (Sattolo's
    // shuffle): every read waits for the previous one and misses the caches.
    private static unsafe void PrepareMemory(byte* source)
    {
        var slots = new Span<int>(source, MemoryBytes / sizeof(int));
        for (var i = 0; i < slots.Length; ++i)
        {
            slots[i] = i;
        }

        var random = new Random(12345);
        for (var i = slots.Length - 1; i > 0; --i)
        {
            var j = random.Next(i);
            (slots[i], slots[j]) = (slots[j], slots[i]);
        }
    }

    // The whole buffer copied twice (bandwidth), then 1,000,000 dependent reads along the chain (latency).
    [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
    private static unsafe long MemoryWork(byte* source, byte* target)
    {
        for (var pass = 0; pass < 2; ++pass)
        {
            Buffer.MemoryCopy(source, target, MemoryBytes, MemoryBytes);
        }

        var slots = (int*)source;
        var next = 0;
        for (var i = 0; i < 1_000_000; ++i)
        {
            next = slots[next];
        }

        return next + target[MemoryBytes - 1];
    }

    // The whole file read past the system's cache, in aligned chunks.
    [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
    private static unsafe long DiskWork(string file, byte* buffer)
    {
        using var handle = File.OpenHandle(file, FileMode.Open, FileAccess.Read, FileShare.Read, NoBuffering | FileOptions.SequentialScan);
        var chunk = new Span<byte>(buffer, DiskChunk);
        long total = 0;
        for (long offset = 0; offset < DiskBytes; offset += DiskChunk)
        {
            total += RandomAccess.Read(handle, chunk, offset);
        }

        return total + buffer[0];
    }
}
