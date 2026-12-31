// SolidEdgeMcp — servidor MCP (stdio) que liga um agente de IA ao Solid Edge em execução.
// Regras herdadas da skill solid-edge-com:
//   * thread STA + OLE message filter (RPC_E_CALL_REJECTED / RETRYLATER)
//   * conexão pela ROT (instância já aberta), nunca abrir um SE novo sem pedir
//   * tudo late-bound por Type.InvokeMember (o binder `dynamic` não enxerga
//     type info através da fronteira de processo)
//   * stdout é EXCLUSIVO do protocolo; log vai para stderr + arquivo
using System;
using System.IO;
using System.Text;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace SolidEdgeMcp
{
    internal static class Program
    {
        public const string ServerName = "solid-edge";
        public const string ServerVersion = "1.13.1";

        private static int _msgCount;

        [STAThread]
        private static int Main(string[] args)
        {
            var utf8 = new UTF8Encoding(false);
            try { Console.SetError(new StreamWriter(Console.OpenStandardError(), utf8) { AutoFlush = true }); } catch { }

            Config.Load(args);
            Log.Init();
            if (args.Length > 0 && args[0] == Setup.SetupMain.WindowArg) return Setup.SetupMain.Window();
            if (args.Length > 0 && args[0] == Setup.SetupMain.RemoveArg) return Setup.SetupMain.RemoveAll(args.Length > 1 ? args[1] : null);
            Log.Info("=== " + ServerName + " " + ServerVersion + " iniciado | modo=" + (Config.AllowWrite ? "ESCRITA" : "somente-leitura")
                     + " | ferramentas=" + (Config.ShortList ? "lista curta" : "todas") + " (SE_MCP_TOOLS=" + Environment.GetEnvironmentVariable("SE_MCP_TOOLS") + ")"
                     + (Config.SePid == 0 ? "" : " | só o Solid Edge PID " + Config.SePid)
                     + " | exe=" + typeof(Program).Assembly.Location
                     + " @ " + SafeStamp(typeof(Program).Assembly.Location)
                     + " | x64=" + Environment.Is64BitProcess
                     + " | pid=" + System.Diagnostics.Process.GetCurrentProcess().Id
                     + " | clr=" + Environment.Version);

            AppDomain.CurrentDomain.UnhandledException += (s, e) => Log.Error("Exceção não tratada (processo vai cair): " + e.ExceptionObject);
            AppDomain.CurrentDomain.ProcessExit += (s, e) => Log.Info("ProcessExit (msgs recebidas=" + _msgCount + ")");

            if (!Environment.Is64BitProcess)
                Log.Warn("Processo 32-bit: o Solid Edge 2023/2026 é 64-bit e a conexão vai falhar. Compile em x64.");

            // stdio: detecta pipe overlapped (o Claude Desktop/Node pode criar assim) e abre do jeito certo.
            Stream inStream, outStream;
            try
            {
                inStream = StdIo.Open(StdIo.STD_INPUT_HANDLE, FileAccess.Read, "stdin");
                outStream = StdIo.Open(StdIo.STD_OUTPUT_HANDLE, FileAccess.Write, "stdout");
            }
            catch (Exception ex)
            {
                Log.Error("Falha abrindo stdio: " + ex);
                return 2;
            }
            var stdout = new StreamWriter(outStream, utf8) { AutoFlush = true, NewLine = "\n" };

            Com.OleMessageFilter.Register();
            McpServer server;
            try { server = new McpServer(stdout, new AutoEdm.AutoEdmBridge(Config.AutoEdmPipe)); }
            catch (Exception ex) { Log.Error("Falha criando o servidor: " + ex); return 3; }

            // Leitura de stdin em thread própria (MTA), que já responde o que não é ferramenta; o COM fica nesta thread STA.
            var dispatcher = new Dispatcher(server);
            var reader = new System.Threading.Thread(() =>
            {
                try
                {
                    var sr = new StreamReader(inStream, utf8);
                    string l;
                    while ((l = sr.ReadLine()) != null)
                    {
                        if (l.Trim().Length == 0) continue;
                        System.Threading.Interlocked.Increment(ref _msgCount);
                        dispatcher.Post(l);
                    }
                    Log.Info("stdin: fim do fluxo (EOF)");
                }
                catch (Exception ex) { Log.Error("stdin: leitura falhou: " + ex); }
                finally { dispatcher.Complete(); }
            }) { IsBackground = true, Name = "stdin-reader" };
            reader.SetApartmentState(System.Threading.ApartmentState.MTA);
            reader.Start();

            var watchdog = new System.Threading.Thread(() =>
            {
                for (int i = 0; i < 6; i++)
                {
                    System.Threading.Thread.Sleep(10000);
                    if (_msgCount == 0) Log.Warn("Nenhuma mensagem recebida do cliente em " + ((i + 1) * 10) + " s (stdin=" + StdIo.Describe(StdIo.STD_INPUT_HANDLE) + ")");
                    else return;
                }
            }) { IsBackground = true, Name = "watchdog" };
            watchdog.Start();

            Log.Info("aguardando mensagens no stdin");
            int rc = 0;
            try
            {
                dispatcher.Run();
            }
            catch (Exception ex)
            {
                Log.Error("Loop principal abortado: " + ex);
                rc = 1;
            }
            finally
            {
                Com.OleMessageFilter.Revoke();
                Log.Info("=== encerrado (stdin fechado, msgs=" + _msgCount + ")");
            }
            return rc;
        }

        private static string SafeStamp(string path)
        {
            try { return File.GetLastWriteTime(path).ToString("yyyy-MM-dd HH:mm:ss"); }
            catch { return "?"; }
        }
    }

    /// <summary>Configuração por variável de ambiente ou argumento.</summary>
    internal static class Config
    {
        /// <summary>SE_MCP_MODE=write (ou argumento --write) libera ferramentas que alteram documentos.</summary>
        public static bool AllowWrite;
        /// <summary>SE_MCP_TOOLS=essencial: o tools/list mostra só as nativas (docs/PLANO_PERFIS.md). Muda só a lista: as do AutoEDM seguem ao alcance, e a trava não sabe disto.</summary>
        public static bool ShortList;
        public static string DataDir;
        /// <summary>SE_MCP_SE_PID (ou --se-pid N): atende só este Solid Edge. 0 = o que o Windows entregar.</summary>
        public static int SePid;
        public static string InteropPath;
        /// <summary>SE_MCP_AUTOEDM_PIPE: outro nome de pipe, para os testes não tocarem na ponte de verdade.</summary>
        public static string AutoEdmPipe;

        public static void Load(string[] args)
        {
            var mode = Environment.GetEnvironmentVariable("SE_MCP_MODE") ?? "";
            // "write" (config manual) ou "true"/"1" (toggle booleano do pacote .mcpb)
            AllowWrite = mode.Equals("write", StringComparison.OrdinalIgnoreCase)
                      || mode.Equals("true", StringComparison.OrdinalIgnoreCase)
                      || mode == "1";
            ShortList = ParseShortList(Environment.GetEnvironmentVariable("SE_MCP_TOOLS"));
            var pid = Environment.GetEnvironmentVariable("SE_MCP_SE_PID");
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i].Equals("--write", StringComparison.OrdinalIgnoreCase)) AllowWrite = true;
                if (args[i].Equals("--se-pid", StringComparison.OrdinalIgnoreCase)) pid = i + 1 < args.Length ? args[i + 1] : "?";
            }
            SePid = ParsePid(pid);

            AutoEdmPipe = Environment.GetEnvironmentVariable("SE_MCP_AUTOEDM_PIPE");
            DataDir = Environment.GetEnvironmentVariable("SE_MCP_DATA");
            if (string.IsNullOrEmpty(DataDir))
            {
                var baseDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (string.IsNullOrEmpty(baseDir)) baseDir = Path.GetTempPath();
                DataDir = Path.Combine(baseDir, "SolidEdgeMcp");
            }
            try { Directory.CreateDirectory(DataDir); } catch { }
            InteropPath = Environment.GetEnvironmentVariable("SE_MCP_INTEROP");
            if (InteropPath != null && (InteropPath.Trim().Length == 0 || InteropPath.Contains("${"))) InteropPath = null;
        }

        /// <summary>"true"/"false" vêm da caixa do pacote .mcpb. O que não se conhece mostra tudo: nada some da lista por erro de digitação.</summary>
        internal static bool ParseShortList(string text)
        {
            var t = (text ?? "").Trim().ToLowerInvariant();
            return t == "essencial" || t == "true" || t == "1";
        }

        /// <summary>Vazio = 0. Ilegível = -1, que nenhum processo tem: melhor recusar do que cair em outro Solid Edge.</summary>
        internal static int ParsePid(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return 0;
            int pid;
            return int.TryParse(text.Trim(), out pid) && pid > 0 ? pid : -1;
        }
    }

    internal static class Log
    {
        private static string _file;
        private static readonly object Gate = new object();

        public static void Init()
        {
            try
            {
                var dir = Path.Combine(Config.DataDir, "logs");
                Directory.CreateDirectory(dir);
                _file = Path.Combine(dir, "SolidEdgeMcp_" + DateTime.Now.ToString("yyyyMMdd") + ".log");
            }
            catch { _file = null; }
        }

        public static string FilePath { get { return _file; } }

        public static void Info(string m) { Write("INFO ", m); }
        public static void Warn(string m) { Write("WARN ", m); }
        public static void Error(string m) { Write("ERRO ", m); }

        private static void Write(string level, string m)
        {
            var line = DateTime.Now.ToString("HH:mm:ss.fff") + " " + level + m;
            lock (Gate)
            {
                try { Console.Error.WriteLine(line); } catch { }
                if (_file != null)
                {
                    try { File.AppendAllText(_file, line + Environment.NewLine, Encoding.UTF8); } catch { }
                }
            }
        }
    }
}

