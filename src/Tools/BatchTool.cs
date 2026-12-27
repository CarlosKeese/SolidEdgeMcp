using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using SolidEdgeMcp.AutoEdm;
using SolidEdgeMcp.Com;

namespace SolidEdgeMcp.Tools
{
    /// <summary>
    /// Lote de operações do se_call numa chamada só, o resultado de uma servindo à seguinte (docs/PLANO_LOTE.md).
    /// Cada operação passa pela mesma trava do se_call. Para no primeiro problema e não desfaz nada: desfazer mexeria no
    /// Ctrl+Z do usuário. A vez no Solid Edge e a conferência são uma só, porque o lote é uma ferramenta só.
    /// </summary>
    internal static class BatchTool
    {
        public const int MaxOps = 40;
        /// <summary>Passado isto, não começa a próxima. Tem de caber na espera de quem está na fila (SeQueue.MaxWait).</summary>
        internal static TimeSpan MaxTime = TimeSpan.FromSeconds(60);

        private static readonly string[] Roots = { "app", "application", "doc", "activedocument", "sel", "selectset" };
        private static readonly string[] Keys = { "as", "target", "member", "kind", "args" };
        private static readonly Regex NameShape = new Regex(@"^[\p{L}_]\w{0,39}$");
        private static readonly Regex Quoted = new Regex("\"[^\"]*\"");
        private static readonly Regex Ref = new Regex(@"@(\w+)");

        private sealed class Op
        {
            public int N;
            public string As, Target, Member, Kind;
            public object[] Args;
            public bool ReadsPath { get { return Member == null; } }
            public string Key { get { return As ?? N.ToString(CultureInfo.InvariantCulture); } }
            public string Label { get { return Member == null ? Target : Target + "." + Member; } }
        }

        public static IEnumerable<ToolDef> Defs()
        {
            yield return new ToolDef
            {
                Name = "se_batch",
                MayWrite = true,
                Checked = true,
                Title = "Executar várias operações",
                Description = "Executa até " + MaxOps + " operações do se_call numa chamada só, em ordem, usando o resultado de uma na seguinte. Gasta bem menos tokens que chamadas soltas: "
                    + "use quando já conhece as assinaturas e a sequência; para descobrir, use se_api_search e se_inspect antes. Pode ALTERAR ou APAGAR; a trava de escrita vale para cada operação. "
                    + "Cada operação: {\"as\":\"perfil\",\"target\":\"esboco.Profiles\",\"member\":\"Add\",\"args\":[\"@topo\"]}. target, member, kind e args são os do se_call; sem member, só lê o caminho, como o se_get. "
                    + "'as' dá nome ao resultado: depois, perfil.Holes2d no alvo e \"@perfil\" nos argumentos, onde valeria \"@h5\". O nome só vale neste lote; a resposta diz o handle de cada um. "
                    + "PARA no primeiro erro, recusa ou feature com falha; o que já foi feito FICA (nada é desfeito) e a resposta diz onde parou. "
                    + "'conferencia' é uma só e mostra a soma das mudanças: para conferir um passo do meio, leia-o dentro do lote (ex.: {\"target\":\"furo.HoleData.HoleDiameter\"}). "
                    + "Objeto devolvido por operação sem 'as' não aparece na resposta.",
                InputSchema = Schema.Object("ops!", Operations()),
                StepHandler = Run
            };
        }

        private static Dictionary<string, object> Operations()
        {
            var item = Schema.Object("as", Schema.Str("Nome do resultado, para as operações seguintes"),
                                     "target!", Schema.Str("Caminho a partir de app | doc | sel | hN | nome de um resultado anterior"),
                                     "member", Schema.Str("Método ou propriedade. Sem ele, só lê o caminho"),
                                     "kind", Schema.Enum("method (padrão) | get | put", "method", "get", "put"),
                                     "args", Schema.Arr("Como no se_call"));
            return new Dictionary<string, object> { { "type", "array" }, { "description", "Operações, em ordem" }, { "minItems", 1 }, { "maxItems", MaxOps }, { "items", item } };
        }

        private static object Run(Dictionary<string, object> a, Action<string> progress, Func<bool> giveUp)
        {
            var problems = new List<string>();
            var ops = Read(Json.Arr(a, "ops"), problems);
            if (problems.Count > 0) throw new SeToolException("Lote recusado, nada foi executado. " + string.Join(" | ", problems));

