using System;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;

namespace SolidEdgeMcp.Guide
{
    /// <summary>O que o servidor sabe da guia MCP neste instante.</summary>
    internal enum GuideState
    {
        Write, Read, Off,
        /// <summary>Nada escuta: add-in não instalado, desligado no gerenciador, ou SE ainda sem documento.</summary>
        NotLoaded,
        /// <summary>Alguém escuta, mas a resposta não veio ou não foi entendida.</summary>
        NoAnswer,
        /// <summary>O pipe pertence a outro programa, não ao Solid Edge.</summary>
        Foreign,
        /// <summary>Nenhum Solid Edge a que perguntar.</summary>
        NoSolidEdge
    }

    internal static class GuideClient
    {
        /// <summary>Perguntado a cada ferramenta: o usuário pode ter clicado há um segundo.</summary>
        public static GuideState Ask(int sePid)
        {
            if (sePid <= 0) return GuideState.NoSolidEdge;
            var name = GuideProtocol.PipeFor(sePid);
            using (var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous))
            {
                try { pipe.Connect(1000); }
                catch (TimeoutException) { return Exists(name) ? GuideState.NoAnswer : GuideState.NotLoaded; }
                catch (Exception ex) { Log.Warn("guia MCP: " + ex.Message); return GuideState.NoAnswer; }
                try
                {
                    if (OwnerOf(pipe) != sePid) return GuideState.Foreign;
                    var read = new StreamReader(pipe, new UTF8Encoding(false)).ReadLineAsync();
                    if (!read.Wait(2000)) return GuideState.NoAnswer;
                    GuideMode m;
                    if (!GuideProtocol.TryParse(read.Result, out m)) return GuideState.NoAnswer;
                    return m == GuideMode.Write ? GuideState.Write : m == GuideMode.Read ? GuideState.Read : GuideState.Off;
                }
                catch (Exception ex) { Log.Warn("guia MCP: " + ex.GetBaseException().Message); return GuideState.NoAnswer; }
            }
        }

        /// <summary>PID de quem hospeda o pipe; 0 = não deu para saber.</summary>
        public static int OwnerOf(PipeStream pipe)
        {
            uint pid;
            return GetNamedPipeServerProcessId(pipe.SafePipeHandle, out pid) ? (int)pid : 0;
        }

        public static string Explain(GuideState s)
        {
            switch (s)
            {
                case GuideState.Write: return "Guia MCP do Solid Edge: escrita liberada.";
                case GuideState.Read: return "Guia MCP do Solid Edge: somente leitura.";
                case GuideState.Off: return "Guia MCP do Solid Edge: DESLIGADO. Quem liga é o usuário: guia MCP, \"Ligar\".";
                case GuideState.NotLoaded:
                    return "A guia MCP não está carregada no Solid Edge. Ele só carrega add-ins com um documento aberto: peça ao usuário para "
                         + "abrir ou criar um. Se a guia MCP não aparecer, falta instalar o add-in do SolidEdgeMcp.";
                case GuideState.Foreign:
                    return "O estado da guia MCP veio de um programa que não é o Solid Edge e foi ignorado.";
                case GuideState.NoSolidEdge: return "Nenhum Solid Edge aberto a que perguntar o estado da guia MCP.";
                default: return "A guia MCP não respondeu a tempo.";
            }
        }

        private static bool Exists(string name)
        {
            try { return WaitNamedPipe(@"\\.\pipe\" + name, 1) || Marshal.GetLastWin32Error() != 2 /* FILE_NOT_FOUND */; }
            catch { return true; }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool WaitNamedPipe(string name, int timeoutMs);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetNamedPipeServerProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint pid);
    }
}
