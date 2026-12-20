using System;
using SolidEdgeMcp.Com;

namespace SolidEdgeMcp.AutoEdm
{
    /// <summary>
    /// A trava de escrita das ferramentas NATIVAS. Duas chaves, e as duas têm de estar abertas:
    ///   1. SE_MCP_MODE=write, na configuração do conector;
    ///   2. com o add-in AutoEDM carregado no SE, o botão "Liberar escrita" da ribbon.
    /// Com o add-in presente e o modo desconhecido (ponte desligada, ocupada, sem resposta), NÃO libera:
    /// senão bastaria ocupar a ponte para escapar do botão.
    ///
    /// As ferramentas do AutoEDM não passam por aqui: quem as tranca é o próprio add-in.
    /// </summary>
    internal static class WriteGate
    {
        /// <summary>null = sem AutoEDM na conta (só a chave 1).</summary>
        public static Func<BridgeState> Probe;

        /// <summary>null = liberado; senão, o motivo da recusa.</summary>
        public static string Refusal(string what)
        {
            if (!Config.AllowWrite)
                return what + " altera documentos e o conector está em SOMENTE-LEITURA. Para liberar, o usuário define "
                     + "SE_MCP_MODE=write na configuração do conector e reinicia o Claude.";
            if (Probe == null) return null;
            var s = Probe();
            if (Opens(s)) return null;
            if (s == BridgeState.Read)
                return "RECUSADO: " + what + " altera documentos e o AutoEDM está em SOMENTE-LEITURA. Peça ao usuário para clicar em "
                     + "\"Liberar escrita\" (aba AutoEDM, grupo MCP). Nenhum agente liga essa chave.";
            return "RECUSADO: " + what + " altera documentos e, com o AutoEDM no Solid Edge, vale a trava da ribbon, que não pôde ser confirmada. "
                 + AutoEdmBridge.Explain(s) + " A escrita só é liberada com a ponte ligada e \"Liberar escrita\" ativo.";
        }

        public static bool Opens(BridgeState s)
        {
            return s == BridgeState.Write || s == BridgeState.NotLoaded || s == BridgeState.NotInstalled;
        }

        public static void Demand(string what)
        {
            var no = Refusal(what);
            if (no != null) throw new SeToolException(no);
        }
    }
}
