// Reads every CPU core's temperature (Intel) and shares the hottest one (the figure Core Temp shows)
// plus the package sensor. Access goes through the signed PawnIO driver; DeskShelf can only read the result.
// Runs elevated from the scheduled task "DeskShelf Sensors"; DeskShelf itself stays a normal, non-admin app.
using System;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;

static class DeskShelfSensor
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr LoadLibrary(string p);
    [DllImport("PawnIOLib.dll")] static extern int pawnio_open(out IntPtr h);
    [DllImport("PawnIOLib.dll")] static extern int pawnio_load(IntPtr h, byte[] blob, UIntPtr size);
    [DllImport("PawnIOLib.dll", CharSet = CharSet.Ansi)] static extern int pawnio_execute(IntPtr h, string name, ulong[] i, UIntPtr ni, ulong[] o, UIntPtr no, out UIntPtr ret);
    [DllImport("PawnIOLib.dll")] static extern int pawnio_close(IntPtr h);
    [DllImport("kernel32.dll")] static extern IntPtr GetCurrentThread();
    [DllImport("kernel32.dll")] static extern UIntPtr SetThreadAffinityMask(IntPtr t, UIntPtr mask);
    static IntPtr dev;

    // IA32_THERM_STATUS is per core, so the reading thread has to visit each one. Bits 22:16 = degrees below the limit, bit 31 = valid.
    static double HottestCore(double tj)
    {
        double max = double.NaN; ulong v; int n = Math.Min(64, Environment.ProcessorCount);
        for (int i = 0; i < n; i++)
        {
            if (SetThreadAffinityMask(GetCurrentThread(), (UIntPtr)(1UL << i)) == UIntPtr.Zero || !Msr(0x19C, out v) || (v & 0x80000000) == 0) continue;
            double t = tj - ((v >> 16) & 0x7F); if (double.IsNaN(max) || t > max) max = t;
        }
        return max;
    }

    static bool Msr(uint reg, out ulong v)
    {
        var o = new ulong[1]; UIntPtr n;
        int hr = pawnio_execute(dev, "ioctl_read_msr", new ulong[] { reg }, (UIntPtr)1, o, (UIntPtr)1, out n);
        v = o[0]; return hr >= 0;
    }
    static bool Open()
    {
        if (pawnio_open(out dev) < 0) return false;
        var blob = File.ReadAllBytes(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "IntelMSR.bin"));
        if (pawnio_load(dev, blob, (UIntPtr)blob.Length) >= 0) return true;
        pawnio_close(dev); return false;
    }
    static int Main()
    {
        bool first; var one = new Mutex(true, "Local\\DeskShelfSensorOnce", out first);
        if (!first) return 0;
        if (LoadLibrary(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PawnIO", "PawnIOLib.dll")) == IntPtr.Zero) return 2;
        for (int i = 0; !Open(); i++) { if (i == 10) return 3; Thread.Sleep(3000); }
        Thread.BeginThreadAffinity();
        ulong v; double tj = 100;
        if (Msr(0x1A2, out v) && ((v >> 16) & 0xFF) > 50) tj = (v >> 16) & 0xFF; // IA32_TEMPERATURE_TARGET

        var sec = new MemoryMappedFileSecurity();
        sec.AddAccessRule(new AccessRule<MemoryMappedFileRights>(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), MemoryMappedFileRights.FullControl, AccessControlType.Allow));
        sec.AddAccessRule(new AccessRule<MemoryMappedFileRights>(new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null), MemoryMappedFileRights.Read, AccessControlType.Allow));
        using (var mm = MemoryMappedFile.CreateOrOpen("Local\\DeskShelfSensor", 64, MemoryMappedFileAccess.ReadWrite, MemoryMappedFileOptions.None, sec, HandleInheritability.None))
        using (var a = mm.CreateViewAccessor())
            while (true)
            {
                // IA32_PACKAGE_THERM_STATUS: bits 22:16 = degrees below the limit
                double core = HottestCore(tj);
                if (Msr(0x1B1, out v)) a.Write(16, tj - ((v >> 16) & 0x7F));
                if (!double.IsNaN(core)) { a.Write(8, core); a.Write(0, DateTime.UtcNow.Ticks); }
                Thread.Sleep(1000);
                GC.KeepAlive(one);
            }
    }
}
