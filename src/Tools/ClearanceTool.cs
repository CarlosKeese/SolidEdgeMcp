using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Reflection;
using SolidEdgeMcp.Com;

namespace SolidEdgeMcp.Tools
{
    /// <summary>
    /// se_clearance (docs/PLANO_FOLGA.md): peças que invadem, encostam ou quase encostam na montagem ativa. Só lê, mas o Solid Edge marca a montagem como
    /// alterada no CheckInterference e na Reference da peça interna, e recusa Dirty = false (medido): a resposta avisa.
    /// MinimumDistance sozinho dá 0 tanto no encosto quanto na invasão, e dá folga para a peça enterrada na outra; CheckInterference sozinho
    /// não mede folga. Por isso os dois, e só nos pares cujas caixas estão perto.
    /// </summary>
    internal static class ClearanceTool
    {
        public static IEnumerable<ToolDef> Defs()
        {
            yield return new ToolDef
            {
                Name = "se_clearance",
                Title = "Folga e interferência na montagem",
                Description = "Mede a montagem ativa, entrando nas submontagens, e lista os pares de peças que INVADEM uma à outra e os que QUASE ENCOSTAM (folga menor que limit_mm, com o valor e os dois pontos em mm); "
                    + "os que encostam saem só como contagem. Invasão de até 0,001 mm conta como encosto (limite do Solid Edge). Parafuso no furo roscado aparece à parte, em 'possivelRosca': é só uma suposição pelo diâmetro, não prova que ele está no furo certo. "
                    + "Leia 'naoMedido': o que está lá não foi verificado. Montagem grande: use occurrences, ou aumente max_seconds. Não altera nada, mas o Solid Edge pode marcar a montagem como alterada: se vier 'aviso', diga ao usuário.",
                InputSchema = Schema.Object("limit_mm", Schema.Num("Folga abaixo disto é listada (padrão 0,5)"),
                                            "occurrences", Schema.Arr("Só os pares que envolvem estas ocorrências: nome (\"201.par:1\"), caminho (\"100.asm:1/201.par:1\"), handle ou índice de primeiro nível. Submontagem vale por todas as peças dela"),
                                            "touching", Schema.Bool("Listar também os pares que encostam (padrão false)"),
                                            "max", Schema.Int("Máximo de linhas em cada lista (padrão 40)"),
                                            "max_seconds", Schema.Int("Tempo máximo medindo (padrão 40, até 300; um molde de 170 peças leva cerca de 70)")),
                StepHandler = Run
            };
        }

        private static object Run(Dictionary<string, object> a, Action<string> progress, Func<bool> giveUp)
        {
            var limit = Json.Num(a, "limit_mm") ?? 0.5;
            if (!(limit > 0 && limit <= 100)) throw new SeToolException("limit_mm deve ser maior que 0 e no máximo 100.");
            int seconds = Json.Int(a, "max_seconds", 40), max = Json.Int(a, "max", 40);
            if (seconds < 1 || seconds > 300) throw new SeToolException("max_seconds deve estar entre 1 e 300.");
            if (max < 1) throw new SeToolException("max deve ser pelo menos 1.");
            var doc = AssemblyTools.ActiveAssembly();
            var before = Dirty(doc);
            var watch = Stopwatch.StartNew();

            var leaves = new List<Leaf>();
            var occs = Se.Get(doc, "Occurrences");
            foreach (var o in Se.Items(occs)) Read(o, false, "", leaves);
            var chosen = Choose(doc, leaves, Json.Arr(a, "occurrences"));

            var scan = new ClearanceScan
            {
                LimitMm = limit,
                Distance = (x, y) => Distance(doc, x, y),
                Interferes = (x, y) => Interferes(doc, x, y),
                Thread = new ThreadGuess().Of,
                Stop = () => watch.Elapsed.TotalSeconds >= seconds ? "acabou o tempo de " + seconds + " s" : giveUp != null && giveUp() ? "pedido cancelado" : null,
                Progress = progress
            };
            Stopwatch far = new Stopwatch(), hit = new Stopwatch(); int fars = 0, hits = 0;
            var distance = scan.Distance; scan.Distance = (x, y) => { far.Start(); fars++; try { return distance(x, y); } finally { far.Stop(); } };
            var interferes = scan.Interferes; scan.Interferes = (x, y) => { hit.Start(); hits++; try { return interferes(x, y); } finally { hit.Stop(); } };
            var reading = watch.ElapsedMilliseconds;
            scan.Run(leaves, chosen);
            Log.Info("se_clearance: leitura " + reading + " ms; " + fars + " distâncias em " + far.ElapsedMilliseconds + " ms; " + hits + " interferências em " + hit.ElapsedMilliseconds + " ms");
            var r = scan.Report(max, Json.Bool(a, "touching", false));
            var mark = MarkNote(before, Dirty(doc));
            if (mark != null) r["aviso"] = mark;
            r["segundos"] = Math.Round(watch.Elapsed.TotalSeconds, 1);
            return r;
        }

