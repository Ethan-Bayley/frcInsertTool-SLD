using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text.RegularExpressions;
using System.Threading;
using SolidWorks.Interop.sldworks;

namespace FrcInsert.Cli
{
    /// <summary>A SOLIDWORKS that is already running, and the add-in inside it. Never starts or closes one.</summary>
    sealed class RunningSolidWorks
    {
        const string AddinClsid = "{DBE4B5D0-0B87-49F3-86DB-4A91786179F3}";

        public int Pid;
        public ISldWorks Sw;
        object _addin;

        [DllImport("ole32.dll")] static extern int GetRunningObjectTable(int reserved, out IRunningObjectTable rot);
        [DllImport("ole32.dll")] static extern int CreateBindCtx(int reserved, out IBindCtx ctx);

        /// <summary>Every running SOLIDWORKS, by the "SolidWorks_PID_&lt;pid&gt;" entry each one registers.</summary>
        public static List<RunningSolidWorks> All()
        {
            var found = new List<RunningSolidWorks>();
            GetRunningObjectTable(0, out var rot);
            CreateBindCtx(0, out var ctx);
            rot.EnumRunning(out var monikers);
            var one = new IMoniker[1];
            while (monikers.Next(1, one, IntPtr.Zero) == 0)
            {
                one[0].GetDisplayName(ctx, null, out var name);
                var m = Regex.Match(name ?? "", "SolidWorks_PID_(\\d+)");
                if (!m.Success || found.Any(f => f.Pid == int.Parse(m.Groups[1].Value))) continue;
                try
                {
                    rot.GetObject(one[0], out var obj);
                    if (obj is ISldWorks sw) found.Add(new RunningSolidWorks { Pid = int.Parse(m.Groups[1].Value), Sw = sw });
                }
                catch (COMException) { /* it just closed */ }
            }
            return found;
        }

        /// <summary>The add-in running in this SOLIDWORKS, or null.</summary>
        public object Addin
        {
            get
            {
                if (_addin != null) return _addin;
                try { object o = Sw.GetAddInObject(AddinClsid); _addin = o; }
                catch (COMException) { /* not loaded */ }
                return _addin;
            }
        }

        public object Call(string method, params object[] args) => Invoke(method, BindingFlags.InvokeMethod, args);
        public object Get(string property) => Invoke(property, BindingFlags.GetProperty);

        object Invoke(string member, BindingFlags kind, params object[] args)
        {
            var addin = Addin ?? throw new CliException("The Redbacks add-in isn't running in SOLIDWORKS. Tick Redbacks Design Lib in Tools > Add-Ins.");
            try { return addin.GetType().InvokeMember(member, kind, null, addin, args); }
            catch (TargetInvocationException e) when (e.InnerException != null) { throw e.InnerException; }
        }

        /// <summary>Queues work on SOLIDWORKS' own thread, as a click in the panel does, and waits for its result.</summary>
        public string Run(int timeoutSeconds, string method, params object[] args)
        {
            Call(method, args);
            var end = DateTime.UtcNow.AddSeconds(timeoutSeconds);
            while (true)
            {
                Thread.Sleep(150);
                var result = (string)Get("LastResult");
                if (result.StartsWith("ERROR: ")) throw new CliException(result.Substring(7));
                if (result != "pending") return result;
                if (DateTime.UtcNow > end)
                    throw new CliException($"SOLIDWORKS hasn't finished after {timeoutSeconds} s. It may still be importing, or a dialog may be open in it. Check before trying again, or the part could go in twice.");
            }
        }

        // ------------------------------------------------------------------- busy SOLIDWORKS
        [DllImport("ole32.dll")] static extern int CoRegisterMessageFilter(IMessageFilter filter, out IMessageFilter old);

        [ComImport, Guid("00000016-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMessageFilter
        {
            [PreserveSig] int HandleInComingCall(int type, IntPtr caller, int ticks, IntPtr info);
            [PreserveSig] int RetryRejectedCall(IntPtr callee, int ticks, int reject);
            [PreserveSig] int MessagePending(IntPtr callee, int ticks, int type);
        }

        /// <summary>While SOLIDWORKS is busy (rebuilding, a command running) it turns calls away: try again for a while.</summary>
        sealed class Retry : IMessageFilter
        {
            public int HandleInComingCall(int type, IntPtr caller, int ticks, IntPtr info) => 0;
            public int RetryRejectedCall(IntPtr callee, int ticks, int reject) => reject == 2 && ticks < 60000 ? 250 : -1;
            public int MessagePending(IntPtr callee, int ticks, int type) => 2;
        }

        static IMessageFilter _filter;
        public static void RetryWhenBusy() => CoRegisterMessageFilter(_filter = new Retry(), out _);
    }
}
