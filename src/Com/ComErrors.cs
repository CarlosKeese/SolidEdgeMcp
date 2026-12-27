using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;

namespace SolidEdgeMcp.Com
{
    /// <summary>HRESULT → nome + causa provável, tirado de references/errors.md da skill solid-edge-com.</summary>
    internal static class ComErrors
    {
        private static readonly Dictionary<uint, string[]> Known = new Dictionary<uint, string[]>
        {
            { 0x80010001, new[] { "RPC_E_CALL_REJECTED", "SE ocupado. O message filter tentou por 60 s — há um diálogo modal aberto no Solid Edge?" } },
            { 0x8001010A, new[] { "RPC_E_SERVERCALL_RETRYLATER", "SE ocupado (recompute ou diálogo modal). Feche o diálogo e repita." } },
            { 0x80010108, new[] { "RPC_E_DISCONNECTED", "O proxy morreu (comum após Holes.AddSync ou após deletar o único consumidor de um plano/esboço). Handles antigos foram descartados — re-adquira o documento por ActiveDocument." } },
            { 0x80010114, new[] { "RPC_E_INVALID_OBJECT", "Objeto não existe mais — o modelo regenerou após um Add. Busque as coleções de novo e repita uma vez." } },
            { 0x800706BA, new[] { "RPC_S_SERVER_UNAVAILABLE", "O Solid Edge foi fechado. Abra-o e chame se_status de novo." } },
            { 0x80020005, new[] { "DISP_E_TYPEMISMATCH", "Tipo de argumento errado. Causa nº 1: array de objetos COM passado como object[] (vira SAFEARRAY(VARIANT)) — use {\"$array\":\"SolidEdgeGeometry.Face\",...}. Causa nº 2: null num parâmetro IDispatch — use {\"$nullDispatch\":true}. Causa nº 3: {\"$out\":\"object\"} num [out] IDispatch* — use {\"$out\":\"dispatch\"}; lista de textos de saída é {\"$out\":\"string[]\"}. Isso NÃO prova que o SE não sabe fazer a operação: a chamada nem entrou." } },
            { 0x80020006, new[] { "DISP_E_UNKNOWNNAME", "Membro não existe NESTE objeto. Confira com se_inspect — às vezes ele mora em outro objeto (ex.: ExtendSurfaces fica em Constructions.Item(i))." } },
            { 0x8002000E, new[] { "DISP_E_BADPARAMCOUNT", "Número de argumentos errado. Veja a assinatura com se_inspect/se_api_search (cParams)." } },
            { 0x8002000F, new[] { "DISP_E_PARAMNOTOPTIONAL", "Parâmetro sem [opt] na assinatura recebeu $missing. Forneça um valor real." } },
            { 0x80020009, new[] { "DISP_E_EXCEPTION", "O Solid Edge lançou exceção dentro do método." } },
            { 0x80004002, new[] { "E_NOINTERFACE", "O objeto não é do tipo esperado (ex.: CopySurface não é Body; BooleanFeatures é corpo-contra-corpo). Para superfície→sólido use Model.Attach com o Body da superfície." } },
            { 0x80004005, new[] { "E_FAIL", "Falha genérica do SE. Verifique ModelingMode (síncrono=1/ordenado=2) e se a operação exige edição in-place." } },
            { 0x80070057, new[] { "E_INVALIDARG", "Argumento inválido. Se veio depois de outro Add no mesmo laço, as referências podem ter morrido com a regeneração." } },
            { 0x80004021, new[] { "CO_E_NOT_SUPPORTED", "Método do modo de modelagem errado (ordenado num documento síncrono ou vice-versa)." } },
            { 0x800401E3, new[] { "MK_E_UNAVAILABLE", "Solid Edge não está aberto (não há instância na Running Object Table). Abra o Solid Edge — e rode-o com o mesmo nível de privilégio do programa de IA (ambos normais ou ambos como administrador)." } },
            { 0x80040B50, new[] { "SE_ITEM_NOT_FOUND", "Item com esse nome não existe na coleção (ex.: FaceStyles.Item(\"nome\"))." } },
        };

        public static string Describe(Exception ex)
        {
            while ((ex is TargetInvocationException || ex is AggregateException) && ex.InnerException != null)
                ex = ex.InnerException;

            var com = ex as COMException;
            uint hr = Code(ex);
            string[] info;
            if (Known.TryGetValue(hr, out info))
                return info[0] + " (0x" + hr.ToString("X8") + "): " + info[1] + " | mensagem: " + ex.Message;
            if (ex is SeToolException) return ex.Message;
            if (com != null) return "COM 0x" + hr.ToString("X8") + ": " + ex.Message;
            return ex.GetType().Name + ": " + ex.Message;
        }

        public static uint HResult(Exception ex)
        {
            while ((ex is TargetInvocationException) && ex.InnerException != null) ex = ex.InnerException;
            return Code(ex);
        }

        /// <summary>
        /// Nunca Marshal.GetHRForException: ele deixa a exceção guardada na thread (IErrorInfo), e o próximo erro COM sem
        /// descrição própria volta como ela, com a mensagem antiga no lugar da causa real.
        /// </summary>
        private static uint Code(Exception ex) { return unchecked((uint)ex.HResult); }

        public static bool IsDisconnect(Exception ex)
        {
            var hr = HResult(ex);
            return hr == 0x80010108 || hr == 0x800706BA || hr == 0x80010114;
        }
    }

    /// <summary>Erro "de usuário", com mensagem já pronta para o agente.</summary>
    internal sealed class SeToolException : Exception
    {
        public SeToolException(string m) : base(m) { }
    }
}