        private static bool? Dirty(object doc) { return Se.TryGet(doc, "Dirty") as bool?; }

        /// <summary>Só quando foi a medida que marcou. Não lido também avisa: não saber não é "não marcou".</summary>
        internal static string MarkNote(bool? before, bool? after)
        {
            if (before == true || after == false) return null;
            if (before == false && after == true)
                return "A medida marcou a montagem como alterada, sem mudar peça nem posição: o Solid Edge vai perguntar se quer salvar ao fechar. Se não havia outra alteração, pode responder não.";
            return "Não deu para ler se a medida marcou a montagem como alterada: o Solid Edge pode perguntar se quer salvar ao fechar.";
        }

        // ------------------------------------------------------------------ leitura

        private static void Read(object o, bool inside, string parent, List<Leaf> list)
        {
            var path = parent + (Se.SafeStr(Se.TryGet(o, "Name")) ?? "(sem nome)");
            if (Convert.ToBoolean(Se.Get(o, "Subassembly"), CultureInfo.InvariantCulture))
            {
                foreach (var s in Se.Items(Se.Get(o, "SubOccurrences"))) Read(s, true, path + "/", list);
                return;
            }
            var leaf = new Leaf { Path = path, Inside = inside, Source = o };
            list.Add(leaf);
            try
            {
                var args = new object[] { new double[3], new double[3] };
                Se.Invoke(o, "GetRangeBox", BindingFlags.InvokeMethod, args, new[] { true, true });
                double[] lo = Se.ToDoubles(args[0]), hi = Se.ToDoubles(args[1]);
                if (lo != null && hi != null && lo.Length == 3 && hi.Length == 3) leaf.Box = lo.Concat(hi).Select(v => v * Se.M).ToArray();
                var active = Se.TryGet(inside ? Se.Get(o, "ThisAsOccurrence") : o, "Activate");
                leaf.Inactive = active is bool && !(bool)active;
            }
            catch (Exception ex) { if (ComErrors.IsDisconnect(ex)) throw; }
        }

        private static HashSet<Leaf> Choose(object doc, List<Leaf> leaves, object[] specs)
        {
            if (specs == null || specs.Length == 0) return null;
            var set = new HashSet<Leaf>();
            foreach (var spec in specs)
            {
                var s = (Convert.ToString(spec, CultureInfo.InvariantCulture) ?? "").Trim();
                int index;
                if (s.Length > 0 && (Handles.IsHandle(s) || int.TryParse(s, out index))) s = Se.SafeStr(Se.TryGet(AssemblyTools.ResolveOcc(doc, s), "Name")) ?? "";
                var found = leaves.Where(l => l.Matches(s)).ToList();
                if (found.Count == 0) throw new SeToolException("Ocorrência '" + spec + "' não encontrada na montagem. Os nomes têm a forma \"201.par:1\" ou \"100.asm:1/201.par:1\".");
                set.UnionWith(found);
            }
            return set;
        }

        /// <summary>Distância e os dois pontos, em mm.</summary>
        private static double[] Distance(object doc, Leaf x, Leaf y)
        {
            var args = new object[] { x.Com, y.Com, 0.0, new double[3], new double[3] };
            Se.Invoke(doc, "MinimumDistance", BindingFlags.InvokeMethod, args, new[] { false, false, true, true, true });
            return new[] { Convert.ToDouble(args[2], CultureInfo.InvariantCulture) }.Concat(Se.ToDoubles(args[3])).Concat(Se.ToDoubles(args[4])).Select(v => v * Se.M).ToArray();
        }

        /// <summary>InterferenceStatusConstants: 1 não, 2 confirmada, 3 provável, 4 as duas, 5 análise incompleta.</summary>
        private static int Interferes(object doc, Leaf x, Leaf y)
        {
            var args = new object[] { 1, One(x), 0, 1, 1, One(y), false }; // 1 = conjunto 1 contra conjunto 2; false = não cria a peça da interferência
            Se.Invoke(doc, "CheckInterference", BindingFlags.InvokeMethod, args, new[] { false, true, true, false, false, true, false });
            return Convert.ToInt32(args[2], CultureInfo.InvariantCulture);
        }

