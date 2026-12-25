using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using SolidEdgeCommunity.AddIn;
using SolidEdgeMcp.Guide;

namespace SolidEdgeMcp.AddIn
{
    /// <summary>
    /// A guia MCP. O botão do modo atual fica apagado, e é assim que se vê em que modo está. Só estes cliques
    /// mudam o modo; nada do lado do agente chega aqui.
    /// </summary>
    public sealed class McpRibbon : Ribbon
    {
        private const int CmdOn = 1, CmdStatus = 2, CmdWrite = 3, CmdRead = 4, CmdOff = 5, CmdSetup = 6, CmdChat = 7; // ids do Ribbon.xml
        private static readonly List<McpRibbon> All = new List<McpRibbon>(); // uma por ambiente

        public McpRibbon()
        {
            LoadXml(typeof(McpRibbon).Assembly, "SolidEdgeMcp.AddIn.Ribbon.xml");
            All.Add(this);
            Refresh();
        }

        public override void OnControlClick(RibbonControl control)
        {
            try
            {
                if (control.CommandId == CmdSetup) { Open("SolidEdgeMcp.exe", "--configurar"); return; }
                if (control.CommandId == CmdChat) { Open("SolidEdgeMcp.Chat.exe", "--se-pid " + Process.GetCurrentProcess().Id); return; }
                var host = McpAddIn.Host;
                if (host == null) return;
                switch (control.CommandId)
                {
                    case CmdOn:
                        if (host.Mode == GuideMode.Off) host.Mode = GuideMode.Read;
                        break;
                    case CmdRead: host.Mode = GuideMode.Read; break;
                    case CmdOff: host.Mode = GuideMode.Off; break;
                    case CmdWrite: if (ConfirmWrite()) host.Mode = GuideMode.Write; break;
                    case CmdStatus: using (var f = new StatusForm(host)) f.ShowDialog(); break;
                }
                foreach (var r in All) r.Refresh();
            }
            catch (Exception ex)
            {
                GuideLog.Write("comando " + control.CommandId + ": " + ex);
                MessageBox.Show("O comando falhou: " + ex.Message, "MCP", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        /// <summary>As janelas são processos à parte: não prendem o Solid Edge e não mudam o modo da guia.</summary>
        private static void Open(string program, string args)
        {
            var exe = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(typeof(McpRibbon).Assembly.Location), @"..\bin", program));
            if (!File.Exists(exe)) throw new FileNotFoundException("não achei " + exe + ". Rode o instalador de novo.");
            GuideLog.Write("abrindo " + program + " " + args);
            using (Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(exe) })) { }
        }

        private static bool ConfirmWrite()
        {
            return MessageBox.Show(
                "Liberar a ESCRITA para o agente?\n\n"
                + "Ele poderá criar e alterar documentos e gravar arquivos, sem perguntar a cada operação. "
                + "Salve antes o que estiver aberto.\n\n"
                + "Vale até você clicar em \"Somente leitura\" ou \"Desligar\", ou fechar o Solid Edge.",
                "MCP", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
        }

        private void Refresh()
        {
            var host = McpAddIn.Host;
            if (host == null) return;
            foreach (var c in Controls)
            {
                if (c.CommandId == CmdOn) c.Enabled = host.Mode == GuideMode.Off;
                else if (c.CommandId == CmdRead) c.Enabled = host.Mode == GuideMode.Write;
                else if (c.CommandId == CmdWrite) c.Enabled = host.Mode == GuideMode.Read;
                else if (c.CommandId == CmdOff) c.Enabled = host.Mode != GuideMode.Off;
            }
        }
    }

    /// <summary>Estado atual e em que modo a guia nasce quando o Solid Edge abre.</summary>
    internal sealed class StatusForm : Form
    {
        private static readonly string[] Modes = { "Desligado", "Somente leitura", "Escrita liberada" }; // ordem de GuideMode

        internal StatusForm(GuideHost host)
        {
            Text = "MCP"; Font = SystemFonts.MessageBoxFont; ClientSize = new Size(430, 196);
            FormBorderStyle = FormBorderStyle.FixedDialog; StartPosition = FormStartPosition.CenterScreen;
            MaximizeBox = MinimizeBox = ShowInTaskbar = false;

            var what = host.Mode == GuideMode.Off ? "Nenhum agente lê nem altera o Solid Edge por este MCP."
                : host.Mode == GuideMode.Read ? "O agente lê o modelo, mas não altera nada."
                : "O agente lê e altera os documentos abertos.";
            Controls.Add(new Label { Left = 16, Top = 16, Width = 398, Height = 22, Text = "Agora: " + Modes[(int)host.Mode], Font = new Font(Font, FontStyle.Bold) });
            Controls.Add(new Label { Left = 16, Top = 40, Width = 398, Height = 22, Text = what });
            Controls.Add(new Label { Left = 16, Top = 80, Width = 190, Height = 22, Text = "Ao abrir o Solid Edge:" });
            var start = new ComboBox { Left = 210, Top = 76, Width = 204, DropDownStyle = ComboBoxStyle.DropDownList };
            start.Items.AddRange(Modes);
            start.SelectedIndex = (int)GuideSettings.StartMode;
            Controls.Add(start);
            Controls.Add(new Label { Left = 16, Top = 112, Width = 398, Height = 22, Text = "Versão " + McpAddIn.Version, ForeColor = SystemColors.GrayText });
            var ok = new Button { Left = 238, Top = 152, Width = 84, Height = 28, Text = "OK", DialogResult = DialogResult.OK };
            var cancel = new Button { Left = 330, Top = 152, Width = 84, Height = 28, Text = "Cancelar", DialogResult = DialogResult.Cancel };
            Controls.Add(ok); Controls.Add(cancel); AcceptButton = ok; CancelButton = cancel;
            ok.Click += (s, e) =>
            {
                var chosen = (GuideMode)start.SelectedIndex;
                if (chosen == GuideSettings.StartMode) return;
                GuideSettings.StartMode = chosen;
                GuideLog.Write("modo ao abrir o SE passa a ser " + GuideProtocol.NameOf(chosen));
            };
        }
    }
}