            // O que com certeza altera é perguntado antes: sem escrita, melhor não começar do que parar no meio.
            var writer = ops.FirstOrDefault(o => !o.ReadsPath && ExploreTools.WriteReason(o.Kind, o.Member) != null);
            var refusal = writer == null ? null : WriteGate.Refusal(ExploreTools.WriteReason(writer.Kind, writer.Member));
            if (refusal != null) throw new SeToolException("Lote recusado, nada foi executado. Operação " + writer.N + ": " + refusal);

            var objects = new Dictionary<string, object>();
            var values = new Dictionary<string, object>();
            var outs = new Dictionary<string, object>();
            int done = 0;
            string stop = null;
            var clock = Stopwatch.StartNew();
            var photo = WriteGate.Accepted;
            Handles.Names = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            ArgBuilder.Strict = true;
            try
            {
                foreach (var op in ops)
                {
                    if (giveUp != null && giveUp()) { stop = "O pedido foi cancelado antes desta operação."; break; }
                    if (done > 0 && clock.Elapsed >= MaxTime)
                    {
                        stop = "O lote passou de " + (int)MaxTime.TotalSeconds + " s antes desta operação. Mande o resto em outro lote, com os handles de 'objetos'.";
                        break;
                    }
                    if (progress != null) progress("operação " + op.N + " de " + ops.Count + ": " + op.Label);
                    bool wrote = false;
                    WriteGate.Accepted = () => { wrote = true; if (photo != null) photo(); };
                    try { stop = Execute(op, objects, values, outs, () => wrote); }
                    catch (Exception ex) { stop = ComErrors.Describe(ex); }
                    if (stop != null) break;
                    done++;
                }
            }
            finally { Handles.Names = null; ArgBuilder.Strict = false; WriteGate.Accepted = photo; }

            var r = new Dictionary<string, object> { { "feitas", done + " de " + ops.Count } };
            if (stop != null)
            {
                var at = ops[done];
                r["parou"] = new Dictionary<string, object> { { "op", at.N }, { "chamada", at.Label }, { "erro", stop } };
                if (done > 0) r["atencao"] = "As operações anteriores já foram feitas e não foram desfeitas: não repita o lote inteiro.";
                if (done + 1 < ops.Count) r["naoExecutadas"] = done + 2 == ops.Count ? ops.Count.ToString(CultureInfo.InvariantCulture) : (done + 2) + " a " + ops.Count;
            }
            if (objects.Count > 0) r["objetos"] = objects;
            if (values.Count > 0) r["valores"] = values;
            if (outs.Count > 0) r["outArgs"] = outs;
            return new ToolResult { Data = r, IsError = stop != null };
        }

        /// <summary>Uma operação. Devolve o motivo para parar, ou null.</summary>
        private static string Execute(Op op, Dictionary<string, object> objects, Dictionary<string, object> values, Dictionary<string, object> outs, Func<bool> wrote)
        {
            object v;
            if (op.ReadsPath) v = PathResolver.Resolve(op.Target, null);
            else
            {
                var o = ExploreTools.Invoke(op.Target, op.Member, op.Kind, op.Args);
                v = o.Returned;
                var back = o.Outs();
                if (back.Count > 0) outs[op.Key] = back;
            }
            if (v is DBNull) v = null;
            if (op.As != null) Handles.Names[op.As] = v;

            if (!IsObject(v))
            {
                // Método sem retorno não tem o que dizer; leitura nula tem.
                if (v != null || (op.As != null && !outs.ContainsKey(op.Key)) || op.ReadsPath || op.Kind == "get") values[op.Key] = Values.ToJson(v);
                return null;
            }
            var st = Se.Status(v);
            bool failed = st == Se.IgFeatureFailed && wrote();
            if (op.As != null || op.ReadsPath || failed)
                objects[op.Key] = Handles.Register(v) + " " + (TypeInfoReader.TypeName(v) ?? v.GetType().Name) + (st == null ? "" : " " + Se.StatusName(st));
            return failed
                ? "A feature foi criada com FALHA e continua na árvore (o Solid Edge não desfaz). Delete-a (target \"" + Handles.Register(v) + "\", member \"Delete\") antes de tentar de novo."
                : null;
        }

