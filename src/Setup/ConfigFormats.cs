using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace SolidEdgeMcp.Setup
{
    /// <summary>Como um programa de IA está ligado a este servidor hoje.</summary>
    internal sealed class ServerEntry
    {
        public string Command;
        public string[] Args = new string[0];
        public Dictionary<string, string> Env = new Dictionary<string, string>();
        public bool ReadOnly
        {
            get { string m; return !Env.TryGetValue(Mode, out m) || !(m.Equals("write", StringComparison.OrdinalIgnoreCase) || m.Equals("true", StringComparison.OrdinalIgnoreCase) || m == "1"); }
        }

        /// <summary>Lista curta de ferramentas (docs/PLANO_PERFIS.md).</summary>
        public bool ShortList { get { string t; return Env.TryGetValue(Tools, out t) && Config.ParseShortList(t); } }

        public const string Mode = "SE_MCP_MODE", Tools = "SE_MCP_TOOLS", Essential = "essencial";
        public static string ModeValue(bool readOnly) { return readOnly ? "read" : "write"; }

        /// <summary>Entrada anterior deste mesmo programa: os argumentos dela ainda valem.</summary>
        public static bool IsOurs(string command)
        {
            var c = command ?? "";
            return c.Substring(c.LastIndexOfAny(new[] { '\\', '/' }) + 1).Equals("SolidEdgeMcp.exe", StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>Um formato de arquivo de configuração. Recebe e devolve o texto inteiro; quem grava é o AiClient.</summary>
    internal abstract class ConfigFormat
    {
        protected const string Name = Program.ServerName; // o mod ponte-autoedm acha o se_status por este nome
        public abstract ServerEntry Read(string text);
        public abstract string Set(string text, string exe, bool readOnly, bool shortList = false);
        public abstract string Remove(string text);
        /// <summary>Só o nosso trecho, para mostrar antes de gravar ou para colar à mão.</summary>
        public abstract string Snippet(string exe, bool readOnly, bool shortList = false);
    }

    /// <summary>{"mcpServers": {"solid-edge": {...}}}, com o que cada programa pede a mais.</summary>
    internal sealed class JsonFormat : ConfigFormat
    {
        private const string Group = "mcpServers";
        private readonly Dictionary<string, object> _extra;
        public JsonFormat(Dictionary<string, object> extra = null) { _extra = extra ?? new Dictionary<string, object>(); }

        public override ServerEntry Read(string text)
        {
            var d = Entry(new JsonText(text));
            if (d == null) return null;
            var e = new ServerEntry { Command = Json.Str(d, "command") ?? "" };
            if (d.ContainsKey("args")) e.Args = (Json.Arr(d, "args") ?? new object[0]).Select(Convert.ToString).ToArray();
            var env = Json.Obj(d, "env");
            if (env != null) foreach (var k in env.Keys) e.Env[k] = Json.Str(env, k, "");
            return e;
        }

        public override string Set(string text, string exe, bool readOnly, bool shortList = false)
        {
            var t = new JsonText(text);
            return Checked(t.Set(Group, Name, Build(Entry(t), exe, readOnly, shortList)), exe);
        }

        public override string Remove(string text) { return new JsonText(text).Remove(Group, Name); }

        public override string Snippet(string exe, bool readOnly, bool shortList = false)
        {
            return JsonText.Write(new Dictionary<string, object> { { Group, new Dictionary<string, object> { { Name, Build(null, exe, readOnly, shortList) } } } }, "  ", 0, "\r\n");
        }

        private static Dictionary<string, object> Entry(JsonText t)
        {
            var raw = t.Get(Group, Name);
            if (raw == null) return null;
            var d = Json.Parse(raw) as Dictionary<string, object>;
            if (d == null) throw new SetupException("A entrada '" + Name + "' deste arquivo não é um objeto.");
            return d;
        }

        /// <summary>O que o usuário acrescentou à entrada (tempo limite, ferramentas, variáveis) continua.</summary>
        private Dictionary<string, object> Build(Dictionary<string, object> old, string exe, bool readOnly, bool shortList)
        {
            var d = old != null && old.ContainsKey("command") ? new Dictionary<string, object>(old) : new Dictionary<string, object>();
            var keepArgs = ServerEntry.IsOurs(Json.Str(d, "command")) && d.ContainsKey("args");
            d["command"] = exe;
            if (!keepArgs) d["args"] = new object[0];
            var env = new Dictionary<string, object>(Json.Obj(d, "env") ?? new Dictionary<string, object>());
            env[ServerEntry.Mode] = ServerEntry.ModeValue(readOnly);
            if (shortList) env[ServerEntry.Tools] = ServerEntry.Essential; else env.Remove(ServerEntry.Tools);
            d["env"] = env;
            foreach (var p in _extra) if (!d.ContainsKey(p.Key)) d[p.Key] = p.Value;
            if (d.ContainsKey("disabled")) d["disabled"] = false;
            return d;
        }

        private string Checked(string result, string exe)
        {
            var e = Read(result);
            if (e == null || e.Command != exe) throw new SetupException("O resultado não ficou como o esperado; nada foi gravado.");
            return result;
        }
    }

    /// <summary>
    /// ~/.codex/config.toml. Só conhece as tabelas [mcp_servers.solid-edge] e as que ficam dentro dela; o resto do arquivo passa
    /// intacto. Nosso servidor escrito de outro jeito (tabela em linha, chave com ponto) = recusa.
    /// </summary>
    internal sealed class CodexFormat : ConfigFormat
    {
        private static readonly Regex Ours = new Regex(@"^\s*\[\s*mcp_servers\s*\.\s*(?:solid-edge|""solid-edge""|'solid-edge')\s*(?:\.\s*(?<sub>.+?)\s*)?\]\s*(?:#.*)?$");
        private static readonly Regex Unusual = new Regex(@"^\s*(?:mcp_servers\s*[.=]|[""']?solid-edge[""']?\s*[.=])");
        private static readonly Regex KeyValue = new Regex(@"\A\s*(?<k>[A-Za-z0-9_.""'-]+?)\s*=\s*(?<v>.*)\z", RegexOptions.Singleline);
        private const string Str = @"(?:""(?:[^""\\]|\\.)*""|'[^']*')";
        private static readonly Regex Pair = new Regex(@"\G\s*(?<k>[A-Za-z0-9_-]+|" + Str + @")\s*=\s*(?<v>" + Str + @")\s*(?:,|\z)");

        private sealed class Section { public int Start, End; public string Sub; }
        private sealed class Parsed
        {
            public List<string> Lines; public List<bool> Top; public List<Section> Sections = new List<Section>();
            public string Command; public string Args; public bool Disabled;
            public List<string> Other = new List<string>();                                            // chaves que não são nossas, como estavam
            public List<KeyValuePair<string, string>> Env = new List<KeyValuePair<string, string>>();  // nome e valor já lidos
        }

        public override ServerEntry Read(string text)
        {
            var p = Parse(text);
            if (p.Sections.Count == 0 || p.Disabled) return null;
            var e = new ServerEntry { Command = p.Command ?? "" };
            if (p.Args != null) e.Args = Regex.Matches(p.Args, Str).Cast<Match>().Select(m => Unquote(m.Value)).ToArray();
            foreach (var v in p.Env) e.Env[v.Key] = v.Value;
            return e;
        }

        public override string Set(string text, string exe, bool readOnly, bool shortList = false)
        {
            var p = Parse(text);
            var nl = (text ?? "").Contains("\r\n") || string.IsNullOrEmpty(text) ? "\r\n" : "\n";
            var block = new List<string> { "[mcp_servers." + Name + "]", "command = " + Quote(exe) };
            block.Add(p.Args != null && ServerEntry.IsOurs(p.Command) ? p.Args : "args = []");
            // O padrão do Codex é 10 s para subir e 60 s por ferramenta; só a espera da vez chega a 120 s.
            if (!p.Other.Any(o => o.TrimStart().StartsWith("startup_timeout_"))) block.Add("startup_timeout_sec = 30");
            if (!p.Other.Any(o => o.TrimStart().StartsWith("tool_timeout_sec"))) block.Add("tool_timeout_sec = 600");
            block.AddRange(p.Other);
            var env = p.Env.Where(v => v.Key != ServerEntry.Mode && v.Key != ServerEntry.Tools).ToList();
            env.Add(new KeyValuePair<string, string>(ServerEntry.Mode, ServerEntry.ModeValue(readOnly)));
            if (shortList) env.Add(new KeyValuePair<string, string>(ServerEntry.Tools, ServerEntry.Essential));
            block.Add("env = { " + string.Join(", ", env.Select(v => (Regex.IsMatch(v.Key, @"\A[A-Za-z0-9_-]+\z") ? v.Key : Quote(v.Key)) + " = " + Quote(v.Value))) + " }");
            foreach (var s in p.Sections.Where(s => s.Sub != null && s.Sub != "env"))
            {
                block.Add("");
                block.AddRange(p.Lines.Skip(s.Start).Take(s.End - s.Start));
            }

            block = block.SelectMany(b => b.Split('\n')).ToList(); // valor de várias linhas: uma por item, para a quebra sair igual à do arquivo

            List<string> result;
            if (p.Sections.Count > 0) { int at = p.Sections[0].Start; result = Without(p); result.InsertRange(at, block); }
            else
            {
                result = p.Lines;
                while (result.Count > 0 && result[result.Count - 1].Trim().Length == 0) result.RemoveAt(result.Count - 1);
                if (result.Count > 0) result.Add("");
                result.AddRange(block); result.Add("");
            }
            var done = string.Join(nl, result);
            var e = Read(done);
            if (e == null || e.Command != exe || e.ReadOnly != readOnly || e.ShortList != shortList) throw new SetupException("O resultado não ficou como o esperado; nada foi gravado.");
            return done;
        }

        public override string Remove(string text)
        {
            var p = Parse(text);
            if (p.Sections.Count == 0) return text;
            int at = p.Sections[0].Start;
            var l = Without(p);
            while (at > 0 && at < l.Count && l[at - 1].Trim().Length == 0 && l[at].Trim().Length == 0) l.RemoveAt(at);
            return string.Join(text.Contains("\r\n") ? "\r\n" : "\n", l);
        }

        public override string Snippet(string exe, bool readOnly, bool shortList = false) { return Set("", exe, readOnly, shortList).TrimEnd(); }

        private static List<string> Without(Parsed p)
        {
            return p.Lines.Where((l, i) => !p.Sections.Any(s => i >= s.Start && i < s.End)).ToList();
        }

        private static Parsed Parse(string text)
        {
            var p = new Parsed { Lines = Regex.Split(text ?? "", "\r?\n").ToList() };
            p.Top = TopLevel(p.Lines);
            for (int i = 0; i < p.Lines.Count; i++)
            {
                if (!p.Top[i]) continue;
                var m = Ours.Match(p.Lines[i]);
                if (!m.Success) { if (Unusual.IsMatch(p.Lines[i])) throw Odd(); continue; }
                var s = new Section { Start = i, Sub = m.Groups["sub"].Success ? m.Groups["sub"].Value : null };
                int end = i + 1;
                while (end < p.Lines.Count && !(p.Top[end] && p.Lines[end].TrimStart().StartsWith("["))) end++;
                i = end - 1;
                while (end > s.Start + 1 && p.Top[end - 1] && (p.Lines[end - 1].Trim().Length == 0 || p.Lines[end - 1].TrimStart().StartsWith("#"))) end--; // é do que vem depois
                s.End = end;
                if (p.Sections.Any(x => x.Sub == s.Sub)) throw Odd();
                p.Sections.Add(s);
                if (s.Sub == null || s.Sub == "env") ReadKeys(p, s);
            }
            return p;
        }

        private static void ReadKeys(Parsed p, Section s)
        {
            for (int i = s.Start + 1; i < s.End; )
            {
                int n = i + 1;
                while (n < s.End && !p.Top[n]) n++;
                var raw = string.Join("\n", p.Lines.Skip(i).Take(n - i));
                i = n;
                if (raw.Trim().Length == 0) continue;
                if (raw.TrimStart().StartsWith("#")) { if (s.Sub == null) p.Other.Add(raw); continue; }
                var m = KeyValue.Match(raw);
                if (!m.Success) throw Odd();
                string k = m.Groups["k"].Value, v = m.Groups["v"].Value.Trim();
                if (s.Sub == "env" || k.StartsWith("env.")) p.Env.Add(OnePair((s.Sub == "env" ? k : k.Substring(4)) + " = " + v));
                else if (k == "command") p.Command = OnePair("command = " + v).Value;
                else if (k == "args") p.Args = raw;
                else if (k == "env") p.Env.AddRange(Inline(v));
                else if (k == "enabled") p.Disabled = v.StartsWith("false");
                else p.Other.Add(raw);
            }
        }

        private static KeyValuePair<string, string> OnePair(string text)
        {
            var m = Regex.Match(text, @"\A(?<k>[A-Za-z0-9_-]+|" + Str + @")\s*=\s*(?<v>" + Str + @")\s*(?:#.*)?\z");
            if (!m.Success) throw Odd();
            return new KeyValuePair<string, string>(Unquote(m.Groups["k"].Value), Unquote(m.Groups["v"].Value));
        }

        private static IEnumerable<KeyValuePair<string, string>> Inline(string v)
        {
            var body = Regex.Match(v, @"\A\{(?<b>.*)\}\s*(?:#[^}]*)?\z", RegexOptions.Singleline);
            if (!body.Success) throw Odd();
            var b = body.Groups["b"].Value.Trim();
            var r = new List<KeyValuePair<string, string>>();
            int at = 0;
            while (at < b.Length)
            {
                var m = Pair.Match(b, at);
                if (!m.Success) throw Odd();
                r.Add(new KeyValuePair<string, string>(Unquote(m.Groups["k"].Value), Unquote(m.Groups["v"].Value)));
                at = m.Index + m.Length;
            }
            return r;
        }

        /// <summary>Quais linhas começam fora de texto longo e de lista de várias linhas: só nelas "[" abre uma tabela.</summary>
        private static List<bool> TopLevel(List<string> lines)
        {
            var top = new List<bool>();
            string quote = null; int depth = 0; // quote: """ ou ''' ainda aberto
            foreach (var l in lines)
            {
                top.Add(quote == null && depth == 0);
                for (int i = 0; i < l.Length; i++)
                {
                    if (quote != null)
                    {
                        if (quote[0] == '"' && l[i] == '\\') { i++; continue; }
                        if (string.CompareOrdinal(l, i, quote, 0, 3) != 0) continue;
                        while (i + 3 < l.Length && l[i + 3] == quote[0]) i++; // até duas aspas podem encostar no fechamento
                        quote = null; i += 2; continue;
                    }
                    char c = l[i];
                    if (c == '#') break;
                    if (c == '[' || c == '{') depth++;
                    else if (c == ']' || c == '}') { if (--depth < 0) throw Broken(); }
                    else if (c == '"' || c == '\'')
                    {
                        var three = new string(c, 3);
                        if (string.CompareOrdinal(l, i, three, 0, 3) == 0) { quote = three; i += 2; continue; }
                        for (i++; i < l.Length && l[i] != c; i++) if (c == '"' && l[i] == '\\') i++;
                        if (i >= l.Length) throw Broken();
                    }
                }
            }
            if (quote != null || depth != 0) throw Broken();
            return top;
        }

        private static SetupException Broken() { return new SetupException("O config.toml tem um texto ou uma lista que não fecha."); }
        private static SetupException Odd() { return new SetupException("O config.toml já tem o '" + Name + "' escrito de um jeito que não sei alterar com segurança."); }

        private static string Quote(string s)
        {
            if (s.IndexOf('\'') < 0 && !s.Any(char.IsControl)) return "'" + s + "'";
            var b = new StringBuilder("\"");
            foreach (var c in s)
                if (c == '"' || c == '\\') b.Append('\\').Append(c);
                else if (char.IsControl(c)) b.Append("\\u").Append(((int)c).ToString("X4"));
                else b.Append(c);
            return b.Append('"').ToString();
        }

        private static string Unquote(string s)
        {
            if (s.Length < 2 || (s[0] != '"' && s[0] != '\'')) return s;
            var t = s.Substring(1, s.Length - 2);
            if (s[0] == '\'') return t;
            return Regex.Replace(t, @"\\(u[0-9A-Fa-f]{4}|U[0-9A-Fa-f]{8}|.)", m =>
            {
                var e = m.Groups[1].Value;
                if (e.Length > 1) return char.ConvertFromUtf32(Convert.ToInt32(e.Substring(1), 16));
                int at = "btnfr\"\\".IndexOf(e[0]);
                if (at < 0) throw Odd();
                return "\b\t\n\f\r\"\\"[at].ToString();
            });
        }
    }
}
