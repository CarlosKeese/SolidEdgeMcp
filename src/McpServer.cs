using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;
using SolidEdgeMcp.AutoEdm;

namespace SolidEdgeMcp
{
    /// <summary>JSON-RPC 2.0 sobre stdio (uma mensagem por linha), conforme a especificação MCP.</summary>
    internal sealed class McpServer
    {
        /// <summary>A revisão sem handshake.</summary>
        public const string ModernVersion = "2026-07-28";
        private const string MetaVersion = "io.modelcontextprotocol/protocolVersion";
        private const string MetaCapabilities = "io.modelcontextprotocol/clientCapabilities";
        private const string MetaClientInfo = "io.modelcontextprotocol/clientInfo";
        private const string MetaServerInfo = "io.modelcontextprotocol/serverInfo";
        private static readonly string[] LegacyVersions = { "2025-11-25", "2025-06-18", "2025-03-26", "2024-11-05" };
        private readonly TextWriter _out;
        private readonly Dictionary<string, ToolDef> _tools;
        private readonly AutoEdmTools _autoEdm;
        private readonly object _sendLock = new object();
        private volatile bool _initialized;

        public McpServer(TextWriter output, AutoEdmBridge bridge)
        {
            _out = output;
            _tools = Tools.Registry.All().ToDictionary(t => t.Name);
            _autoEdm = new AutoEdmTools(bridge, _tools.Keys);
            foreach (var t in _autoEdm.Fixed()) _tools.Add(t.Name, t);
            // O log do AutoEDM não mostra que ele foi desligado no gerenciador de add-ins: aí quem diz é o Solid Edge.
            WriteGate.Probe = () =>
            {
                var s = bridge.Probe();
                return s == BridgeState.Off && AutoEdmConnected() == false ? BridgeState.NotLoaded : s;
            };
            if (WriteGate.Guide == null) WriteGate.Guide = AskGuide;
        }

        /// <summary>O AutoEDM está ligado neste Solid Edge? null = não deu para saber. Só na thread das ferramentas (COM).</summary>
        internal static Func<bool?> AutoEdmConnected = () =>
        {
            try
            {
                foreach (var a in Com.Se.Items(Com.Se.Get(Com.Se.App(), "AddIns"), 200))
                    if (string.Equals(Convert.ToString(Com.Se.Get(a, "GUID")).Trim('{', '}'), AutoEdmBridge.AddInGuid, StringComparison.OrdinalIgnoreCase))
                        return Convert.ToBoolean(Com.Se.Get(a, "Connect"));
            }
            catch (Exception ex) { Log.Warn("add-ins do SE: " + Com.ComErrors.Describe(ex)); }
            return null;
        };

        /// <summary>PID do Solid Edge em uso; 0 = nenhum. Só na thread das ferramentas (COM).</summary>
        internal static Func<int> SolidEdgePid = ConnectedPid;

        internal static int ConnectedPid()
        {
            try { return Com.Se.ProcessId(); }
            catch (Exception ex) { Log.Warn("Solid Edge: " + Com.ComErrors.Describe(ex)); return 0; }
        }

        private static Guide.GuideState AskGuide() { return Guide.GuideClient.Ask(SolidEdgePid()); }

        /// <summary>Nativas e fixas primeiro, sempre na mesma ordem; depois as do AutoEDM, se a ponte as entregar e a lista não for a curta.</summary>
        private List<object> ListTools()
        {
            if (Config.ShortList) return _tools.Values.Select(t => (object)t.Describe()).ToList();
            _autoEdm.Refresh();
            return _tools.Values.Concat(_autoEdm.Current).Select(t => (object)t.Describe()).ToList();
        }

        /// <summary>null = mensagem inválida, com a resposta de erro em error.</summary>
        public Dictionary<string, object> Parse(string line, out Dictionary<string, object> error)
        {
            error = null;
            object parsed;
            try { parsed = Json.Parse(line); }
            catch (Exception ex)
            {
                Log.Error("JSON inválido recebido (" + ex.GetType().Name + ": " + ex.Message + "): " + Clip(line));
                error = ErrorResponse(null, -32700, "JSON inválido: " + ex.Message);
                return null;
            }
            var msg = parsed as Dictionary<string, object>;
            if (msg != null) return msg;
            Log.Error("Mensagem não é objeto JSON: " + Clip(line));
            error = ErrorResponse(null, -32600, "Pedido inválido: esperado um objeto JSON-RPC (lotes não são suportados).");
            return null;
        }

