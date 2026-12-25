using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using SolidEdgeCommunity.AddIn;
using SolidEdgeMcp.Guide;

namespace SolidEdgeMcp.AddIn
{
    [ComVisible(true)]
    [Guid(ClassId)]
    [ProgId(ProgramId)]
    public sealed class McpAddIn : SolidEdgeAddIn
    {
        public const string ClassId = "A3D4C7E1-5B28-4F96-8C0D-2E71B9F64A53";
        public const string ProgramId = "SolidEdgeMcp.AddIn.McpAddIn";

        internal static GuideHost Host;
        private static IDisposable _instance;

        public override void OnConnection(SolidEdgeFramework.Application application,
            SolidEdgeFramework.SeConnectMode ConnectMode, SolidEdgeFramework.AddIn AddInInstance)
        {
            base.OnConnection(application, ConnectMode, AddInInstance);
            AddInEx.GuiVersion = 10; // incrementar ao mudar Ribbon.xml
            // Não definir AddInInstance.Description: com ela o SE 2026 repete os botões em "Suplementos" (medido em 2026-12-21).
            // O nome no Gerenciador de Suplementos vem do registro (valores 409 e 416 do CLSID).

            var me = typeof(McpAddIn).Assembly;
            int pid = Process.GetCurrentProcess().Id;
            GuideLog.Write("=== guia MCP " + Version + " | " + me.Location + " @ "
                + File.GetLastWriteTime(me.Location).ToString("yyyy-MM-dd HH:mm:ss") + " | pid=" + pid);

            var start = GuideSettings.StartMode;
            Host = new GuideHost(GuideProtocol.PipeFor(pid), Version, start, GuideLog.Write);
            GuideLog.Write("modo inicial: " + GuideProtocol.NameOf(start));

            // Sem o registro a guia funciona igual; só a escolha entre dois Solid Edge volta a depender do nome dos documentos.
            try { _instance = InstanceRot.Register(pid, application); GuideLog.Write("registrado no Windows como " + InstanceRot.NameFor(pid)); }
            catch (Exception ex) { GuideLog.Write("registro no Windows: " + ex.Message); }
        }

        public override void OnConnectToEnvironment(SolidEdgeFramework.Environment environment, bool firstTime) { }

        public override void OnCreateRibbon(RibbonController controller, Guid environmentCategory, bool firstTime)
        {
            GuideLog.Write("ribbon " + environmentCategory + ", primeira vez=" + firstTime + ", GuiVersion=" + AddInEx.GuiVersion);
            try { controller.Add<McpRibbon>(environmentCategory, firstTime); }
            catch (Exception ex) { GuideLog.Write("ribbon " + environmentCategory + ": " + ex); throw; }
        }

        public override void OnDisconnection(SolidEdgeFramework.SeDisconnectMode DisconnectMode)
        {
            var i = _instance; _instance = null;
            if (i != null) { try { i.Dispose(); } catch (Exception ex) { GuideLog.Write("registro no Windows: " + ex.Message); } }
            var h = Host; Host = null;
            if (h != null) h.Dispose();
            GuideLog.Write("=== encerrada (" + DisconnectMode + ")");
        }

        internal static string Version { get { return typeof(McpAddIn).Assembly.GetName().Version.ToString(3); } }
    }

    internal static class GuideLog
    {
        private static readonly object Gate = new object();
        internal static string Folder
        { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SolidEdgeMcp"); } }

        internal static void Write(string text)
        {
            try
            {
                var dir = Path.Combine(Folder, "logs");
                Directory.CreateDirectory(dir);
                lock (Gate)
                    File.AppendAllText(Path.Combine(dir, "Guia_" + DateTime.Now.ToString("yyyyMMdd") + ".log"),
                        DateTime.Now.ToString("HH:mm:ss.fff ") + text + Environment.NewLine);
            }
            catch { }
        }
    }

    /// <summary>guia.cfg: uma linha "inicio=desligado|leitura|escrita". Sem arquivo, ou ilegível: somente leitura.</summary>
    internal static class GuideSettings
    {
        private static string FilePath { get { return Path.Combine(GuideLog.Folder, "guia.cfg"); } }

        internal static GuideMode StartMode
        {
            get
            {
                try
                {
                    foreach (var l in File.ReadAllLines(FilePath))
                    {
                        GuideMode m;
                        if (l.StartsWith("inicio=") && GuideProtocol.TryName(l.Substring(7).Trim(), out m)) return m;
                    }
                }
                catch { }
                return GuideMode.Read;
            }
            set
            {
                Directory.CreateDirectory(GuideLog.Folder);
                File.WriteAllText(FilePath, "inicio=" + GuideProtocol.NameOf(value) + Environment.NewLine);
            }
        }
    }
}