namespace SolidEdgeMcp
{
    /// <summary>
    /// Abre stdin/stdout pelo handle Win32. Se o pipe foi criado em modo OVERLAPPED (sem FILE_SYNCHRONOUS_IO_*),
    /// ReadFile síncrono pode travar para sempre — então abrimos o FileStream com isAsync=true nesse caso.
    /// Fora do Windows (Mono/testes) cai para Console.OpenStandard*.
    /// </summary>
    internal static class StdIo
    {
        public const int STD_INPUT_HANDLE = -10;
        public const int STD_OUTPUT_HANDLE = -11;
        private const uint FILE_SYNCHRONOUS_IO_ALERT = 0x10, FILE_SYNCHRONOUS_IO_NONALERT = 0x20;

        [StructLayout(LayoutKind.Sequential)]
        private struct IO_STATUS_BLOCK { public IntPtr Status; public IntPtr Information; }

        [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr GetStdHandle(int n);
        [DllImport("kernel32.dll")] private static extern uint GetFileType(IntPtr h);
        [DllImport("ntdll.dll")] private static extern int NtQueryInformationFile(IntPtr h, out IO_STATUS_BLOCK iosb, out uint info, uint len, int cls);

        private static bool IsWindows { get { return Environment.OSVersion.Platform == PlatformID.Win32NT; } }

        public static string Describe(int which)
        {
            if (!IsWindows) return "não-Windows";
            try
            {
                var h = GetStdHandle(which);
                if (h == IntPtr.Zero || h == new IntPtr(-1)) return "sem handle";
                var t = GetFileType(h);
                string tn = t == 1 ? "disco" : t == 2 ? "char" : t == 3 ? "pipe" : "tipo " + t;
                uint mode; IO_STATUS_BLOCK io;
                int st = NtQueryInformationFile(h, out io, out mode, 4, 16 /* FileModeInformation */);
                string mn = st != 0 ? "modo ? (0x" + st.ToString("X8") + ")"
                    : (mode & (FILE_SYNCHRONOUS_IO_ALERT | FILE_SYNCHRONOUS_IO_NONALERT)) != 0 ? "síncrono" : "OVERLAPPED";
                return tn + "/" + mn;
            }
            catch (Exception ex) { return "? " + ex.GetType().Name; }
        }

        public static Stream Open(int which, FileAccess access, string label)
        {
            if (IsWindows)
            {
                try
                {
                    var h = GetStdHandle(which);
                    if (h != IntPtr.Zero && h != new IntPtr(-1))
                    {
                        var desc = Describe(which);
                        bool overlapped = desc.EndsWith("OVERLAPPED");
                        bool isPipeOrDisk = desc.StartsWith("pipe") || desc.StartsWith("disco");
                        Log.Info(label + ": " + desc);
                        if (isPipeOrDisk)
                        {
                            try { return new FileStream(new SafeFileHandle(h, false), access, 4096, overlapped); }
                            catch (Exception ex) { Log.Warn(label + ": FileStream(isAsync=" + overlapped + ") falhou, usando Console: " + ex.Message); }
                        }
                    }
                }
                catch (Exception ex) { Log.Warn(label + ": detecção falhou (" + ex.GetType().Name + "), usando Console"); }
            }
            return which == STD_INPUT_HANDLE ? Console.OpenStandardInput() : Console.OpenStandardOutput();
        }
    }
}