        /// <summary>
        /// Trata uma mensagem e devolve a resposta (null = não há o que responder). Duas eras:
        ///   - 2026-07-28, sem handshake: cada pedido traz a versão em params._meta;
        ///   - antigas: initialize vale até o fim do processo.
        /// </summary>
        /// <param name="giveUp">O pedido foi cancelado ou o cliente saiu: para de esperar a vez.</param>
        public Dictionary<string, object> Handle(Dictionary<string, object> msg, Action<string> progress, Func<bool> giveUp = null)
        {
            object id;
            msg.TryGetValue("id", out id);
            var method = Json.Method(msg);
            if (id == null) { if (method.Length > 0) Log.Info("<= " + method); return null; } // notificação
            if (method.Length == 0 && (msg.ContainsKey("result") || msg.ContainsKey("error"))) return null; // resposta do cliente

            if (method != "tools/call") Log.Info("<= " + method + " id=" + Json.Serialize(id));
            var prms = Json.Obj(msg, "params") ?? new Dictionary<string, object>();
            var meta = Json.Obj(prms, "_meta");
            object v = null;
            if (meta != null) meta.TryGetValue(MetaVersion, out v);
            try
            {
                if (method == "initialize") return Result(id, Initialize(prms));
                if (v is string) return HandleModern(id, method, prms, meta, (string)v, progress, giveUp);
                return HandleLegacy(id, method, prms, progress, giveUp);
            }
            catch (Exception ex)
            {
                Log.Error(method + " falhou: " + ex);
                return ErrorResponse(id, -32603, ex.Message);
            }
        }

        private Dictionary<string, object> HandleLegacy(object id, string method, Dictionary<string, object> prms, Action<string> progress, Func<bool> giveUp)
        {
            if (!_initialized && method != "ping")
                return ErrorResponse(id, -32602, "Faltou '_meta." + MetaVersion + "' (revisão " + ModernVersion + ") ou um 'initialize' antes.", AllVersions());
            switch (method)
            {
                case "ping": return Result(id, new Dictionary<string, object>());
                case "tools/list": return Result(id, new Dictionary<string, object> { { "tools", ListTools() } });
                case "tools/call": return Result(id, CallTool(prms, progress, giveUp));
                case "resources/list": return Result(id, new Dictionary<string, object> { { "resources", new List<object>() } });
                case "prompts/list": return Result(id, new Dictionary<string, object> { { "prompts", new List<object>() } });
                default: return ErrorResponse(id, -32601, "Método não suportado: " + method);
            }
        }

        private Dictionary<string, object> HandleModern(object id, string method, Dictionary<string, object> prms,
            Dictionary<string, object> meta, string version, Action<string> progress, Func<bool> giveUp)
        {
            if (!AllVersions().Contains(version))
                return ErrorResponse(id, -32022, "Unsupported protocol version",
                    new Dictionary<string, object> { { "supported", AllVersions() }, { "requested", version } });
            if (Json.Obj(meta, MetaCapabilities) == null)
                return ErrorResponse(id, -32602, "Faltou '_meta." + MetaCapabilities + "' (objeto; pode ser {}).");

            var client = Json.Obj(meta, MetaClientInfo);
            if (client != null) SeQueue.Client = SeQueue.CleanName(Json.Str(client, "name"));
            Dictionary<string, object> result;
            switch (method)
            {
                case "server/discover":
                    result = new Dictionary<string, object>
                    {
                        { "supportedVersions", AllVersions() },
                        { "capabilities", new Dictionary<string, object> { { "tools", new Dictionary<string, object>() } } },
                        { "instructions", Instructions.Text },
                        { "ttlMs", 3600000 }, { "cacheScope", "public" }
                    };
                    break;
                case "tools/list":
                    // A lista muda quando o SE abre ou a ponte liga, e depende do add-in DESTA máquina.
                    result = new Dictionary<string, object> { { "tools", ListTools() }, { "ttlMs", 60000 }, { "cacheScope", "private" } };
                    break;
                case "tools/call":
                    var name = Json.Str(prms, "name", "");
                    if (FindTool(name) == null) return ErrorResponse(id, -32602, "Ferramenta desconhecida: '" + name + "'.");
                    result = CallTool(prms, progress, giveUp);
                    break;
                default:
                    return ErrorResponse(id, -32601, "Método não suportado: '" + method + "'. Este servidor expõe apenas ferramentas.");
            }
            result["resultType"] = "complete";
            result["_meta"] = new Dictionary<string, object> { { MetaServerInfo, ServerInfo() } };
            return Result(id, result);
        }

