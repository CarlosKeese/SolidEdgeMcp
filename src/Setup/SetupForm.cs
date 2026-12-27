using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace SolidEdgeMcp.Setup
{
    /// <summary>
    /// SolidEdgeMcp.exe --configurar: a janela do botão "Configurar IA". Processo à parte: se cair, o Solid Edge não sente.
    /// Só o usuário a abre; nenhuma ferramenta do servidor chega aqui.
    /// </summary>
    internal static class SetupMain
    {
        public const string WindowArg = "--configurar", RemoveArg = "--desligar-ias";

        /// <summary>Quem abre este exe fora da instalação (compilação, ZIP) não deve registrar um caminho que vai sumir.</summary>
        public static string ServerExe()
        {
            var installed = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"SolidEdgeMcp\bin\SolidEdgeMcp.exe");
            return File.Exists(installed) ? installed : typeof(SetupMain).Assembly.Location;
        }

        public static int Window()
        {
            bool first;
            using (new Mutex(true, @"Local\SolidEdgeMcp.Configurar", out first))
            {
                if (!first) { ShowOpen(); return 0; }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new SetupForm(AiClient.All(SetupPaths.ThisUser()), ServerExe()));
            }
            return 0;
        }

        /// <summary>Segundo clique no botão: traz a janela que já está aberta.</summary>
        private static void ShowOpen()
        {
            var h = FindWindow(null, SetupForm.Caption);
            if (h == IntPtr.Zero) return;
            if (IsIconic(h)) ShowWindow(h, 9); // SW_RESTORE
            SetForegroundWindow(h);
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string cls, string title);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr h, int cmd);
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr h);

        /// <summary>Usado pelo desinstalador: tira só as entradas que apontam para este exe. Do Claude quem cuida é o instalar.ps1.</summary>
        public static int RemoveAll(string home)
        {
            var exe = typeof(SetupMain).Assembly.Location;
            foreach (var c in AiClient.All(home == null ? SetupPaths.ThisUser() : SetupPaths.Under(home)).Skip(2))
                try
                {
                    if (c.Look(exe).State != LinkState.On) continue;
                    AiClient.Apply(c.PlanOff());
                    Console.WriteLine("Conexão removida: " + c.Name);
                }
                catch (Exception ex) { Console.WriteLine("Remova à mão o 'solid-edge' de " + c.Files[0] + ": " + ex.Message); }
            return 0;
        }
    }

    internal sealed class SetupForm : Form
    {
        public const string Caption = "Configurar IA para o Solid Edge";
        private readonly List<AiClient> _clients;
        private readonly string _exe;
        private readonly ListView _list = new ListView();
        private readonly CheckBox _readOnly = new CheckBox(), _short = new CheckBox();
        private readonly TextBox _says = new TextBox();
        private readonly Button _on, _off, _test, _copy;

        public SetupForm(List<AiClient> clients, string exe)
        {
            _clients = clients.Where(c => c.Present).ToList(); _exe = exe;
            Text = Caption; Font = SystemFonts.MessageBoxFont; ClientSize = new Size(640, 458);
            FormBorderStyle = FormBorderStyle.FixedDialog; StartPosition = FormStartPosition.CenterScreen; MaximizeBox = false;
            Shown += (s, e) => Activate();

            Controls.Add(new Label { Left = 16, Top = 14, Width = 608, Height = 38, Text = "Programas de IA encontrados neste computador. Ligar dá a eles as ferramentas do Solid Edge e as instruções das skills (ferramenta se_guia)." });
            _list.SetBounds(16, 58, 608, 170); _list.View = View.Details; _list.FullRowSelect = true; _list.MultiSelect = false; _list.HideSelection = false;
            _list.HeaderStyle = ColumnHeaderStyle.Nonclickable;
            _list.Columns.Add("Programa", 220); _list.Columns.Add("Estado", 230); _list.Columns.Add("Acesso", 134);
            _list.SelectedIndexChanged += (s, e) => { _says.Text = ""; Enable(); };
            Controls.Add(_list);

            _readOnly.SetBounds(16, 236, 608, 24); _readOnly.Text = "Esta IA só lê, mesmo com a escrita liberada na guia MCP";
            Controls.Add(_readOnly);
            _short.SetBounds(16, 260, 608, 24); _short.Text = "Lista curta de ferramentas: as do AutoEDM ficam fora da lista, mas continuam disponíveis";
            Controls.Add(_short);

            _on = Add("Ligar...", 16, TurnOn); _off = Add("Desligar...", 138, TurnOff); _test = Add("Testar", 260, Test); _copy = Add("Copiar configuração", 382, Copy, 150);
            var close = Add("Fechar", 538, () => Close(), 86); CancelButton = close;

            _says.SetBounds(16, 338, 608, 104); _says.Multiline = true; _says.ReadOnly = true; _says.ScrollBars = ScrollBars.Vertical; _says.TabStop = false;
            Controls.Add(_says);
            Fill(0);
        }

        private Button Add(string text, int left, Action click, int width = 114)
        {
            var b = new Button { Left = left, Top = 296, Width = width, Height = 30, Text = text };
            b.Click += (s, e) =>
            {
                try { click(); }
                catch (SetupException ex) { Say(ex.Message + (Current == null ? "" : "\n\nPara fazer à mão, use \"Copiar configuração\".")); }
                catch (Exception ex) { Log.Error("configurador: " + ex); Say("Falhou: " + ex.Message); }
            };
            Controls.Add(b);
            return b;
        }

        private AiClient Current { get { return _list.SelectedItems.Count == 0 ? null : _list.SelectedItems[0].Tag as AiClient; } }
        private void Say(string text) { _says.Text = text.Replace("\r\n", "\n").Replace("\n", "\r\n"); }

        private void Fill(int select)
        {
            _list.Items.Clear();
            foreach (var c in _clients)
            {
                var i = c.Look(_exe);
                var row = new ListViewItem(new[] { c.Name, StateText(i), AccessText(i) }) { Tag = c };
                _list.Items.Add(row);
            }
            _list.Items.Add(new ListViewItem(new[] { "Outro programa", "Copie a configuração e cole nele", "" }));
            _list.Items[Math.Min(select, _list.Items.Count - 1)].Selected = true;
            Enable();
        }

        internal static string StateText(LinkInfo i)
        {
            switch (i.State)
            {
                case LinkState.On: return "Ligado";
                case LinkState.OtherPath: return "Ligado a outro caminho";
                case LinkState.Extension: return "Ligado pela extensão";
                case LinkState.Unreadable: return "Não sei ler o arquivo dele";
                default: return "Não ligado";
            }
        }

        internal static string AccessText(LinkInfo i)
        {
            if (i.State == LinkState.Extension) return "Definido no Claude";
            return i.Entry == null ? "" : i.Entry.ReadOnly ? "Só lê" : "Conforme a guia";
        }

        private void Enable()
        {
            var c = Current;
            var i = c == null ? null : c.Look(_exe);
            _on.Enabled = i != null && i.State != LinkState.Extension && i.State != LinkState.Unreadable;
            _on.Text = i != null && i.InFile ? "Atualizar..." : "Ligar...";
            _off.Enabled = i != null && i.InFile && i.State != LinkState.Unreadable;
            _test.Enabled = i != null && (i.Entry != null || i.State == LinkState.Extension);
            _readOnly.Enabled = c == null || _on.Enabled;
            _short.Enabled = _readOnly.Enabled;
            _short.Checked = i != null && i.Entry != null && i.Entry.ShortList;
            _readOnly.Checked = i != null && i.Entry != null && i.Entry.ReadOnly;
            if (i == null) return;
            if (i.Problem != null) Say(i.Problem + "\n" + c.Files[0] + "\n\nNão vou alterar esse arquivo. Para ligar à mão, use \"Copiar configuração\".");
            else if (i.State == LinkState.Extension) Say("A extensão \"Solid Edge\" já faz a ligação. O acesso dela se muda no Claude, em Configurações > Extensões.");
            else if (c.ExtensionExe != null) Say("Há duas instalações do Claude aqui: uma usa a extensão \"Solid Edge\" e a outra, o arquivo de configuração. Os botões mexem só na do arquivo; a extensão se muda no Claude, em Configurações > Extensões.");
            else if (i.State == LinkState.OtherPath) Say("Está ligado a " + i.Entry.Command + "\nAtualizar passa a usar " + _exe);
        }

        private void TurnOn()
        {
            var c = Current; int at = _list.SelectedIndices[0]; bool ro = _readOnly.Checked, few = _short.Checked;
            var plan = c.PlanOn(_exe, ro, few);
            if (plan.Count == 0) { Say("Já está assim. Nada a mudar."); return; }
            var what = plan[0].Command != null ? "Vou rodar o comando do próprio Claude Code:\n\n" + ClaudeCode.CommandLine(_exe, ro, few)
                : "Vou gravar em:\n" + string.Join("\n", plan.Select(x => x.Path)) + "\n\n" + c.Format.Snippet(_exe, ro, few)
                  + "\n\nOs outros servidores não mudam. O arquivo atual fica guardado com o final .solid-edge.bak.";
            if (!Confirm(what)) return;
            Do(plan, at, c.Name + " ligado. " + c.Next + "\n\nDepois, use \"Testar\".");
        }

        private void TurnOff()
        {
            var c = Current; int at = _list.SelectedIndices[0];
            var plan = c.PlanOff();
            if (plan.Count == 0) { Say("Não há nada a tirar."); return; }
            if (!Confirm("Tirar o Solid Edge de " + c.Name + "?\n\nSai só o 'solid-edge' de:\n" + string.Join("\n", plan.Select(x => x.Path)))) return;
            Do(plan, at, c.Name + " desligado. " + c.Next);
        }

        private void Do(List<Change> plan, int at, string done)
        {
            Cursor = Cursors.WaitCursor;
            try { AiClient.Apply(plan); } finally { Cursor = Cursors.Default; }
            Fill(at); Say(done);
        }

        private bool Confirm(string text)
        { return MessageBox.Show(this, text, Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) == DialogResult.OK; }

        private void Copy()
        {
            var c = Current; bool ro = _readOnly.Checked, few = _short.Checked;
            var text = c is ClaudeCode ? ClaudeCode.CommandLine(_exe, ro, few) : (c == null ? new JsonFormat() : c.Format).Snippet(_exe, ro, few);
            Clipboard.SetText(text);
            Say("Copiado. " + (c == null ? "Cole na configuração de MCP do programa. Se ele pedir campo a campo: servidor local (stdio), nome solid-edge."
                : c is ClaudeCode ? "Rode num terminal." : "Junte ao conteúdo de " + c.Files[0]) + "\n\n" + text);
        }

        private void Test()
        {
            var c = Current; var i = c.Look(_exe);
            var e = i.Entry ?? new ServerEntry { Command = c.ExtensionExe };
            Enabled = false; Say("Testando...");
            Task.Factory.StartNew(() => ServerProbe.Run(e)).ContinueWith(t =>
            {
                Enabled = true;
                Say(t.IsFaulted ? "NÃO FUNCIONA: " + t.Exception.GetBaseException().Message
                    : t.Result + (i.Entry == null ? "\nTeste da extensão feito em modo de leitura." : ""));
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }
    }
}
