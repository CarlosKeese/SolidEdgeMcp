using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using SolidEdgeMcp.Guide;

namespace SolidEdgeMcp.Com
{
    /// <summary>
    /// Acha a Application de UM Solid Edge, pelo PID. GetActiveObject devolve sempre a primeira instância registrada; as
    /// outras se acham pelo registro que a guia MCP faz com o PID (InstanceRot). Sem ela, sobram os documentos: cada um, salvo
    /// ou não, está na ROT com o próprio nome e leva à sua Application, menos quando o nome se repete em outra instância.
    /// Quem procura nunca se contenta com outra instância: null = não alcançou.
    /// </summary>
    internal static class SeInstances
    {
        private const string AppMoniker = "!{DED89DB0-45B6-11CE-B307-0800363A1E02}"; // SolidEdge.Application

        public static object Find(int pid)
        {
            try
            {
                var app = InstanceRot.Get(pid);
                if (app != null && Se.PidOf(app) == pid) return app;
            }
            catch (Exception ex) { Log.Warn("registro da guia MCP, PID " + pid + ": " + ComErrors.Describe(ex)); }
            foreach (var entry in Running())
            {
                try
                {
                    var app = entry.Key == AppMoniker ? entry.Value : Se.Get(entry.Value, "Application");
                    if (Se.PidOf(app) == pid) return app;
                }
                catch (Exception ex) { Log.Warn("ROT: '" + entry.Key + "': " + ComErrors.Describe(ex)); }
            }
            return null;
        }

        /// <summary>Janelas do Solid Edge abertas neste computador, por PID.</summary>
        public static List<KeyValuePair<int, string>> Open()
        {
            var r = new List<KeyValuePair<int, string>>();
            foreach (var p in Process.GetProcessesByName("Edge"))
                using (p)
                    try { r.Add(new KeyValuePair<int, string>(p.Id, p.MainWindowTitle)); } catch { }
            return r.OrderBy(x => x.Key).ToList();
        }

        /// <summary>Só o que é do Solid Edge: os outros programas da ROT não são tocados.</summary>
        private static IEnumerable<KeyValuePair<string, object>> Running()
        {
            IRunningObjectTable rot; IBindCtx ctx; IEnumMoniker all;
            Marshal.ThrowExceptionForHR(GetRunningObjectTable(0, out rot));
            Marshal.ThrowExceptionForHR(CreateBindCtx(0, out ctx));
            rot.EnumRunning(out all);
            var one = new IMoniker[1];
            while (all.Next(1, one, IntPtr.Zero) == 0)
            {
                string name = null; object o = null;
                try
                {
                    one[0].GetDisplayName(ctx, null, out name);
                    bool isApp = string.Equals(name, AppMoniker, StringComparison.OrdinalIgnoreCase);
                    if (name == null || (!isApp && name.StartsWith("!", StringComparison.Ordinal))) continue;
                    if (rot.GetObject(one[0], out o) != 0 || o == null) continue;
                    if (isApp) name = AppMoniker;
                    else if (!(TypeInfoReader.LibName(o) ?? "").StartsWith("SolidEdge", StringComparison.Ordinal)) continue;
                }
                catch (Exception ex) { Log.Warn("ROT: '" + name + "': " + ex.Message); continue; }
                yield return new KeyValuePair<string, object>(name, o);
            }
        }

        [DllImport("ole32.dll")] private static extern int GetRunningObjectTable(int reserved, out IRunningObjectTable rot);
        [DllImport("ole32.dll")] private static extern int CreateBindCtx(int reserved, out IBindCtx ctx);
    }
}