        private static bool IsObject(object v) { return v != null && !(v is string || v is ValueType || v is Array); }

        // ------------------------------------------------------------------ conferido antes de executar

        private static List<Op> Read(object[] raw, List<string> problems)
        {
            var ops = new List<Op>();
            if (raw == null || raw.Length == 0) { problems.Add("Informe 'ops', a lista de operações."); return ops; }
            if (raw.Length > MaxOps) { problems.Add("São " + raw.Length + " operações e o limite é " + MaxOps + ": divida em lotes."); return ops; }

            var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < raw.Length; i++)
            {
                Action<string> bad = text => problems.Add("Operação " + (i + 1) + ": " + text);
                var d = raw[i] as Dictionary<string, object>;
                if (d == null) { bad("tem de ser um objeto com 'target'."); continue; }
                foreach (var k in d.Keys.Where(k => !Keys.Contains(k))) bad("campo desconhecido '" + k + "' (valem " + string.Join(", ", Keys) + ").");

                var op = new Op { N = i + 1, As = Json.Str(d, "as"), Target = Json.Str(d, "target"), Member = Json.Str(d, "member"), Kind = ExploreTools.KindOf(d), Args = Json.Arr(d, "args") };
                ops.Add(op);
                if (string.IsNullOrWhiteSpace(op.Target)) bad("falta 'target'."); else CheckPath(op.Target, known, bad);
                if (string.IsNullOrWhiteSpace(op.Member))
                {
                    op.Member = null;
                    if (d.ContainsKey("args") || d.ContainsKey("kind") || d.ContainsKey("member")) bad("'args' e 'kind' pedem 'member'.");
                }
                else if (!ExploreTools.IsKind(op.Kind)) bad("kind deve ser method, get ou put.");
                CheckArgs(op.Args, known, bad);

                // Só depois de olhar o resto: a operação não pode usar o próprio resultado.
                if (op.As == null) continue;
                if (!NameShape.IsMatch(op.As)) bad("o nome '" + op.As + "' só pode ter letras, números e _, sem começar por número.");
                else if (Roots.Contains(op.As.ToLowerInvariant()) || Handles.IsHandle(op.As.ToLowerInvariant())) bad("o nome '" + op.As + "' é reservado.");
                else if (!known.Add(op.As)) bad("o nome '" + op.As + "' já foi usado.");
            }
            return ops;
        }

        private static void CheckPath(string path, HashSet<string> known, Action<string> bad)
        {
            var root = path.Trim().Split('.', '(')[0].Trim();
            if (!Roots.Contains(root.ToLowerInvariant())) CheckRef(root.TrimStart('@'), known, bad, "o caminho '" + path + "' tem de começar por app, doc, sel, um handle ou o nome de um resultado anterior.");
            foreach (Match m in Ref.Matches(Quoted.Replace(path, ""))) if (m.Index > 0) CheckRef(m.Groups[1].Value, known, bad, null);
        }

        private static void CheckArgs(object v, HashSet<string> known, Action<string> bad)
        {
            var s = v as string;
            if (s != null) { if (s.StartsWith("@")) CheckRef(s.Substring(1), known, bad, "\"" + s + "\" não é handle nem resultado anterior. Se for texto mesmo, use {\"$string\":\"" + s + "\"}."); return; }
            var d = v as Dictionary<string, object>;
            if (d != null)
            {
                foreach (var kv in d)
                {
                    if (kv.Key == "$string") continue;
                    var text = kv.Value as string;
                    if (kv.Key == "$path" && text != null) CheckPath(text, known, bad);
                    else if (kv.Key == "$handle" && text != null) CheckRef(text.TrimStart('@'), known, bad, null);
                    else CheckArgs(kv.Value, known, bad);
                }
                return;
            }
            var list = v as IEnumerable;
            if (list != null) foreach (var x in list) CheckArgs(x, known, bad);
        }

        private static void CheckRef(string name, HashSet<string> known, Action<string> bad, string otherwise)
        {
            if (known.Contains(name)) return;
            if (Handles.IsHandle(name)) { if (!Handles.Exists(name)) bad("o handle '" + name + "' não existe."); return; }
            bad(otherwise ?? "'" + name + "' não é handle nem resultado de uma operação anterior.");
        }
    }
}
