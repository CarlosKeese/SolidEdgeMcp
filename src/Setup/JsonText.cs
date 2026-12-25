using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace SolidEdgeMcp.Setup
{
    /// <summary>O arquivo não pôde ser lido ou alterado com segurança. A mensagem vai para o usuário; nada foi gravado.</summary>
    internal sealed class SetupException : Exception { public SetupException(string message) : base(message) { } }

    /// <summary>
    /// Troca, põe ou tira UM item de um JSON alterando só o trecho dele. Regravar o arquivo inteiro mudaria a formatação, os números e a
    /// ordem do que é de outros programas. Leitura estrita: comentário, vírgula sobrando ou chave repetida = recusa.
    /// </summary>
    internal sealed class JsonText
    {
        private sealed class Node { public int Start, End; public List<Member> Members; }
        private sealed class Member { public int Start; public string Key; public Node Value; }

        private readonly string _s;
        private readonly Node _root;
        private readonly string _nl, _unit;
        private int _i;

        public JsonText(string text)
        {
            _s = string.IsNullOrWhiteSpace(text) ? "{}" : text;
            Space(); _root = Value(0); Space();
            if (_i != _s.Length) throw Bad();
            if (_root.Members == null) throw new SetupException("O arquivo não começa com um objeto JSON.");
            _nl = _s.Contains("\r\n") ? "\r\n" : "\n";
            _unit = "  ";
            if (_root.Members.Count > 0)
            {
                int k = _root.Members[0].Start, line = _s.LastIndexOf('\n', k) + 1;
                var lead = _s.Substring(line, k - line);
                if (line > 0 && lead.Length > 0 && lead.Trim(' ', '\t').Length == 0) _unit = lead;
            }
        }

        /// <summary>Texto do valor em group.name; null = não existe.</summary>
        public string Get(string group, string name)
        {
            var g = Group(group);
            var m = g == null ? null : Find(g, name);
            return m == null ? null : _s.Substring(m.Value.Start, m.Value.End - m.Value.Start);
        }

        public string Set(string group, string name, object value)
        {
            var g = Group(group);
            if (g == null) return Add(_root, 0, group, new Dictionary<string, object> { { name, value } });
            var m = Find(g, name);
            return m == null ? Add(g, 1, name, value) : Replace(m.Value.Start, m.Value.End, Write(value, _unit, 2, _nl));
        }

        public string Remove(string group, string name)
        {
            var g = Group(group);
            var m = g == null ? null : Find(g, name);
            if (m == null) return _s;
            int at = g.Members.IndexOf(m);
            if (g.Members.Count == 1) return Replace(g.Start, g.End, "{}");
            return at + 1 < g.Members.Count ? Replace(m.Start, g.Members[at + 1].Start, "") : Replace(g.Members[at - 1].Value.End, m.Value.End, "");
        }

        private Node Group(string name)
        {
            var m = Find(_root, name);
            if (m == null) return null;
            if (m.Value.Members == null) throw new SetupException("'" + name + "' não é um objeto neste arquivo.");
            return m.Value;
        }

        private static Member Find(Node o, string key)
        {
            var all = o.Members.Where(m => m.Key == key).ToList();
            if (all.Count > 1) throw new SetupException("'" + key + "' aparece mais de uma vez neste arquivo.");
            return all.Count == 0 ? null : all[0];
        }

        private string Add(Node o, int level, string key, object value)
        {
            var item = _nl + Indent(_unit, level + 1) + Quote(key) + ": " + Write(value, _unit, level + 1, _nl);
            if (o.Members.Count == 0) return Replace(o.Start, o.End, "{" + item + _nl + Indent(_unit, level) + "}");
            int end = o.Members[o.Members.Count - 1].Value.End;
            return Replace(end, end, "," + item);
        }

        private string Replace(int from, int to, string with) { return _s.Substring(0, from) + with + _s.Substring(to); }
        private static string Indent(string unit, int n) { return string.Concat(Enumerable.Repeat(unit, n)); }

        // ---------------------------------------------------------------- escrita

        public static string Write(object v, string unit, int level, string nl)
        {
            if (v == null) return "null";
            if (v is string) return Quote((string)v);
            if (v is bool) return (bool)v ? "true" : "false";
            var d = v as IDictionary<string, object>;
            if (d != null)
            {
                if (d.Count == 0) return "{}";
                return "{" + string.Join(",", d.Select(p => nl + Indent(unit, level + 1) + Quote(p.Key) + ": " + Write(p.Value, unit, level + 1, nl))) + nl + Indent(unit, level) + "}";
            }
            var a = v as IEnumerable;
            if (a != null) return "[" + string.Join(", ", a.Cast<object>().Select(x => Write(x, unit, level + 1, nl))) + "]";
            return v is double ? ((double)v).ToString("R", CultureInfo.InvariantCulture) : Convert.ToString(v, CultureInfo.InvariantCulture);
        }

        private static string Quote(string s)
        {
            var b = new StringBuilder("\"");
            foreach (var c in s)
            {
                if (c == '"' || c == '\\') b.Append('\\').Append(c);
                else if (c < ' ') b.Append("\\u").Append(((int)c).ToString("x4"));
                else b.Append(c);
            }
            return b.Append('"').ToString();
        }

        // ---------------------------------------------------------------- leitura

        private SetupException Bad()
        {
            int line = _s.Take(Math.Min(_i, _s.Length)).Count(c => c == '\n') + 1;
            return new SetupException("O arquivo não é um JSON simples (linha " + line + "): pode ter comentário, vírgula sobrando ou erro.");
        }

        private char Peek() { if (_i >= _s.Length) throw Bad(); return _s[_i]; }
        private void Expect(char c) { if (Peek() != c) throw Bad(); _i++; }
        private void Space() { while (_i < _s.Length && (_s[_i] == ' ' || _s[_i] == '\t' || _s[_i] == '\r' || _s[_i] == '\n')) _i++; }

        private Node Value(int depth)
        {
            if (depth > 200) throw Bad();
            var n = new Node { Start = _i };
            char c = Peek();
            if (c == '{')
            {
                _i++; Space(); n.Members = new List<Member>();
                if (Peek() == '}') _i++;
                else
                    while (true)
                    {
                        var m = new Member { Start = _i, Key = Text() };
                        Space(); Expect(':'); Space();
                        m.Value = Value(depth + 1); n.Members.Add(m); Space();
                        if (Peek() == '}') { _i++; break; }
                        Expect(','); Space();
                    }
            }
            else if (c == '[')
            {
                _i++; Space();
                if (Peek() == ']') _i++;
                else
                    while (true)
                    {
                        Value(depth + 1); Space();
                        if (Peek() == ']') { _i++; break; }
                        Expect(','); Space();
                    }
            }
            else if (c == '"') Text();
            else
            {
                while (_i < _s.Length && (char.IsLetterOrDigit(_s[_i]) || _s[_i] == '-' || _s[_i] == '+' || _s[_i] == '.')) _i++;
                var w = _s.Substring(n.Start, _i - n.Start);
                if (w != "true" && w != "false" && w != "null"
                    && !System.Text.RegularExpressions.Regex.IsMatch(w, @"\A-?(0|[1-9][0-9]*)(\.[0-9]+)?([eE][-+]?[0-9]+)?\z")) { _i = n.Start; throw Bad(); }
            }
            n.End = _i;
            return n;
        }

        private string Text()
        {
            Expect('"');
            var b = new StringBuilder();
            while (true)
            {
                char c = Peek(); _i++;
                if (c == '"') return b.ToString();
                if (c < ' ') throw Bad();
                if (c != '\\') { b.Append(c); continue; }
                c = Peek(); _i++;
                int at = "\"\\/bfnrt".IndexOf(c);
                if (at >= 0) { b.Append("\"\\/\b\f\n\r\t"[at]); continue; }
                int code;
                if (c != 'u' || _i + 4 > _s.Length || !int.TryParse(_s.Substring(_i, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out code)) throw Bad();
                b.Append((char)code); _i += 4;
            }
        }
    }
}