        /// <summary>A Reference num array de Occurrence é recusada (E_INVALIDARG): cada uma no seu tipo.</summary>
        private static object One(Leaf l)
        {
            return WriteTools.MakeTypedArray(l.Inside ? "SolidEdgeFramework.Reference" : "SolidEdgeAssembly.Occurrence", l.Com, new List<string>());
        }
    }

    /// <summary>Uma peça da montagem, em qualquer nível.</summary>
    internal sealed class Leaf
    {
        public string Path;
        /// <summary>A própria ocorrência ou subocorrência.</summary>
        public object Source;
        private object _com;
        /// <summary>
        /// O que as medidas recebem. Peça interna: só a Reference guarda a posição na montagem de cima; ThisAsOccurrence responde na da submontagem (medido).
        /// Pedida só na hora de medir, porque marca a montagem como alterada.
        /// </summary>
        public object Com { get { return _com ?? (_com = Inside ? Se.Get(Source, "Reference") : Source); } }
        public bool Inside, Inactive;
        /// <summary>Mínimo e máximo na montagem ativa, em mm; null = não lida.</summary>
        public double[] Box;

        public bool Matches(string spec)
        {
            return spec.Length > 0 && ("/" + Path + "/").IndexOf("/" + spec.Trim('/') + "/", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>"100.asm:1/201.par:2" → "201.par": o que se repete num molde é o arquivo.</summary>
        public string File
        {
            get { var n = Path.Substring(Path.LastIndexOf('/') + 1); int i = n.LastIndexOf(':'); return i > 0 ? n.Substring(0, i) : n; }
        }
    }

    /// <summary>
    /// Parafuso em furo roscado: o corpo do parafuso vem no diâmetro nominal e o furo no de broca, então invade sempre. As opções de ignorar rosca do
    /// CheckInterference2 não mudaram nada nos parafusos reais (medido), por isso o palpite: uma peça tem furo roscado de diâmetro D; a outra é fina, não tem furo
    /// registrado e tem cilindro de diâmetro D. Na dúvida, null: o par fica entre as invasões.
    /// </summary>
    internal sealed class ThreadGuess
    {
        private sealed class Info { public int Holes; public List<KeyValuePair<double, string>> Tapped = new List<KeyValuePair<double, string>>(); public HashSet<double> Cylinders; }
        private const int TappedHole = 37, Cylinders = 10;             // igTappedHole; igQueryCylinder
        private readonly Dictionary<string, Info> _files = new Dictionary<string, Info>(StringComparer.OrdinalIgnoreCase);

        public string Of(Leaf a, Leaf b) { return Screw(a, b) ?? Screw(b, a); }

        private string Screw(Leaf plate, Leaf screw)
        {
            try
            {
                object plateDoc = Document(plate), screwDoc = Document(screw);
                Info p = Holes(plateDoc), s = Holes(screwDoc);
                if (s.Holes > 0) return null;
                double thin = Enumerable.Range(0, 3).Min(k => screw.Box[k + 3] - screw.Box[k]);
                // Da menor para a maior: a cabeça de um M6 tem Ø12 e passaria por M12. A cabeça de um parafuso tem até 2 vezes o diâmetro dele.
                foreach (var t in p.Tapped.Where(t => thin <= 2.2 * t.Key).OrderBy(t => t.Key))
                {
                    if (s.Cylinders == null) s.Cylinders = Diameters(screwDoc);
                    if (s.Cylinders.Any(d => Math.Abs(d - t.Key) < 0.01)) return t.Value;
                }
                return null;
            }
            catch (Exception ex) { if (ComErrors.IsDisconnect(ex)) throw; return null; }
        }

        private static object Document(Leaf l) { return Se.Get(l.Source, l.Inside ? "SubOccurrenceDocument" : "OccurrenceDocument"); }

        private Info Holes(object doc)
        {
            var file = Se.SafeStr(Se.Get(doc, "FullName")) ?? "";
            Info i;
            if (_files.TryGetValue(file, out i)) return i;
            i = new Info();
            foreach (var h in Se.Items(Se.Get(doc, "HoleDataCollection")))
            {
                i.Holes++;
                if (Se.ToInt(Se.TryGet(h, "TreatmentType"), 0) != TappedHole) continue;
                var d = Se.TryGet(h, "ThreadNominalDiameter");
                if (d is double && (double)d > 0) i.Tapped.Add(new KeyValuePair<double, string>((double)d * Se.M, Se.SafeStr(Se.TryGet(h, "ThreadDescription")) ?? "rosca"));
            }
            return _files[file] = i;
        }

        private static HashSet<double> Diameters(object doc)
        {
            var r = new HashSet<double>();
            foreach (var m in Se.Items(Se.Get(doc, "Models")))
                foreach (var f in Se.Items(Se.Member(Se.Get(m, "Body"), "Faces", Cylinders)))
                    r.Add(2 * Convert.ToDouble(Se.Get(Se.Get(f, "Geometry"), "Radius"), CultureInfo.InvariantCulture) * Se.M);
            return r;
        }
    }

    /// <summary>Escolha dos pares e classificação, sem COM.</summary>
    internal sealed class ClearanceScan
    {
        /// <summary>Invasão de 0,001 mm não é acusada pelo Solid Edge, a de 0,002 é (medido em 226.00.11.04). Folga até aqui também é encosto.</summary>
        internal const double TouchMm = 0.001;
        /// <summary>Folga projetada igual ao limite vem com ruído de cálculo e não é menor que ele.</summary>
        private const double Same = 1e-6;

        public double LimitMm;
        public Func<Leaf, Leaf, double[]> Distance;
        public Func<Leaf, Leaf, int> Interferes;
        /// <summary>A rosca que explica a invasão ("M6"), ou null.</summary>
        public Func<Leaf, Leaf, string> Thread;
        /// <summary>Motivo para parar, ou null.</summary>
        public Func<string> Stop;
        public Action<string> Progress;

        private sealed class Hit { public Leaf A, B; public double[] D; public bool Probable; public string Thread; }

        private readonly List<Hit> _invades = new List<Hit>(), _near = new List<Hit>(), _touch = new List<Hit>(), _threads = new List<Hit>();
        private readonly Dictionary<string, List<string>> _unknown = new Dictionary<string, List<string>>();
        private int _parts, _pairs, _measured;
        private string _stopped;

        public void Run(List<Leaf> leaves, ICollection<Leaf> chosen)
        {
            _parts = leaves.Count;
            foreach (var l in leaves.Where(l => l.Box == null)) Unknown("peça sem caixa legível: nenhum par dela foi medido", l.Path);
            var pairs = Pairs(leaves.Where(l => l.Box != null).ToList(), chosen, LimitMm);
            _pairs = pairs.Count;
            foreach (var p in pairs)
            {
                _stopped = Stop == null ? null : Stop();
                if (_stopped != null) break;
                Measure(p.Key, p.Value);
                _measured++;
                if (Progress != null && _measured % 25 == 0) Progress(_measured + " de " + _pairs + " pares medidos");
            }
        }

        internal static List<KeyValuePair<Leaf, Leaf>> Pairs(List<Leaf> l, ICollection<Leaf> chosen, double limit)
        {
            var r = new List<KeyValuePair<Leaf, Leaf>>();
            for (int i = 0; i < l.Count; i++)
                for (int j = i + 1; j < l.Count; j++)
                    if ((chosen == null || chosen.Contains(l[i]) || chosen.Contains(l[j])) && Gap(l[i].Box, l[j].Box) < limit) r.Add(new KeyValuePair<Leaf, Leaf>(l[i], l[j]));
            return r;
        }

        /// <summary>Distância entre as caixas: a das peças nunca é menor.</summary>
        internal static double Gap(double[] a, double[] b)
        {
            double sum = 0;
            for (int k = 0; k < 3; k++) { var d = Math.Max(0, Math.Max(a[k] - b[k + 3], b[k] - a[k + 3])); sum += d * d; }
            return Math.Sqrt(sum);
        }

        /// <summary>Uma caixa cabe na outra: só aí uma peça pode estar enterrada na outra, com distância maior que 0.</summary>
        internal static bool Contained(double[] a, double[] b)
        {
            return Enumerable.Range(0, 3).All(k => a[k] >= b[k] - TouchMm && a[k + 3] <= b[k + 3] + TouchMm)
                || Enumerable.Range(0, 3).All(k => b[k] >= a[k] - TouchMm && b[k + 3] <= a[k + 3] + TouchMm);
        }

        private void Measure(Leaf a, Leaf b)
        {
            var pair = a.Path + " × " + b.Path;
            double[] d = null;
            if (!a.Inactive && !b.Inactive) d = Try(() => Distance(a, b));
            if (d != null && d[0] > TouchMm && !Contained(a.Box, b.Box)) { if (d[0] < LimitMm - Same) Add(_near, a, b, d); return; }

            int s = Try(() => (object)Interferes(a, b)) as int? ?? 0;
            if (s >= 2 && s <= 4)
            {
                var thread = Thread == null ? null : Thread(a, b);
                (thread == null ? _invades : _threads).Add(new Hit { A = a, B = b, D = d, Probable = s == 3, Thread = thread });
            }
            else if (s != 1) Unknown(d != null && d[0] <= TouchMm ? "encosta ou invade: o Solid Edge não verificou a interferência (peça fora da verificação?)" : "interferência não verificada pelo Solid Edge", pair);
            else if (d == null) Unknown(a.Inactive || b.Inactive ? "sem invasão, mas a folga não foi medida: há peça inativa (ative as peças na montagem)" : "sem invasão, mas o Solid Edge não mediu a folga", pair);
            else if (d[0] <= TouchMm) Add(_touch, a, b, d);
            else if (d[0] < LimitMm - Same) Add(_near, a, b, d);
        }

        /// <summary>Um par que falha não derruba os outros; perder o Solid Edge, sim.</summary>
        private static T Try<T>(Func<T> read) where T : class
        {
            try { return read(); }
            catch (Exception ex) { if (ComErrors.IsDisconnect(ex)) throw; return null; }
        }

        private static void Add(List<Hit> list, Leaf a, Leaf b, double[] d) { list.Add(new Hit { A = a, B = b, D = d }); }

        private void Unknown(string why, string who)
        {
            List<string> l;
            if (!_unknown.TryGetValue(why, out l)) _unknown[why] = l = new List<string>();
            l.Add(who);
        }

        // ------------------------------------------------------------------ resposta

        public Dictionary<string, object> Report(int max, bool touching)
        {
            var r = new Dictionary<string, object>
            {
                { "resumo", _invades.Count + " invadem, " + _threads.Count + " invadem e podem ser só rosca, " + _near.Count + " quase encostam (menos de " + Num(LimitMm) + " mm), " + _touch.Count + " encostam; "
                    + _parts + " peças, " + _measured + " de " + _pairs + " pares próximos medidos" },
                { "invade", Lines(_invades, max, false) },
                { "quaseEncosta", Lines(_near.OrderBy(h => h.D[0]).ToList(), max, true) }
            };
            if (_threads.Count > 0)
                r["possivelRosca"] = _threads.GroupBy(h => Files(h) + " (" + h.Thread + ")").Select(g => (object)(g.Key + ": " + g.Count() + (g.Count() == 1 ? " par" : " pares"))).ToList();
            if (touching) r["encosta"] = Lines(_touch, max, false);
            var unknown = _unknown.Select(u => (object)(u.Key + ": " + u.Value.Count + " (" + string.Join("; ", u.Value.Take(3)) + (u.Value.Count > 3 ? "; …" : "") + ")")).ToList();
            if (_stopped != null) unknown.Insert(0, _stopped + ": faltaram " + (_pairs - _measured) + " de " + _pairs + " pares. Escolha peças em occurrences ou aumente max_seconds.");
            if (unknown.Count > 0) r["naoMedido"] = unknown;
            return r;
        }

        /// <summary>Uma linha por dupla de arquivos: os mesmos parafusos na mesma placa são um assunto só.</summary>
        private static List<object> Lines(List<Hit> hits, int max, bool gap)
        {
            var groups = hits.GroupBy(Files).ToList();
            var list = groups.Take(max).Select(g =>
            {
                var h = g.First();
                var e = new Dictionary<string, object> { { "pecas", new List<object> { h.A.Path, h.B.Path } } };
                if (gap)
                {
                    e["folga_mm"] = Math.Round(h.D[0], 4);
                    e["pontos_mm"] = new List<object> { Point(h.D, 1), Point(h.D, 4) };
                }
                if (h.Probable) e["provavel"] = true;
                if (g.Count() > 1) e["paresIguais"] = g.Count() + " pares dos mesmos arquivos" + (gap ? "; este é o de menor folga" : "");
                return (object)e;
            }).ToList();
            if (groups.Count > max) list.Add("e mais " + (groups.Count - max) + " duplas de arquivos: aumente max");
            return list;
        }

        private static string Files(Hit h) { return string.CompareOrdinal(h.A.File, h.B.File) <= 0 ? h.A.File + " × " + h.B.File : h.B.File + " × " + h.A.File; }

        private static List<object> Point(double[] d, int at) { return d.Skip(at).Take(3).Select(v => (object)Math.Round(v, 3)).ToList(); }

        private static string Num(double v) { return v.ToString("0.####", CultureInfo.InvariantCulture).Replace('.', ','); }
    }
}
