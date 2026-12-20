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
        private static readonly string[] SupportedVersions = { "2025-11-25", "2025-06-18", "2025-03-26", "2024-11-05" };
        private readonly TextWriter _out;
        private readonly Dictionary<string, ToolDef> _tools;
        private readonly AutoEdmTools _autoEdm;

        public McpServer(TextWriter output, AutoEdmBridge bridge)
        {
            _out = output;
            _tools = Tools.Registry.All().ToDictionary(t => t.Name);
            _autoEdm = new AutoEdmTools(bridge, _tools.Keys);
            foreach (var t in _autoEdm.Fixed()) _tools.Add(t.Name, t);
            WriteGate.Probe = bridge.Probe;
        }

        /// <summary>Nativas e fixas primeiro, sempre na mesma ordem; depois as do AutoEDM, se a ponte as entregar.</summary>
        private List<object> ListTools()
        {
            _autoEdm.Refresh();
            return _tools.Values.Concat(_autoEdm.Current).Select(t => (object)t.Describe()).ToList();
        }

        public void HandleLine(string line)
        {
            Dictionary<string, object> msg;
            try { msg = Json.Parse(line) as Dictionary<string, object>; }
            catch (Exception ex)
            {
                Log.Error("JSON inválido recebido (" + ex.GetType().Name + ": " + ex.Message + "): " + Clip(line));
                Send(ErrorResponse(null, -32700, "JSON inválido: " + ex.Message));
                return;
            }
            if (msg == null) { Log.Error("Mensagem não é objeto JSON: " + Clip(line)); Send(ErrorResponse(null, -32600, "Requisição inválida")); return; }

            object id;
            bool hasId = msg.TryGetValue("id", out id);
            object methodObj;
            msg.TryGetValue("method", out methodObj);
            var method = methodObj as string;
            if (method == null) return; // resposta do cliente a algo nosso — ignoramos (não fazemos requests ao cliente)

            if (method != "tools/call") Log.Info("<= " + method + (hasId ? " id=" + Json.Serialize(id) : ""));
            var prms = Json.Obj(msg, "params") ?? new Dictionary<string, object>();
            try
            {
                switch (method)
                {
                    case "initialize":
                        Send(Result(id, Initialize(prms)));
                        break;
                    case "ping":
                        Send(Result(id, new Dictionary<string, object>()));
                        break;
                    case "tools/list":
                        Send(Result(id, new Dictionary<string, object> { { "tools", ListTools() } }));
                        break;
                    case "tools/call":
                        Send(Result(id, CallTool(prms)));
                        break;
                    case "resources/list":
                        Send(Result(id, new Dictionary<string, object> { { "resources", new List<object>() } }));
                        break;
                    case "prompts/list":
                        Send(Result(id, new Dictionary<string, object> { { "prompts", new List<object>() } }));
                        break;
                    default:
                        if (method.StartsWith("notifications/")) return; // notificações não têm resposta
                        if (hasId) Send(ErrorResponse(id, -32601, "Método não suportado: " + method));
                        break;
                }
            }
            catch (Exception ex)
            {
                Log.Error(method + " falhou: " + ex);
                if (hasId) Send(ErrorResponse(id, -32603, ex.Message));
            }
        }

        private Dictionary<string, object> Initialize(Dictionary<string, object> prms)
        {
            var requested = Json.Str(prms, "protocolVersion");
            var version = SupportedVersions.Contains(requested) ? requested : SupportedVersions[0];
            Log.Info("initialize: cliente pediu protocolo " + (requested ?? "?") + ", respondendo " + version);
            return new Dictionary<string, object>
            {
                { "protocolVersion", version },
                { "capabilities", new Dictionary<string, object> { { "tools", new Dictionary<string, object> { { "listChanged", false } } } } },
                { "serverInfo", new Dictionary<string, object> { { "name", Program.ServerName }, { "version", Program.ServerVersion } } },
                { "instructions", Instructions.Text }
            };
        }

        private Dictionary<string, object> CallTool(Dictionary<string, object> prms)
        {
            var name = Json.Str(prms, "name");
            var args = Json.Obj(prms, "arguments") ?? new Dictionary<string, object>();
            ToolDef tool;
            if (name == null) return ToolText("Faltou o nome da ferramenta ('name').", true);
            if (!_tools.TryGetValue(name, out tool) && (tool = _autoEdm.Find(name)) == null)
                return ToolText("Ferramenta desconhecida: " + name + ". Se ela é do AutoEDM, chame " + AutoEdmTools.ListTool + " para ver o estado da ponte.", true);

            // Ferramenta do AutoEDM: quem confere a trava é o add-in, dentro do Solid Edge.
            if (tool.Writes && !tool.Remote)
            {
                var refusal = WriteGate.Refusal("a ferramenta '" + name + "'");
                if (refusal != null) { Log.Warn("<- " + name + " recusada: " + refusal); return ToolText(refusal, true); }
            }

            var sw = System.Diagnostics.Stopwatch.StartNew();
            Log.Info("-> " + name + " " + Json.Serialize(args));
            try
            {
                var result = tool.ProgressHandler != null ? tool.ProgressHandler(args, ProgressSender(prms)) : tool.Handler(args);
                sw.Stop();
                var full = result as ToolResult;
                if (full != null)
                {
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
                return ToolText("Erro: " + msg, true);
            }
        }

        /// <summary>null quando o cliente não pediu progresso (_meta.progressToken).</summary>
        private Action<string> ProgressSender(Dictionary<string, object> prms)
        {
            object token;
            var meta = Json.Obj(prms, "_meta");
            if (meta == null || !meta.TryGetValue("progressToken", out token) || token == null) return null;
            int n = 0;
            return text => Send(new Dictionary<string, object>
            {
                { "jsonrpc", "2.0" }, { "method", "notifications/progress" },
                { "params", new Dictionary<string, object> { { "progressToken", token }, { "progress", ++n }, { "message", text } } }
            });
        }

        private static Dictionary<string, object> ToolContent(ToolResult r)
        {
            var d = ToolText(r.Text, r.IsError);
            if (!string.IsNullOrEmpty(r.ImageBase64))
                ((List<object>)d["content"]).Add(new Dictionary<string, object>
                {
                    { "type", "image" }, { "data", r.ImageBase64 }, { "mimeType", r.ImageMime ?? "image/jpeg" }
                });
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

        private static Dictionary<string, object> ErrorResponse(object id, int code, string message)
        {
            return new Dictionary<string, object>
            {
                { "jsonrpc", "2.0" }, { "id", id },
                { "error", new Dictionary<string, object> { { "code", code }, { "message", message } } }
            };
        }

        private static string Clip(string s) { return s == null ? "" : s.Length <= 400 ? s : s.Substring(0, 400) + "…(" + s.Length + " chars)"; }

        private void Send(Dictionary<string, object> msg)
        {
            try { _out.WriteLine(Json.Serialize(msg)); }
            catch (Exception ex) { Log.Error("stdout: falha ao enviar resposta: " + ex); throw; }
        }
    }

    /// <summary>Resposta que já vem pronta (da ponte do AutoEDM), com erro e imagem próprios.</summary>
    internal sealed class ToolResult
    {
        public string Text;
        public bool IsError;
        public string ImageBase64;
        public string ImageMime;
    }

    internal sealed class ToolDef
    {
        /// <summary>Executada pelo add-in do AutoEDM: a trava de escrita é dele, não do WriteGate.</summary>
        public bool Remote;
        /// <summary>Nome no add-in, quando difere de Name (nome repetido).</summary>
        public string RealName;
        public bool Additive;
        public bool Idempotent;
        /// <summary>Alternativa a Handler para quem relata progresso.</summary>
        public Func<Dictionary<string, object>, Action<string>, object> ProgressHandler;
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
                { "title", Title ?? Name }, { "readOnlyHint", !Writes }, { "openWorldHint", false },
                { "destructiveHint", Remote && Writes && !Additive }
            };
            if (Remote && Writes) hints["idempotentHint"] = Idempotent;
            return new Dictionary<string, object>
            {
                { "name", Name },
                { "title", Title ?? Name },
                { "description", Description + (Writes && !Remote
                    ? " [ALTERA DOCUMENTOS — exige SE_MCP_MODE=write e, com o AutoEDM no Solid Edge, \"Liberar escrita\" na ribbon]" : "") },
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