        private static List<object> AllVersions() { return new object[] { ModernVersion }.Concat(LegacyVersions).ToList(); }

        private static Dictionary<string, object> ServerInfo()
        {
            return new Dictionary<string, object> { { "name", Program.ServerName }, { "version", Program.ServerVersion } };
        }

        private ToolDef FindTool(string name)
        {
            ToolDef tool;
            return name != null && _tools.TryGetValue(name, out tool) ? tool : _autoEdm.Find(name);
        }

        private Dictionary<string, object> Initialize(Dictionary<string, object> prms)
        {
            _initialized = true;
            var requested = Json.Str(prms, "protocolVersion");
            var version = LegacyVersions.Contains(requested) ? requested : LegacyVersions[0];
            SeQueue.Client = SeQueue.CleanName(Json.Str(Json.Obj(prms, "clientInfo"), "name"));
            Log.Info("initialize: '" + SeQueue.Client + "' pediu protocolo " + (requested ?? "?") + ", respondendo " + version);
            return new Dictionary<string, object>
            {
                { "protocolVersion", version },
                { "capabilities", new Dictionary<string, object> { { "tools", new Dictionary<string, object> { { "listChanged", false } } } } },
                { "serverInfo", ServerInfo() },
                { "instructions", Instructions.Text }
            };
        }

        private Dictionary<string, object> CallTool(Dictionary<string, object> prms, Action<string> progress, Func<bool> giveUp)
        {
            var name = Json.Str(prms, "name");
            var args = Json.Obj(prms, "arguments") ?? new Dictionary<string, object>();
            if (name == null) return ToolText("Faltou o nome da ferramenta ('name').", true);
            object rawArgs;
            if (prms.TryGetValue("arguments", out rawArgs) && rawArgs != null && !(rawArgs is Dictionary<string, object>))
                return ToolText("'arguments' tem de ser um objeto JSON com os parâmetros da ferramenta.", true);
            var tool = FindTool(name);
            if (tool == null)
                return ToolText("Ferramenta desconhecida: " + name + ". Se ela é do AutoEDM, chame " + AutoEdmTools.ListTool + " para ver o estado da ponte.", true);

            // A vez vem antes da trava: o usuário pode ter clicado na guia enquanto se esperava.
            SeQueue turn = null;
            try
            {
                int pid = tool.NoQueue ? 0 : (tool.Remote ? _autoEdm.HostPid : 0);
                if (!tool.NoQueue && pid == 0) pid = SolidEdgePid();
                if (pid != 0) turn = SeQueue.Enter(pid, name, progress, giveUp);
                return Execute(tool, name, args, progress, giveUp);
            }
            catch (Com.SeToolException ex) { Log.Warn("<- " + name + " não executada: " + ex.Message); return ToolText(ex.Message, true); }
            finally { if (turn != null) turn.Dispose(); }
        }

