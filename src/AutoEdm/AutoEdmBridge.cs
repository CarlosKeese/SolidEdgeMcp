using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace SolidEdgeMcp.AutoEdm
{
    /// <summary>O que se sabe da ponte do AutoEDM neste instante.</summary>
    internal enum BridgeState
    {
        /// <summary>No ar, com "Liberar escrita" ligado.</summary>
        Write,
        /// <summary>No ar, em somente-leitura.</summary>
        Read,
        /// <summary>No ar, mas atendendo outro cliente: o modo não dá para saber.</summary>
        Busy,
        /// <summary>No ar, sem resposta a tempo (diálogo aberto no SE) ou resposta ilegível.</summary>
        NoAnswer,
        /// <summary>Add-in carregado no SE, ponte desligada.</summary>
        Off,
        /// <summary>AutoEDM instalado, mas fora do SE agora (SE fechado, ou add-in não carregado).</summary>
        NotLoaded,
        /// <summary>AutoEDM não instalado para este usuário.</summary>
        NotInstalled,
        /// <summary>Não deu para saber se o add-in está carregado.</summary>
        Unknown
    }

    internal enum AddInPresence { NotInstalled, NotLoaded, Loaded, Unknown }

    internal sealed class BridgeReply
    {
        public bool Ok;
        public string Text;
        public string ImageBase64;
        public string ImageMime;
        /// <summary>Objeto do campo "catalog"; null no add-in anterior ao catálogo.</summary>
        public Dictionary<string, object> Catalog;
    }

    /// <summary>A ponte não respondeu; State diz por quê.</summary>
    internal sealed class BridgeDownException : Exception
    {
        public readonly BridgeState State;
        public BridgeDownException(BridgeState state, string message) : base(message) { State = state; }
    }

    /// <summary>
    /// Cliente da ponte do AutoEDM (named pipe, uma linha de JSON por mensagem, contrato v1 — a fonte é
    /// BridgeProtocol.cs, no repositório AutoEDM).
    ///
    /// A ponte atende UM cliente por vez: aqui cada pedido abre a conexão e a fecha, para este servidor
    /// nunca deixar outra sessão (ou o AutoEDM.Mcp) de fora só por estar aberto.
    /// </summary>
    internal sealed class AutoEdmBridge
    {
        public const string DefaultPipeName = "AutoEDM.Bridge.v1";
        public const string AddInGuid = "B8F2B1E6-3C7A-4E2D-9A11-7E5A2C4D9F01";
        public const string CatalogRequest = "autoedm_catalogo";
        private const int ContractVersion = 1;

        private readonly string _pipeName;
        private readonly Func<AddInPresence> _presence;
        private int _nextId;
        /// <summary>Solid Edge que hospedava a ponte no último pedido; 0 = ainda não se sabe.</summary>
        public int HostPid { get; private set; }

        public AutoEdmBridge(string pipeName = null, Func<AddInPresence> presence = null)
        {
            _pipeName = string.IsNullOrEmpty(pipeName) ? DefaultPipeName : pipeName;
            _presence = presence ?? (() => DetectAddIn(null));
        }

        // ------------------------------------------------------------------ pedidos

        /// <summary>Pede algo à ponte. Levanta BridgeDownException quando ela não responde.</summary>
        /// <param name="answerTimeoutMs">Timeout.Infinite para ferramenta: criar eletrodos leva minutos.</param>
        /// <param name="admit">Recebe o processo que hospeda a ponte, antes de o pedido sair; devolve o motivo da recusa, ou null.</param>
        public BridgeReply Send(string tool, string argsJson, int connectTimeoutMs, int answerTimeoutMs, Action<string> onProgress, Func<int, string> admit = null)
        {
            // Asynchronous: sem isto, fechar o pipe não interrompe uma leitura pendente.
            using (var pipe = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut, PipeOptions.Asynchronous))
            {
                try { pipe.Connect(connectTimeoutMs); }
                catch (TimeoutException) { throw Down(PipeIsBusy() ? BridgeState.Busy : FromPresence()); }
                catch (IOException) { throw Down(PipeIsBusy() ? BridgeState.Busy : FromPresence()); }
                catch (UnauthorizedAccessException)
                {
                    throw new BridgeDownException(BridgeState.NoAnswer,
                        "A ponte do AutoEDM recusou a conexão: o Solid Edge e o programa de IA estão em níveis de privilégio diferentes (um como administrador).");
                }

                HostPid = Guide.GuideClient.OwnerOf(pipe);
                var no = admit == null ? null : admit(HostPid);
                if (no != null) return new BridgeReply { Ok = false, Text = no };

                try
                {
                    var utf8 = new UTF8Encoding(false);
                    var reader = new StreamReader(pipe, utf8, false, 4096, true);
                    var writer = new StreamWriter(pipe, utf8, 4096, true) { AutoFlush = true };
                    writer.WriteLine(Json.Serialize(new Dictionary<string, object>
                    {
                        { "id", Interlocked.Increment(ref _nextId) }, { "tool", tool }, { "args", argsJson ?? "{}" },
                        { "progress", onProgress != null }, { "v", ContractVersion }
                    }));

                    while (true)
                    {
                        var read = reader.ReadLineAsync();
                        if (!read.Wait(answerTimeoutMs)) throw Down(BridgeState.NoAnswer);
                        if (read.Result == null)
                            throw new BridgeDownException(BridgeState.NoAnswer,
                                "A ponte do AutoEDM fechou a conexão no meio do pedido (o Solid Edge fechou ou a ponte foi desligada). "
                                + "O pedido PODE ter sido executado: confira o documento antes de repetir.");
                        var msg = Json.Parse(read.Result) as Dictionary<string, object>;
                        if (msg == null) throw Down(BridgeState.NoAnswer);
                        var progress = Json.Str(msg, "progress");
                        if (progress != null)
                        {
                            if (onProgress != null) { try { onProgress(progress); } catch { } }
                            continue;
                        }
                        return new BridgeReply
                        {
                            Ok = Json.Bool(msg, "ok", false),
                            Text = Json.Str(msg, "text"),
                            ImageBase64 = Json.Str(msg, "image"),
                            ImageMime = Json.Str(msg, "mime"),
                            Catalog = Json.Obj(msg, "catalog")
                        };
                    }
                }
                catch (BridgeDownException) { throw; }
                catch (Exception ex)
                {
                    throw new BridgeDownException(BridgeState.NoAnswer,
                        "Falha ao falar com a ponte do AutoEDM: " + ex.GetBaseException().Message);
                }
            }
        }

        /// <summary>
        /// Estado da ponte e modo de escrita, perguntados AGORA: o usuário pode ter clicado em
        /// "Liberar escrita" (ou bloqueado) há um segundo, então nada aqui é guardado.
        /// </summary>
        public BridgeState Probe()
        {
            try
            {
                var r = Send("se_status", "{}", 500, 5000, null);
                return ModeFromStatus(r.Text);
            }
            catch (BridgeDownException ex) { return ex.State; }
        }

        /// <summary>Lê o modo no texto do se_status do add-in. O que não for reconhecido NÃO libera.</summary>
        public static BridgeState ModeFromStatus(string text)
        {
            if (text == null) return BridgeState.NoAnswer;
            foreach (var raw in text.Split('\n'))
            {
                var line = raw.Trim();
                if (line.StartsWith("estado: ", StringComparison.Ordinal))
                {
                    try
                    {
                        var ponte = Json.Str(Json.Parse(line.Substring(8)) as Dictionary<string, object>, "ponte");
                        return ponte == "escrita" ? BridgeState.Write : ponte == "leitura" ? BridgeState.Read : BridgeState.NoAnswer;
                    }
                    catch { return BridgeState.NoAnswer; }
                }
            }
            // Add-in anterior à linha de estado: só o texto.
            foreach (var raw in text.Split('\n'))
            {
                var line = raw.Trim();
                if (line == "Modo da ponte MCP: ESCRITA LIBERADA") return BridgeState.Write;
                if (line == "Modo da ponte MCP: SOMENTE-LEITURA") return BridgeState.Read;
            }
            return BridgeState.NoAnswer;
        }

        // ------------------------------------------------------------------ textos

        private static BridgeDownException Down(BridgeState s) { return new BridgeDownException(s, Explain(s)); }

        public static string Explain(BridgeState s)
        {
            switch (s)
            {
                case BridgeState.Write: return "Ponte do AutoEDM ligada, com a escrita liberada.";
                case BridgeState.Read: return "Ponte do AutoEDM ligada, em somente-leitura.";
                case BridgeState.Busy:
                    return "A ponte do AutoEDM está no ar, mas ocupada com outro cliente (outra sessão de IA, ou o servidor 'autoedm'). "
                         + "Feche a outra sessão ou espere a operação terminar.";
                case BridgeState.NoAnswer:
                    return "A ponte do AutoEDM está no ar, mas não respondeu a tempo. O Solid Edge deve estar no meio de uma operação ou com uma caixa de diálogo aberta.";
                case BridgeState.Off:
                    return "O add-in AutoEDM está carregado, mas a ponte dele não está no ar. Causas comuns: outro Solid Edge aberto já a hospeda, ou o AutoEDM é de uma versão antiga, em que o usuário a liga na aba AutoEDM (grupo MCP, \"Ligar ponte\").";
                case BridgeState.NotLoaded:
                    return "O AutoEDM está instalado, mas não está carregado agora: abra o Solid Edge e um documento.";
                case BridgeState.NotInstalled:
                    return "O AutoEDM não está instalado neste computador. As ferramentas nativas do Solid Edge funcionam sem ele.";
                default:
                    return "Não deu para saber se o add-in AutoEDM está carregado no Solid Edge.";
            }
        }

        // ------------------------------------------------------------------ presença do add-in

        private BridgeState FromPresence()
        {
            switch (_presence())
            {
                case AddInPresence.NotInstalled: return BridgeState.NotInstalled;
                case AddInPresence.NotLoaded: return BridgeState.NotLoaded;
                case AddInPresence.Loaded: return BridgeState.Off;
                default: return BridgeState.Unknown;
            }
        }

        /// <summary>
        /// O add-in cria AutoEDM_aaaammdd_hhmmss.log ao conectar (os DLLs .NET não aparecem nos módulos do
        /// Edge.exe). Log mais novo que o SE aberto há mais tempo = carregado em alguma instância.
        /// </summary>
        public static AddInPresence DetectAddIn(string root)
        {
            try
            {
                root = root ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AutoEDM");
                var logs = Path.Combine(root, "logs");
                if (!Directory.Exists(Path.Combine(root, "addin")) && !Directory.Exists(logs)) return AddInPresence.NotInstalled;

                var edges = Process.GetProcessesByName("Edge");
                try
                {
                    if (edges.Length == 0) return AddInPresence.NotLoaded;
                    var oldest = DateTime.MaxValue;
                    foreach (var p in edges) if (p.StartTime < oldest) oldest = p.StartTime;
                    return LoggedSince(logs, oldest) ? AddInPresence.Loaded : AddInPresence.NotLoaded;
                }
                finally { foreach (var p in edges) p.Dispose(); }
            }
            catch (Exception ex) { Log.Warn("presença do AutoEDM: " + ex.Message); return AddInPresence.Unknown; }
        }

        public static bool LoggedSince(string logsDir, DateTime since)
        {
            if (!Directory.Exists(logsDir)) return false;
            foreach (var f in Directory.GetFiles(logsDir, "AutoEDM_*.log"))
            {
                DateTime stamp;
                if (DateTime.TryParseExact(Path.GetFileNameWithoutExtension(f).Substring("AutoEDM_".Length), "yyyyMMdd_HHmmss",
                        CultureInfo.InvariantCulture, DateTimeStyles.None, out stamp) && stamp >= since.AddSeconds(-1))
                    return true;
            }
            return false;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool WaitNamedPipe(string name, int timeoutMs);

        /// <summary>Connect dá o mesmo timeout para "ninguém hospeda" e "ocupada"; aqui se distinguem (121 = ERROR_SEM_TIMEOUT).</summary>
        private bool PipeIsBusy()
        {
            try { return WaitNamedPipe(@"\\.\pipe\" + _pipeName, 1) || Marshal.GetLastWin32Error() == 121; }
            catch { return false; }
        }
    }
}
