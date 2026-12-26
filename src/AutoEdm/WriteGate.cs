using System;
using SolidEdgeMcp.Com;
using SolidEdgeMcp.Guide;

namespace SolidEdgeMcp.AutoEdm
{
    /// <summary>
    /// A trava. Quem manda é a guia MCP do Solid Edge:
    ///   leitura — recusada com a guia em "desligado"; sem a guia carregada, só as nativas leem;
    ///   escrita — exige SE_MCP_MODE=write E a guia em "escrita liberada". Estado desconhecido nunca libera.
    /// O AutoEDM lê a mesma guia e tranca as ferramentas dele por conta própria, dentro do SE. A versão antiga dele
    /// tem botões próprios: por isso a ponte também é consultada, e vale o mais restritivo.
    /// </summary>
    internal static class WriteGate
    {
        /// <summary>Estado da guia no Solid Edge a que este servidor está ligado. null = ninguém a perguntar.</summary>
        public static Func<GuideState> Guide;
        /// <summary>Estado da guia num processo qualquer: a ponte do AutoEDM pode ser de outro Solid Edge.</summary>
        public static Func<int, GuideState> GuideOf = GuideClient.Ask;
        /// <summary>Ponte do AutoEDM. null = sem AutoEDM na conta.</summary>
        public static Func<BridgeState> Probe;

        /// <summary>Leitura por ferramenta nativa. null = liberada; senão, o motivo da recusa.</summary>
        public static string ReadRefusal(string what)
        {
            // Só "desligado" barra: sem a guia carregada, as nativas continuam lendo.
            return AskGuide() == GuideState.Off ? "RECUSADO: " + what + ". " + GuideClient.Explain(GuideState.Off) : null;
        }

        /// <summary>Escrita por ferramenta nativa.</summary>
        public static string Refusal(string what)
        {
            var no = ModeRefusal(what) ?? GuideRefusal(what, AskGuide(), true);
            if (no != null || Probe == null) return no;
            var s = Probe();
            if (Opens(s)) return null;
            if (s == BridgeState.Read)
                return "RECUSADO: " + what + " altera documentos e o AutoEDM, de versão antiga, está em SOMENTE-LEITURA. Peça ao usuário para clicar em "
                     + "\"Liberar escrita\" também na aba AutoEDM, grupo MCP, ou atualizar o AutoEDM. Nenhum agente liga essa chave.";
            return "RECUSADO: " + what + " altera documentos e, com o AutoEDM no Solid Edge, vale também a trava da aba dele, que não pôde ser confirmada. "
                 + AutoEdmBridge.Explain(s) + " A escrita só é liberada com a ponte ligada e \"Liberar escrita\" ativo.";
        }

        /// <summary>Ferramenta do AutoEDM, pela guia do Solid Edge que hospeda a ponte (sePid).</summary>
        public static string RemoteRefusal(string what, bool writes, int sePid)
        {
            return (writes ? ModeRefusal(what) : null) ?? GuideRefusal(what, GuideOf(sePid), writes);
        }

        public static GuideState AskGuide() { return Guide == null ? GuideState.NoSolidEdge : Guide(); }

        public static bool Opens(BridgeState s)
        {
            return s == BridgeState.Write || s == BridgeState.NotLoaded || s == BridgeState.NotInstalled;
        }

        /// <summary>
        /// Ferramenta em execução que se anuncia como só leitura (readOnlyHint). Um cliente pode aprová-la sem perguntar;
        /// por isso ela não escreve nem com a escrita liberada. Só a thread das ferramentas mexe aqui.
        /// </summary>
        public static string ReadOnlyTool;

        /// <summary>Chamado a cada escrita aceita, antes de ela acontecer: é onde a conferência tira a foto de antes.</summary>
        public static Action Accepted;

        public static void Demand(string what)
        {
            if (ReadOnlyTool != null)
                throw new SeToolException("RECUSADO: " + what + " pode alterar o documento, e '" + ReadOnlyTool + "' só lê. Se for isso mesmo que o usuário quer, use se_call.");
            var no = Refusal(what);
            if (no != null) throw new SeToolException(no);
            if (Accepted != null) Accepted();
        }

        private static string ModeRefusal(string what)
        {
            return Config.AllowWrite ? null
                : what + " altera documentos e o conector está em SOMENTE-LEITURA. Para liberar, o usuário define "
                + "SE_MCP_MODE=write na configuração do conector e reinicia o programa de IA.";
        }

        private static string GuideRefusal(string what, GuideState s, bool writes)
        {
            if (s == GuideState.Write || (s == GuideState.Read && !writes)) return null;
            if (s == GuideState.Read)
                return "RECUSADO: " + what + " altera documentos e a guia MCP está em SOMENTE LEITURA. Peça ao usuário para clicar em "
                     + "\"Liberar escrita\" na guia MCP do Solid Edge. Nenhum agente liga essa chave.";
            return "RECUSADO: " + what + (writes ? " altera documentos e a escrita não está liberada. " : ". ") + GuideClient.Explain(s);
        }
    }
}