        private Dictionary<string, object> Execute(ToolDef tool, string name, Dictionary<string, object> args, Action<string> progress, Func<bool> giveUp)
        {
            // As do AutoEDM são conferidas em AutoEdmTools.Call, pelo Solid Edge que hospeda a ponte dele.
            if (!tool.Remote && !tool.Ungated)
            {
                var what = "a ferramenta '" + name + "'";
                var refusal = tool.Writes ? WriteGate.Refusal(what) : WriteGate.ReadRefusal(what);
                if (refusal != null) { Log.Warn("<- " + name + " recusada: " + refusal); return ToolText(refusal, true); }
            }

            var sw = System.Diagnostics.Stopwatch.StartNew();
            Log.Info("-> " + name + " " + Json.Serialize(args));
            WriteGate.ReadOnlyTool = tool.CanWrite ? null : name;
            // As duas fotos ficam dentro da mesma vez no SeQueue. A que escreve conforme os argumentos fotografa quando a trava aceita.
            var check = tool.Checked ? new Tools.ChangeCheck() : null;
            if (check != null) WriteGate.Accepted = check.Before;
            try
            {
                if (check != null && tool.Writes) check.Before();
                var result = tool.StepHandler != null ? tool.StepHandler(args, progress, giveUp) : tool.ProgressHandler != null ? tool.ProgressHandler(args, progress) : tool.Handler(args);
                sw.Stop();
                var full = result as ToolResult;
                AddCheck(full != null ? full.Data : result as Dictionary<string, object>, check, args);
                if (full != null)
                {
                    if (full.Data != null) full.Text = Json.Serialize(Json.Sanitize(full.Data));
                    Log.Info("<- " + name + (full.IsError ? " recusou/falhou" : " ok") + " (" + sw.ElapsedMilliseconds + " ms, " + full.Text.Length + " chars)");
                    return ToolContent(full);
                }
                var text = result as string ?? Json.Serialize(Json.Sanitize(result), true);
                Log.Info("<- " + name + " ok (" + sw.ElapsedMilliseconds + " ms, " + text.Length + " chars)");
                return ToolText(text, false);
            }
            catch (Exception ex)
            {
                sw.Stop();
                var msg = Com.ComErrors.Describe(ex);
                Log.Warn("<- " + name + " ERRO (" + sw.ElapsedMilliseconds + " ms): " + msg);
                // Erro não prova que nada mudou: o Solid Edge às vezes cria a geometria e lança a exceção.
                var seen = RunCheck(check, args);
                return ToolText("Erro: " + msg + (seen == null || seen.NoDocument ? "" : "\n" + seen.AsText()), true);
            }
            finally { WriteGate.ReadOnlyTool = null; WriteGate.Accepted = null; }
        }

        private static Tools.CheckResult RunCheck(Tools.ChangeCheck check, Dictionary<string, object> args)
        {
            var seen = check == null ? null : check.After(Undoes(args));
            if (seen != null) Log.Info(seen.AsText());
            return seen;
        }

        /// <summary>A chamada, ou uma operação do lote, é o próprio Undo.</summary>
        private static bool Undoes(Dictionary<string, object> args)
        {
            return string.Equals(Json.Str(args, "member"), "Undo", StringComparison.OrdinalIgnoreCase)
                || (Json.Arr(args, "ops") ?? new object[0]).OfType<Dictionary<string, object>>().Any(Undoes);
        }

        private static void AddCheck(Dictionary<string, object> result, Tools.ChangeCheck check, Dictionary<string, object> args)
        {
            var seen = result == null ? null : RunCheck(check, args);
            if (seen == null) return;
            result["conferencia"] = seen.Line;
            if (seen.Warnings.Count > 0) result["avisos"] = seen.Warnings;
        }

        private static Dictionary<string, object> ToolContent(ToolResult r)
        {
            var d = ToolText(r.Text, r.IsError);
            if (!string.IsNullOrEmpty(r.ImageBase64))
                ((List<object>)d["content"]).Add(new Dictionary<string, object>
                {
                    { "type", "image" }, { "data", r.ImageBase64 }, { "mimeType", r.ImageMime ?? "image/jpeg" }
                });
            if (r.Check != null)
                ((List<object>)d["content"]).Add(new Dictionary<string, object> { { "type", "text" }, { "text", r.Check } });
            return d;
        }

        private static Dictionary<string, object> ToolText(string text, bool isError)
        {
            return new Dictionary<string, object>
            {
                { "content", new List<object> { new Dictionary<string, object> { { "type", "text" }, { "text", text } } } },
                { "isError", isError }
            };
        }

        private static Dictionary<string, object> Result(object id, object result)
        {
            return new Dictionary<string, object> { { "jsonrpc", "2.0" }, { "id", id }, { "result", result } };
        }

        private static Dictionary<string, object> ErrorResponse(object id, int code, string message, object data = null)
        {
            var error = new Dictionary<string, object> { { "code", code }, { "message", message } };
            if (data != null) error["data"] = data;
            return new Dictionary<string, object> { { "jsonrpc", "2.0" }, { "id", id }, { "error", error } };
        }

        private static string Clip(string s) { return s == null ? "" : s.Length <= 400 ? s : s.Substring(0, 400) + "…(" + s.Length + " chars)"; }

        /// <summary>Uma mensagem numa linha do stdout; null = nada. Pode vir de qualquer thread.</summary>
        public void Send(Dictionary<string, object> msg)
        {
            if (msg == null) return;
            var json = Json.Serialize(msg);
            try { lock (_sendLock) _out.WriteLine(json); }
            catch (Exception ex) { Log.Error("stdout: falha ao enviar resposta: " + ex); throw; }
        }
    }

