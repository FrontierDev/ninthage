using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    internal sealed class ErosionMemoryGuard : IDisposable
    {
        internal const string SAFETY_FAULT = "NinthAge.WorldEditorV2.ErosionSafetyFault";
        internal const long MIB = 1024L * 1024L;
        internal const long GIB = 1024L * MIB;
        internal const long MIN_COMMIT = 1 * GIB;
        internal const long MAX_GROWTH = GIB;
        internal const long RESERVE = 512 * MIB;
        internal const long MAX_WORKSPACE = 320 * MIB;
        private const long MAX_GPU = 64 * MIB;

        internal readonly struct Sample
        {
            internal readonly long Limit, Charge, Available, Private, Working, Managed;
            internal readonly int Handles;
            internal long Headroom => Math.Max(0L, Limit - Charge);

            internal Sample(long limit, long charge, long available,
                long privateBytes, long working, long managed, int handles)
            {
                Limit = limit; Charge = charge; Available = available;
                Private = privateBytes; Working = working; Managed = managed;
                Handles = handles;
            }
        }

#if UNITY_EDITOR_WIN
        [StructLayout(LayoutKind.Sequential)]
        private struct PerformanceInformation
        {
            internal uint Size;
            internal UIntPtr CommitTotal, CommitLimit, CommitPeak;
            internal UIntPtr PhysicalTotal, PhysicalAvailable, SystemCache;
            internal UIntPtr KernelTotal, KernelPaged, KernelNonpaged, PageSize;
            internal uint HandleCount, ProcessCount, ThreadCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ProcessMemoryCounters
        {
            internal uint Size, PageFaultCount;
            internal UIntPtr PeakWorkingSet, WorkingSet, PeakPagedPool, PagedPool;
            internal UIntPtr PeakNonpagedPool, NonpagedPool, Pagefile, PeakPagefile, Private;
        }

        [DllImport("psapi.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetPerformanceInfo(
            out PerformanceInformation info, uint size);

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentProcess();

        [DllImport("psapi.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetProcessMemoryInfo(IntPtr process,
            out ProcessMemoryCounters counters, uint size);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetProcessHandleCount(IntPtr process, out uint count);
#endif
        private readonly Process _process;
        internal Sample Baseline { get; }
        internal Sample Last { get; private set; }
        internal long PeakPrivate { get; private set; }
        internal long PeakCommit { get; private set; }
        internal long PeakManaged { get; private set; }
        internal int PeakHandles { get; private set; }
        internal long MinHeadroom { get; private set; }
        internal long MinAvailable { get; private set; }
        internal bool RuntimeFault { get; private set; }
        internal bool PressureFault { get; private set; }
        internal long Growth => Math.Max(0L, PeakPrivate - Baseline.Private);

        private static Sample Read(Process process)
        {
#if UNITY_EDITOR_WIN
            if (!GetPerformanceInfo(out var p,
                    (uint)Marshal.SizeOf<PerformanceInformation>()))
                throw new InvalidOperationException(
                    $"GetPerformanceInfo failed: {Marshal.GetLastWin32Error()}");
            var page = p.PageSize.ToUInt64();
            long Bytes(UIntPtr count) => checked((long)(count.ToUInt64() * page));
            var limit = Bytes(p.CommitLimit);
            var charge = Bytes(p.CommitTotal);
            var available = Bytes(p.PhysicalAvailable);
            if (page == 0 || limit <= 0 || available > Bytes(p.PhysicalTotal))
                throw new InvalidOperationException("Invalid Windows memory counters.");
            var currentProcess = GetCurrentProcess();
            if (!GetProcessMemoryInfo(currentProcess, out var memory,
                    (uint)Marshal.SizeOf<ProcessMemoryCounters>()))
                throw new InvalidOperationException($"GetProcessMemoryInfo failed: {Marshal.GetLastWin32Error()}");
            if (!GetProcessHandleCount(currentProcess, out var handles))
                throw new InvalidOperationException($"GetProcessHandleCount failed: {Marshal.GetLastWin32Error()}");
            var privateBytes = checked((long)memory.Private.ToUInt64());
            var working = checked((long)memory.WorkingSet.ToUInt64());
            if (privateBytes <= 0 || working <= 0 || handles == 0)
                throw new InvalidOperationException("Invalid Windows process memory counters.");
            return new Sample(limit, charge, available, privateBytes, working,
                GC.GetTotalMemory(false), checked((int)handles));
#else
            throw new PlatformNotSupportedException(
                "Erosion memory safety currently requires Windows.");
#endif
        }

        internal static Sample Inspect()
        {
            using var process = Process.GetCurrentProcess();
            return Read(process);
        }

        internal ErosionMemoryGuard(long workspaceBytes, long gpuBytes)
        {
            _process = Process.GetCurrentProcess();
            try
            {
                Baseline = Last = Read(_process);
                PeakPrivate = Last.Private; PeakCommit = Last.Charge;
                PeakManaged = Last.Managed; PeakHandles = Last.Handles;
                MinHeadroom = Last.Headroom; MinAvailable = Last.Available;
                var gpuLimit = Math.Min(MAX_GPU,
                    (long)SystemInfo.graphicsMemorySize * MIB / 16);
                if (workspaceBytes < 0 || workspaceBytes > MAX_WORKSPACE
                    || gpuBytes < 0 || gpuBytes > gpuLimit
                    || (gpuBytes > 0 && !SystemInfo.supportsComputeShaders)
                    || Last.Headroom < MIN_COMMIT + RESERVE + workspaceBytes)
                    throw new InvalidOperationException(
                        "Erosion memory admission refused. " + Report());
            }
            catch { _process.Dispose(); throw; }
        }

        internal void Check(string phase)
        {
            try
            {
                Last = Read(_process);
                PeakPrivate = Math.Max(PeakPrivate, Last.Private);
                PeakCommit = Math.Max(PeakCommit, Last.Charge);
                PeakManaged = Math.Max(PeakManaged, Last.Managed);
                PeakHandles = Math.Max(PeakHandles, Last.Handles);
                MinHeadroom = Math.Min(MinHeadroom, Last.Headroom);
                MinAvailable = Math.Min(MinAvailable, Last.Available);
            }
            catch { RuntimeFault = true; throw; }
            if (Last.Headroom < MIN_COMMIT || Growth > MAX_GROWTH)
            {
                PressureFault = true;
                throw new InvalidOperationException(
                    $"Erosion memory limit reached during {phase}. " + Report());
            }
        }

        internal string Report() =>
            $"Commit {Last.Charge / MIB:N0}/{Last.Limit / MIB:N0} MiB; " +
            $"headroom {Last.Headroom / MIB:N0} MiB (min {MinHeadroom / MIB:N0}); " +
            $"available RAM {Last.Available / MIB:N0} MiB (min {MinAvailable / MIB:N0}); " +
            $"private {Last.Private / MIB:N0} MiB (baseline {Baseline.Private / MIB:N0}, peak growth {Growth / MIB:N0}); " +
            $"managed {Last.Managed / MIB:N0} MiB (baseline {Baseline.Managed / MIB:N0}, peak {PeakManaged / MIB:N0}); " +
            $"handles {Last.Handles}/{PeakHandles} (baseline {Baseline.Handles}).";

        public void Dispose() => _process.Dispose();
    }
}
