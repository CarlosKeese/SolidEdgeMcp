using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using SolidEdgeCommunity.AddIn;
using SolidEdgeMcp.Guide;

namespace SolidEdgeMcp.AddIn
{
    /// <summary>
    /// O estado, para outros add-ins lerem dentro do Solid Edge (AddIn.Object). SÓ LEITURA, de propósito: um agente
    /// alcança este objeto por COM, e qualquer método que mude o modo seria um atalho para a trava.
    /// </summary>
    [ComVisible(true)]
    [ClassInterface(ClassInterfaceType.AutoDispatch)]
    public sealed class EstadoGuia
    {
        private readonly GuideHost _host;
        internal EstadoGuia(GuideHost host) { _host = host; }
        public int Contrato { get { return 1; } }
        /// <summary>"desligado", "leitura" ou "escrita".</summary>
        public string Modo { get { return GuideProtocol.NameOf(_host.Mode); } }
        public int Processo { get { return Process.GetCurrentProcess().Id; } }
    }

    [ComVisible(true)]
    [Guid(ClassId)]
    [ProgId(ProgramId)]
    public sealed class McpAddIn : SolidEdgeAddIn
    {
        public const string ClassId = "3B0E5E53-6C0B-4C2B-9D1B-6A7C0E4F2D11";
        public const string ProgramId = "SolidEdgeMcp.AddIn.McpAddIn";

        internal static GuideHost Host;

        public override void OnConnection(SolidEdgeFramework.Application application,
            SolidEdgeFramework.SeConnectMode ConnectMode, SolidEdgeFramework.AddIn AddInInstance)
        {
            base.OnConnection(application, ConnectMode, AddInInstance);
            AddInEx.GuiVersion = 2; // incrementar ao mudar Ribbon.xml
            try { AddInInstance.Description = "MCP: acesso do Claude ao Solid Edge"; } catch { }

            var me = typeof(McpAddIn).Assembly;
            int pid = Process.GetCurrentProcess().Id;
            GuideLog.Write("=== guia MCP " + Version + " | " + me.Location + " @ "
                + File.GetLastWriteTime(me.Location).ToString("yyyy-MM-dd HH:mm:ss") + " | pid=" + pid);

            var start = GuideSettings.StartMode;
            Host = new GuideHost(GuideProtocol.PipeFor(pid), Version, start, GuideLog.Write);
            GuideLog.Write("modo inicial: " + GuideProtocol.NameOf(start));
            try { AddInInstance.Object = new EstadoGuia(Host); }
            catch (Exception ex) { GuideLog.Write("estado não publicado para outros add-ins: " + ex.Message); }
        }

        public override void OnConnectToEnvironment(SolidEdgeFramework.Environment environment, bool firstTime) { }

        public override void OnCreateRibbon(RibbonController controller, Guid environmentCategory, bool firstTime)
        {
            try { controller.Add<McpRibbon>(environmentCategory, firstTime); }
            catch (Exception ex) { GuideLog.Write("ribbon " + environmentCategory + ": " + ex); throw; }
        }

        public override void OnDisconnection(SolidEdgeFramework.SeDisconnectMode DisconnectMode)
        {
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