    /// <summary>Resposta que já vem pronta (da ponte do AutoEDM), com erro e imagem próprios.</summary>
    internal sealed class ToolResult
    {
        public string Text;
        /// <summary>Resposta em campos, no lugar de Text: recebe a conferência e só então vira texto, sem espaços: quem a usa quer gastar pouco.</summary>
        public Dictionary<string, object> Data;
        public bool IsError;
        public string ImageBase64;
        public string ImageMime;
        /// <summary>O que mudou de fato (Tools.ChangeCheck), medido por este servidor. Sai num bloco próprio: o texto do add-in vai intacto.</summary>
        public string Check;
    }

    internal sealed class ToolDef
    {
        /// <summary>Não toca no modelo: funciona com a guia MCP em "desligado".</summary>
        public bool Ungated;
        /// <summary>Executada pelo add-in do AutoEDM, que também confere a própria trava.</summary>
        public bool Remote;
        /// <summary>Nome no add-in, quando difere de Name (nome repetido).</summary>
        public string RealName;
        /// <summary>Só acrescenta: não apaga nem sobrescreve. Sem isto, a que escreve se anuncia como destrutiva.</summary>
        public bool Additive;
        /// <summary>Lê ou escreve conforme os argumentos, e pede a trava por dentro. Para o cliente, é ferramenta de escrita.</summary>
        public bool MayWrite;
        /// <summary>Mede o documento ativo antes e depois de escrever e diz o que mudou (Tools.ChangeCheck).</summary>
        public bool Checked;
        /// <summary>Não espera a vez no Solid Edge: não o usa, ou só pergunta o estado.</summary>
        public bool NoQueue;
        public bool CanWrite { get { return Writes || MayWrite; } }
        public bool Idempotent;
        /// <summary>Alternativa a Handler para quem relata progresso.</summary>
        public Func<Dictionary<string, object>, Action<string>, object> ProgressHandler;
        /// <summary>Alternativa a Handler para quem executa várias etapas: relata progresso e pergunta, entre elas, se o pedido foi cancelado (a função pode ser null).</summary>
        public Func<Dictionary<string, object>, Action<string>, Func<bool>, object> StepHandler;
        public string Name;
        public string Title;
        public string Description;
        public Dictionary<string, object> InputSchema;
        public bool Writes;
        public Func<Dictionary<string, object>, object> Handler;

        public Dictionary<string, object> Describe()
        {
            var hints = new Dictionary<string, object>
            {
                { "title", Title ?? Name }, { "readOnlyHint", !CanWrite }, { "openWorldHint", false },
                { "destructiveHint", CanWrite && !Additive }
            };
            if (Remote && Writes) hints["idempotentHint"] = Idempotent;
            return new Dictionary<string, object>
            {
                { "name", Name },
                { "title", Title ?? Name },
                { "description", Description + (Writes && !Remote
                    ? " [ALTERA DOCUMENTOS — exige SE_MCP_MODE=write e \"Liberar escrita\" na guia MCP do Solid Edge]" : "") },
                { "inputSchema", InputSchema ?? Schema.Object() },
                { "annotations", hints }
            };
        }
    }

    /// <summary>Atalhos para montar JSON Schema.</summary>
    internal static class Schema
    {
        public static Dictionary<string, object> Object(params object[] props)
        {
            var properties = new Dictionary<string, object>();
            var required = new List<object>();
            for (int i = 0; i + 1 < props.Length; i += 2)
            {
                var key = (string)props[i];
                var req = key.EndsWith("!");
                if (req) { key = key.TrimEnd('!'); required.Add(key); }
                properties[key] = props[i + 1];
            }
            var s = new Dictionary<string, object> { { "type", "object" }, { "properties", properties } };
            if (required.Count > 0) s["required"] = required;
            return s;
        }

        public static Dictionary<string, object> Str(string desc) { return P("string", desc); }
        public static Dictionary<string, object> Int(string desc) { return P("integer", desc); }
        public static Dictionary<string, object> Num(string desc) { return P("number", desc); }
        public static Dictionary<string, object> Bool(string desc) { return P("boolean", desc); }
        public static Dictionary<string, object> Any(string desc) { return new Dictionary<string, object> { { "description", desc } }; }
        public static Dictionary<string, object> Arr(string desc) { return new Dictionary<string, object> { { "type", "array" }, { "description", desc }, { "items", new Dictionary<string, object>() } }; }

