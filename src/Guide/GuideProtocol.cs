using System;

namespace SolidEdgeMcp.Guide
{
    /// <summary>O que a guia MCP (add-in dentro do Solid Edge) deixa um agente fazer.</summary>
    internal enum GuideMode { Off, Read, Write }

    /// <summary>
    /// Contrato do pipe de estado, compilado nos dois lados (servidor e add-in). Só informa: ao conectar, o
    /// add-in escreve UMA linha e nada do que o cliente mande é lido. Não existe pedido que libere a escrita.
    /// O nome leva o PID do Solid Edge: com dois abertos, cada um responde por si.
    /// </summary>
    internal static class GuideProtocol
    {
        public const string Prefix = "SolidEdgeMcp.Guia.v1";
        public static string PipeFor(int pid) { return "SolidEdgeMcp.Guia." + pid; }

        public static string NameOf(GuideMode m)
        {
            return m == GuideMode.Write ? "escrita" : m == GuideMode.Read ? "leitura" : "desligado";
        }

        public static string Line(GuideMode m, string version) { return Prefix + " " + NameOf(m) + " " + version; }

        /// <summary>Linha que não é exatamente a do contrato = não entendida; quem chama não libera nada.</summary>
        public static bool TryParse(string line, out GuideMode mode)
        {
            mode = GuideMode.Off;
            var p = (line ?? "").Split(' ');
            return p.Length == 3 && p[0] == Prefix && TryName(p[1], out mode);
        }

        public static bool TryName(string name, out GuideMode mode)
        {
            foreach (GuideMode m in Enum.GetValues(typeof(GuideMode)))
                if (NameOf(m) == name) { mode = m; return true; }
            mode = GuideMode.Off;
            return false;
        }
    }
}
