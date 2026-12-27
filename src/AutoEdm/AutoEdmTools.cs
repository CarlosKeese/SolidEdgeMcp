using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace SolidEdgeMcp.AutoEdm
{
    /// <summary>
    /// As ferramentas do AutoEDM, como o add-in que está RODANDO as descreve. Nada é compilado aqui: botão
    /// novo no add-in aparece sem mexer neste projeto.
    ///
    /// Além delas há duas ferramentas fixas, porque nem todo cliente refaz o tools/list: quem listou com o
    /// SE fechado ainda alcança tudo por autoedm_ferramentas / autoedm_chamar.
    /// </summary>
    internal sealed class AutoEdmTools
    {
        /// <summary>Última linha do autoedm_se_status recusado, no formato do add-in. Só o mod ponte-autoedm até a 0.3.0 a lê; o atual usa o se_status nativo.</summary>
        private const string OffState = "estado: {\"ponte\":\"desligada\",\"documento\":null,\"tipo\":null,\"ambiente\":null}";
        public const string ListTool = "autoedm_ferramentas";
        public const string CallTool = "autoedm_chamar";
        /// <summary>Prefixo da ferramenta do AutoEDM cujo nome já é de uma nativa (hoje, só se_status).</summary>
        public const string ClashPrefix = "autoedm_";

        private readonly AutoEdmBridge _bridge;
        private readonly HashSet<string> _taken;
        private volatile List<ToolDef> _remote = new List<ToolDef>();
        private string _version;
        private string _announced;

        public AutoEdmTools(AutoEdmBridge bridge, IEnumerable<string> nativeNames)
        {
            _bridge = bridge;
            _taken = new HashSet<string>(nativeNames, StringComparer.OrdinalIgnoreCase) { ListTool, CallTool };
        }

        public IEnumerable<ToolDef> Fixed()
        {
            yield return new ToolDef
            {
                Name = ListTool,
                Title = "Ferramentas do AutoEDM",
                Description = "Lista AGORA as ferramentas do add-in AutoEDM (eletrodos, porta-molde, WEDM, malha, desenho 2D...) e o estado da ponte. "
                    + "Use quando uma ferramenta do AutoEDM não aparece na sua lista (o Solid Edge foi aberto depois). Com 'nome', devolve a descrição completa e o schema dela; chame-a com " + CallTool + ".",
                InputSchema = Schema.Object("nome", Schema.Str("Nome exato de uma ferramenta, para ver descrição e schema"),
                                            "filtro", Schema.Str("Texto a procurar no nome ou na descrição")),
                NoQueue = true,
                Handler = List
            };
            yield return new ToolDef
            {
                Name = CallTool,
                Title = "Chamar ferramenta do AutoEDM",
                Description = "Executa uma ferramenta do AutoEDM pelo nome dado por " + ListTool + ". Se ela já aparece na sua lista, chame-a direto. "
                    + "As que alteram o modelo só funcionam com \"Liberar escrita\" ativo na guia MCP do Solid Edge.",
                InputSchema = Schema.Object("ferramenta!", Schema.Str("Nome da ferramenta do AutoEDM"),
                                            "argumentos", new Dictionary<string, object> { { "type", "object" }, { "description", "Argumentos da ferramenta, conforme o schema dela" } }),
                Remote = true,
                Writes = true,
                ProgressHandler = (a, progress) =>
                {
                    var name = Json.Str(a, "ferramenta");
                    if (string.IsNullOrEmpty(name)) throw new Com.SeToolException("Informe 'ferramenta'.");
                    object args;
                    if (a.TryGetValue("argumentos", out args) && args != null && !(args is Dictionary<string, object>))
                        throw new Com.SeToolException("'argumentos' tem de ser um objeto JSON.");
                    if (_remote.Count == 0) Refresh(); // para saber se ela escreve
                    return Call(RealName(name), Json.Obj(a, "argumentos"), progress);
                }
            };
        }

        public IList<ToolDef> Current { get { return _remote; } }

        /// <summary>Solid Edge que hospeda a ponte; 0 = ainda não se sabe.</summary>
        public int HostPid { get { return _bridge.HostPid; } }

        /// <summary>Pergunta o catálogo ao add-in. Ponte fora do ar ou ocupada: fica a última lista, que não deve oscilar.</summary>
        /// <returns>null = catálogo recebido; senão, por que não veio.</returns>
        public string Refresh()
        {
            try
            {
                var r = _bridge.Send(AutoEdmBridge.CatalogRequest, "{}", 250, 2000, null);
                var specs = r.Ok && r.Catalog != null ? Json.Arr(r.Catalog, "tools") : null;
                if (specs == null || specs.Length == 0)
                {
                    _remote = new List<ToolDef>(); _version = null;
                    return Announce("O add-in AutoEDM é de uma versão que não informa as ferramentas (anterior a 2026-12-20). Atualize-o; até lá, "
                        + CallTool + " funciona se você souber o nome.");
                }
                _remote = Build(specs);
                _version = Json.Str(r.Catalog, "version");
                Announce("catálogo do add-in " + _version + ": " + _remote.Count + " ferramentas");
                return null;
            }
            catch (BridgeDownException ex) { return Announce(ex.Message); }
        }

        public ToolDef Find(string name)
        {
            var t = FindNow(name);
            if (t != null) return t;
            Refresh();
            return FindNow(name);
        }

        private ToolDef FindNow(string name)
        {
            return _remote.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase));
        }

        private List<ToolDef> Build(object[] specs)
        {
            var list = new List<ToolDef>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var o in specs)
            {
                var s = o as Dictionary<string, object>;
                var real = Json.Str(s, "name");
                if (string.IsNullOrWhiteSpace(real) || !seen.Add(real)) continue;
                Dictionary<string, object> schema = null;
                try { schema = Json.Parse(Json.Str(s, "schema", "")) as Dictionary<string, object>; } catch { }
                bool writes = Json.Bool(s, "writes", true); // ausente = ESCREVE: na dúvida, nunca anunciar como leitura
                var captured = real;
                list.Add(new ToolDef
                {
                    Name = Exposed(real),
                    RealName = real,
                    Title = "AutoEDM: " + real,
                    Description = "[AutoEDM] " + Json.Str(s, "description", "")
                        + (writes ? "\n\nESCREVE: só funciona com \"Liberar escrita\" ativo na guia MCP do Solid Edge." : ""),
                    InputSchema = schema ?? Schema.Object(),
                    Writes = writes,
                    Additive = Json.Bool(s, "additive", false),
                    Idempotent = Json.Bool(s, "idempotent", false),
                    Remote = true,
                    NoQueue = real == "se_status", // só pergunta estado; o mod ponte-autoedm até a 0.3.0 o chama de tempos em tempos
                    ProgressHandler = (a, progress) => Call(captured, a, progress)
                });
            }
            return list;
        }

        private string Exposed(string real) { return _taken.Contains(real) ? ClashPrefix + real : real; }

        private string RealName(string name)
        {
            var t = FindNow(name);
            if (t != null) return t.RealName;
            // autoedm_se_status sem catálogo em mãos
            if (name.StartsWith(ClashPrefix, StringComparison.OrdinalIgnoreCase) && _taken.Contains(name.Substring(ClashPrefix.Length)))
                return name.Substring(ClashPrefix.Length);
            return name;
        }

        private ToolResult Call(string real, Dictionary<string, object> args, Action<string> progress)
        {
            Tools.ChangeCheck check = null;
            ToolResult result;
            try
            {
                // Fora do catálogo = ESCREVE: um nome desconhecido não passa por leitura.
                var known = _remote.FirstOrDefault(t => string.Equals(t.RealName, real, StringComparison.OrdinalIgnoreCase));
                var writes = known == null || known.Writes;
                var r = _bridge.Send(real, Json.Serialize(args ?? new Dictionary<string, object>()), 3000, Timeout.Infinite, progress,
                    pid =>
                    {
                        if (Config.SePid != 0 && pid != Config.SePid)
                            return "A ponte do AutoEDM está em outro Solid Edge (PID " + pid + "), e esta conversa é com o do PID " + Config.SePid
                                 + ". Nada foi executado. As ferramentas nativas continuam funcionando.";
                        var no = WriteGate.RemoteRefusal("a ferramenta '" + real + "' do AutoEDM", writes, pid);
                        // Foto de antes: a trava já aceitou e o pedido ainda não saiu. Só lê, e nunca impede o pedido.
                        if (no == null && writes) { check = new Tools.ChangeCheck(pid); check.Before(); }
                        // Mesma última linha do se_status do add-in, para o mod ponte-autoedm até a 0.3.0.
                        return no != null && real == "se_status" ? no + "\n\n" + OffState : no;
                    });
                result = new ToolResult { Text = r.Text ?? "(a ponte respondeu sem texto)", IsError = !r.Ok, ImageBase64 = r.ImageBase64, ImageMime = r.ImageMime };
            }
            catch (BridgeDownException ex) { result = new ToolResult { Text = ex.Message, IsError = true }; }

            // Também depois de erro ou de conexão perdida: o pedido pode ter sido executado.
            var seen = check == null ? null : check.After(string.Equals(Json.Str(args, "membro"), "Undo", StringComparison.OrdinalIgnoreCase));
            if (seen != null)
            {
                Log.Info(seen.AsText());
                if (!seen.NoDocument) result.Check = seen.AsText();
            }
            return result;
        }

        private object List(Dictionary<string, object> a)
        {
            var problem = Refresh();
            var name = Json.Str(a, "nome");
            if (!string.IsNullOrEmpty(name))
            {
                var t = FindNow(name) ?? _remote.FirstOrDefault(x => string.Equals(x.RealName, name, StringComparison.OrdinalIgnoreCase));
                if (t == null) throw new Com.SeToolException(problem ?? "O AutoEDM não tem a ferramenta '" + name + "'. Chame " + ListTool + " sem 'nome' para ver todas.");
                return new Dictionary<string, object> { { "nome", t.Name }, { "escreve", t.Writes }, { "descricao", t.Description }, { "schema", t.InputSchema } };
            }
            var filter = Json.Str(a, "filtro");
            var shown = _remote.Where(t => string.IsNullOrEmpty(filter)
                || t.Name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0
                || t.Description.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0);
            var r = new Dictionary<string, object> { { "disponivel", problem == null } };
            if (problem != null) r["motivo"] = problem;
            r["versaoAddIn"] = _version;
            r["ferramentas"] = shown.Select(t => (object)new Dictionary<string, object>
            {
                { "nome", t.Name }, { "escreve", t.Writes }, { "resumo", Summary(t.Description) }
            }).ToList();
            return r;
        }

        private static string Summary(string d)
        {
            d = d.Replace("[AutoEDM] ", "").Replace('\n', ' ');
            // A partir do 60º caractere: muitas descrições abrem com "SÓ LEITURA." ou "Botão 'X'.".
            int dot = d.Length > 60 ? d.IndexOf(". ", 60, StringComparison.Ordinal) : -1;
            if (dot > 0) d = d.Substring(0, dot + 1);
            return d.Length <= 180 ? d : d.Substring(0, 179) + "…";
        }

        private string Announce(string text)
        {
            if (_announced != text) { _announced = text; Log.Info("AutoEDM: " + text); }
            return text;
        }
    }
}