        public static Dictionary<string, object> Enum(string desc, params string[] values)
        {
            var p = P("string", desc);
            p["enum"] = values.Cast<object>().ToList();
            return p;
        }

        private static Dictionary<string, object> P(string type, string desc)
        {
            return new Dictionary<string, object> { { "type", type }, { "description", desc } };
        }
    }

    internal static class Json
    {
        private static readonly JavaScriptSerializer Ser = new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 256 };

        public static string Method(Dictionary<string, object> msg) { object m; return msg.TryGetValue("method", out m) ? m as string ?? "" : ""; }

        public static object Parse(string s) { return Ser.DeserializeObject(s); }

        public static string Serialize(object o, bool pretty = false)
        {
            var s = Ser.Serialize(o);
            return pretty ? Pretty(s) : s;
        }

        public static Dictionary<string, object> Obj(Dictionary<string, object> d, string k)
        {
            object v; return d != null && d.TryGetValue(k, out v) ? v as Dictionary<string, object> : null;
        }

        public static string Str(Dictionary<string, object> d, string k, string def = null)
        {
            object v; return d != null && d.TryGetValue(k, out v) && v != null ? Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture) : def;
        }

        public static int Int(Dictionary<string, object> d, string k, int def)
        {
            object v; return d != null && d.TryGetValue(k, out v) && v != null ? Convert.ToInt32(v, System.Globalization.CultureInfo.InvariantCulture) : def;
        }

        public static double? Num(Dictionary<string, object> d, string k)
        {
            object v; return d != null && d.TryGetValue(k, out v) && v != null ? (double?)Convert.ToDouble(v, System.Globalization.CultureInfo.InvariantCulture) : null;
        }

        public static bool Bool(Dictionary<string, object> d, string k, bool def)
        {
            object v; return d != null && d.TryGetValue(k, out v) && v != null ? Convert.ToBoolean(v, System.Globalization.CultureInfo.InvariantCulture) : def;
        }

        public static object[] Arr(Dictionary<string, object> d, string k)
        {
            object v;
            if (d == null || !d.TryGetValue(k, out v) || v == null) return null;
            var a = v as object[];
            if (a != null) return a;
            var l = v as ArrayList;
            return l != null ? l.ToArray() : new[] { v };
        }

        /// <summary>Troca NaN/Infinito (JSON inválido) por null, recursivamente.</summary>
        public static object Sanitize(object o)
        {
            if (o is double) { var d = (double)o; return double.IsNaN(d) || double.IsInfinity(d) ? null : (object)d; }
            if (o is float) { var f = (float)o; return float.IsNaN(f) || float.IsInfinity(f) ? null : (object)f; }
            var dict = o as IDictionary<string, object>;
            if (dict != null)
            {
                var r = new Dictionary<string, object>();
                foreach (var kv in dict) r[kv.Key] = Sanitize(kv.Value);
                return r;
            }
            if (o is string || o == null) return o;
            var en = o as IEnumerable;
            if (en != null && !(o is IDictionary))
            {
                var r = new List<object>();
                foreach (var x in en) r.Add(Sanitize(x));
                return r;
            }
            return o;
        }

        /// <summary>Indenta JSON compacto (2 espaços) respeitando strings.</summary>
        public static string Pretty(string json)
        {
            var sb = new System.Text.StringBuilder(json.Length * 2);
            int indent = 0; bool inStr = false;
            for (int i = 0; i < json.Length; i++)
            {
                char c = json[i];
                if (inStr)
                {
                    sb.Append(c);
                    if (c == '\\' && i + 1 < json.Length) { sb.Append(json[++i]); continue; }
                    if (c == '"') inStr = false;
                    continue;
                }
                switch (c)
                {
                    case '"': inStr = true; sb.Append(c); break;
                    case '{': case '[':
                        if (i + 1 < json.Length && (json[i + 1] == '}' || json[i + 1] == ']')) { sb.Append(c).Append(json[++i]); break; }
                        sb.Append(c).Append('\n').Append(' ', ++indent * 2); break;
                    case '}': case ']':
                        sb.Append('\n').Append(' ', --indent * 2).Append(c); break;
                    case ',': sb.Append(c).Append('\n').Append(' ', indent * 2); break;
                    case ':': sb.Append(": "); break;
                    default: sb.Append(c); break;
                }
            }
            return sb.ToString();
        }
    }
}
