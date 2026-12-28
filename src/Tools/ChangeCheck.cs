using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;
using SolidEdgeMcp.Com;

namespace SolidEdgeMcp.Tools
{
    /// <summary>
    /// Conferência automática da escrita (docs/PLANO_CONFERENCIA.md): uma foto do documento ativo antes, outra depois,
    /// e uma linha com o que mudou de fato. O Solid Edge não lança erro quando uma feature falha.
    /// Só lê, nunca lança exceção e nunca muda o resultado da ferramenta. O que não foi lido sai como "não medido".
    /// </summary>
    internal sealed class ChangeCheck
    {
        /// <summary>Aplicação já conectada. A foto nunca reconecta: com o SE caído, mediria outra instância.</summary>
        internal static Func<object> App = ConnectedApp;
        /// <summary>Aplicação do Solid Edge de um PID: a ponte do AutoEDM pode estar em outro que não o conectado. null = não alcançou.</summary>
        internal static Func<int, object> AppOf = HostApp;
        /// <summary>Duas fotos seguidas mais lentas que isto: as próximas daquele documento são resumidas. Uma só pode ser a janela abrindo.</summary>
        internal static int SlowMs = 1000;
        /// <summary>Com um diálogo aberto no SE, cada leitura esperaria o filtro inteiro (60 s).</summary>
        private const int BusyMs = 5000;
        /// <summary>Quanto a foto de depois espera pelo documento ativo. Medido (SE 226.00.11.04): volta entre 0,8 e 1,3 s depois de criar um eletrodo pequeno.</summary>
        internal static int DocumentWaitMs = 5000;
        private const int DocumentPollMs = 100;
        /// <summary>A área se lê face a face. Uma malha importada como construção pode ter milhares.</summary>
        internal const int AreaFacesMax = 300;
        private static readonly Dictionary<string, int> Slow = new Dictionary<string, int>();

        /// <summary>Peças de montagem que o pedido pode mover, dito pela ferramenta antes de alterar; null = não se sabe.</summary>
        internal static ICollection<string> Movers;

        private readonly Func<object> _app;
        private Snapshot _before;

        public ChangeCheck() { Movers = null; _app = () => App(); }

        /// <summary>Confere o Solid Edge do PID dado. As duas fotos usam a mesma aplicação, achada na primeira.</summary>
        public ChangeCheck(int sePid)
        {
            Movers = null;
            object host = null;
            _app = () => host ?? (host = AppOf(sePid));
        }

        internal static object ConnectedApp() { return Se.Current; }

        /// <summary>Não mexe na conexão das nativas: só a aproveita quando é a do mesmo processo.</summary>
        internal static object HostApp(int sePid)
        {
            if (sePid == 0) return null;
            try { if (Se.Current != null && Se.PidOf(Se.Current) == sePid) return Se.Current; }
            catch (Exception ex) { Log.Warn("conferência: conexão atual sem resposta (" + ex.Message + ")"); }
            return SeInstances.Find(sePid);
        }

        internal static void ForgetSlow() { Slow.Clear(); }

        /// <summary>Foto de antes. Só a primeira vale.</summary>
        public void Before() { if (_before == null) _before = Take(0); }

        /// <summary>Foto de depois, comparada com a de antes. null = a ferramenta não chegou a pedir escrita.</summary>
        public CheckResult After(bool undoing)
        {
            if (_before == null) return null;
            var after = Take(DocumentWaitMs);
            Log.Info("conferência: fotos em " + _before.Ms + " e " + after.Ms + " ms" + (after.WaitedMs > 0 ? ", mais " + after.WaitedMs + " ms à espera do documento ativo" : ""));
            try { return Compare(_before, after, undoing, Movers); }
            catch (Exception ex) { Log.Error("conferência: " + ex); return new CheckResult { Line = "não medido: " + ex.Message }; }
        }

        // ------------------------------------------------------------------ foto

        private Snapshot Take(int documentWaitMs)
        {
            var s = new Snapshot();
            var sw = Stopwatch.StartNew();
            int timeout = OleMessageFilter.TimeoutMs;
            try
            {
                OleMessageFilter.TimeoutMs = Math.Min(timeout, BusyMs);
                Se.KeepHandles = true;
                Read(_app(), s, documentWaitMs);
            }
            catch (Exception ex) { s.Reason = Why(ex); }
            finally { Se.KeepHandles = false; OleMessageFilter.TimeoutMs = timeout; }
            s.Ms = sw.ElapsedMilliseconds - s.WaitedMs; // a espera não faz a peça ser lenta de medir
            if (s.Key != null && !s.Light) Slow[s.Key] = s.Ms > SlowMs ? SlowPhotos(s.Key) + 1 : 0;
            return s;
        }

        private static int SlowPhotos(string key) { int n; return Slow.TryGetValue(key, out n) ? n : 0; }

        private static void Read(object app, Snapshot s, int documentWaitMs)
        {
            if (app == null) { s.Reason = "sem conexão com o Solid Edge"; return; }
            if (Count(Se.Get(app, "Documents")) == 0) { s.NoDocument = true; s.Reason = "nenhum documento aberto"; return; }
            var doc = ActiveDocument(app, s, documentWaitMs);
            if (doc == null) { s.Reason = "o Solid Edge não informou o documento ativo"; return; }
            s.Name = Se.SafeStr(Se.Get(doc, "Name")) ?? "(sem nome)";
            s.Key = Se.SafeStr(Optional(() => Se.Get(doc, "FullName"))) ?? s.Name;
            int type = Se.ToInt(Se.Get(doc, "Type"), -1);
            s.Reason = Unsupported(type);
            if (s.Reason != null) return;

            s.Light = SlowPhotos(s.Key) >= 2;
            if (type == 3 || type == 10) { s.Assembly = AssemblyCheck.Read(doc, s.Light); return; }
            int features = 0;
            var bodies = new List<BodyShot>();
            var models = Se.Get(doc, "Models");
            for (int i = 1, n = Count(models); i <= n; i++)
            {
                var model = Se.Member(models, "Item", i);
                features += Count(Se.Get(model, "Features"));
                var body = Se.Get(model, "Body");
                if (body != null) bodies.Add(ReadBody(body, s.Light));
            }
            s.Bodies = bodies;
            s.Features = features;
            s.Planes = CountPlanes(doc, "RefPlanes");
            var tree = Optional(() => Se.Get(doc, "DesignEdgebarFeatures"));
            if (s.Light) return;

            s.Constructions = ReadConstructions(Se.Get(doc, "Constructions"));
            if (tree != null) s.Tree = ReadTree(tree);
            var undo = Optional(() => Se.Call(doc, "UndoTransactionCount"));
            if (undo != null) s.Undo = Se.ToInt(undo, 0);
            s.Dirty = Convert.ToBoolean(Optional(() => Se.Get(doc, "Dirty")) ?? false, CultureInfo.InvariantCulture);
        }

        /// <summary>Logo depois de fechar um documento (é o que o AutoEDM faz ao criar um eletrodo), E_FAIL por um instante.</summary>
        private static object ActiveDocument(object app, Snapshot s, int waitMs)
        {
            var doc = Optional(() => Se.Get(app, "ActiveDocument"));
            if (doc != null || waitMs <= 0) return doc;
            var sw = Stopwatch.StartNew();
            try
            {
                while (doc == null && sw.ElapsedMilliseconds < waitMs)
                {
                    Thread.Sleep(DocumentPollMs);
                    doc = Optional(() => Se.Get(app, "ActiveDocument"));
                }
                return doc;
            }
            finally { s.WaitedMs = sw.ElapsedMilliseconds; }
        }

        private static BodyShot ReadBody(object body, bool light)
        {
            var b = new BodyShot { Faces = Count(Se.Member(body, "Faces", 1)) };
            if (light) return b;
            b.Solid = Convert.ToBoolean(Se.Get(body, "IsSolid"), CultureInfo.InvariantCulture);
            if (b.Solid) b.Volume = Convert.ToDouble(Se.Get(body, "Volume"), CultureInfo.InvariantCulture) * 1e9;
            string route;
            b.Box = Se.RangeMm(body, true, out route);
            return b;
        }

        /// <summary>Superfícies e corpos de construção (ConstructionModel). Um que não responde fica como não lido: não derruba a foto.</summary>
        private static List<BodyShot> ReadConstructions(object constructions)
        {
            var list = new List<BodyShot>();
            int left = AreaFacesMax;
            for (int i = 1, n = Count(constructions); i <= n; i++)
            {
                int at = i;
                // Medido na skill: depois de unidas ao sólido, elas continuam na coleção e Body dá E_FAIL.
                list.Add(Optional(() => ReadConstruction(Se.Get(Se.Member(constructions, "Item", at), "Body"), ref left)) as BodyShot
                    ?? new BodyShot { Unread = true });
            }
            return list;
        }

        private static BodyShot ReadConstruction(object body, ref int left)
        {
            if (body == null) return null;
            var faces = Se.Member(body, "Faces", 1);
            string route;
            var b = new BodyShot { Faces = Count(faces), Solid = Convert.ToBoolean(Se.Get(body, "IsSolid"), CultureInfo.InvariantCulture), Box = Se.RangeMm(body, true, out route) };
            if (b.Faces > left) return b;
            left -= b.Faces;
            double area = 0;
            for (int i = 1; i <= b.Faces; i++) area += Convert.ToDouble(Se.Get(Se.Member(faces, "Item", i), "Area"), CultureInfo.InvariantCulture);
            b.Area = area * 1e6;
            return b;
        }

        /// <summary>Só nome e situação: cada leitura a mais pesa em árvore grande. O nome que o usuário vê, só das que falharam.</summary>
        private static List<FeatureShot> ReadTree(object tree)
        {
            var list = new List<FeatureShot>();
            for (int i = 1, n = Count(tree); i <= n; i++)
            {
                int at = i;
                var f = Optional(() => Se.Member(tree, "Item", at));
                var status = f == null ? null : Optional(() => Se.Get(f, "Status"));
                var shot = new FeatureShot
                {
                    Name = (f == null ? null : Se.SafeStr(Optional(() => Se.Get(f, "Name")))) ?? "(sem nome)",
                    Status = status == null ? 0 : Convert.ToInt64(status, CultureInfo.InvariantCulture)
                };
                if (shot.Failed) shot.Shown = Se.SafeStr(Optional(() => Se.Get(f, "EdgebarName")));
                list.Add(shot);
            }
            return list;
        }

        /// <summary>Só a quantidade: o plano criado pela API pode não ter nome nem entrar na árvore. null = não lida.</summary>
        internal static int? CountPlanes(object doc, string collection)
        {
            return Optional(() => Count(Se.Get(doc, collection))) as int?;
        }

        private static string Unsupported(int type)
        {
            switch (type) // DocumentTypeConstants
            {
                case 1: case 4: case 8: case 9: case 3: case 10: return null; // peça, chapa e montagem
                case 2: return "desenho";
                case 6: case 7: return "soldagem";
                default: return "tipo de documento " + type;
            }
        }

        internal static int Count(object collection) { return Convert.ToInt32(Se.Get(collection, "Count"), CultureInfo.InvariantCulture); }

        /// <summary>Leitura dispensável: falhou, fica sem. Solid Edge ocupado ou caído interrompe a foto inteira.</summary>
        internal static object Optional(Func<object> read)
        {
            try { return read(); }
            catch (Exception ex)
            {
                var hr = ComErrors.HResult(ex);
                if (hr == 0x80010001 || hr == 0x8001010A || ComErrors.IsDisconnect(ex)) throw;
                return null;
            }
        }

        // ------------------------------------------------------------------ comparação (sem COM)

        /// <param name="undoing">A chamada foi o próprio Undo: o histórico diminui de propósito.</param>
        internal static CheckResult Compare(Snapshot a, Snapshot b, bool undoing, ICollection<string> movers)
        {
            var r = new CheckResult { NoDocument = a.NoDocument && b.NoDocument };
            if (b.NoDocument && a.Key != null) { r.Line = "nenhum documento aberto agora (antes: " + a.Name + ")"; return r; }
            if (b.Key == null) { r.Line = "não medido: " + b.Reason; return r; }
            if (a.NoDocument || (a.Key != null && a.Key != b.Key))
            {
                r.Line = "documento ativo agora é " + b.Name + ": " + (b.Reason != null ? "não medido: " + b.Reason : Describe(b));
                return r;
            }
            if (b.Reason != null) { r.Line = b.Name + ": não medido: " + b.Reason; return r; }
            if (a.Reason != null) { r.Line = b.Name + ": não medido antes (" + a.Reason + "); agora " + Describe(b); return r; }

            if (a.Assembly != null && b.Assembly != null) { AssemblyCheck.Compare(b.Name, a.Assembly, b.Assembly, movers, r); return r; }
            if (a.Light || b.Light) CompareLight(a, b, r);
            else CompareFull(a, b, r);

            int before = a.Bodies.Count, after = b.Bodies.Count;
            if (after == 0 && before > 0) r.Warnings.Add("O corpo sumiu.");
            else if (after < before) r.Warnings.Add("Corpos " + before + " → " + after + ": sumiu ou foi unido a outro.");
            else if (before > 0 && after > before) r.Warnings.Add("Surgiu um corpo separado (corpos " + before + " → " + after + "). Se era para unir, confira.");
            if (!undoing && b.Dirty && a.Undo > 0 && b.Undo == 0)
                r.Warnings.Add("O histórico de desfazer foi a zero (tinha " + Steps(a.Undo.Value) + ") com alterações não salvas: o Ctrl+Z do usuário não volta mais.");
            return r;
        }

        /// <summary>null = lidos e na mesma quantidade. Sem aviso: no ordenado, o plano feito pela API some sozinho na feature seguinte.</summary>
        /// <param name="newFeature">Medido (SE 226.00.11.04): uma extrusão síncrona soma 3 ou 4 planos internos, que nenhuma propriedade separa de um esquecido.</param>
        internal static string PlanesChange(int? a, int? b, bool newFeature)
        {
            if (!a.HasValue || !b.HasValue) return "planos não medidos";
            return a == b ? null : "planos de referência " + a + " → " + b + (newFeature && b > a ? " (a feature pode criar os dela)" : "");
        }

        private static void CompareLight(Snapshot a, Snapshot b, CheckResult r)
        {
            var parts = new List<string>();
            if (a.Bodies.Count != b.Bodies.Count) parts.Add("corpos " + a.Bodies.Count + " → " + b.Bodies.Count);
            if (a.Faces != b.Faces) parts.Add("faces " + a.Faces + " → " + b.Faces);
            if (a.Features != b.Features) parts.Add("features " + a.Features + " → " + b.Features);
            var planes = PlanesChange(a.Planes, b.Planes, b.Features > a.Features);
            if (planes != null) parts.Add(planes);
            r.Line = b.Name + ": conferência resumida (peça lenta de medir): "
                   + (parts.Count == 0 ? "mesma quantidade de corpos, faces, features e planos" : string.Join("; ", parts)) + "; volume, construções e falhas não medidos";
        }

        private static void CompareFull(Snapshot a, Snapshot b, CheckResult r)
        {
            double? va = a.Volume, vb = b.Volume;
            bool measured = va.HasValue && vb.HasValue && a.HasBoxes && b.HasBoxes;
            bool sameVolume = va.HasValue && vb.HasValue && SameVolume(va.Value, vb.Value);
            bool sameBox = a.HasBoxes && b.HasBoxes && SameBoxes(a, b);
            bool sameSolid = measured && sameVolume && sameBox && a.Faces == b.Faces && a.Bodies.Count == b.Bodies.Count;
            bool treeRead = a.Tree != null && b.Tree != null;
            bool sameTree = treeRead && a.Features == b.Features && SameTree(a.Tree, b.Tree);

            bool newSurfaces;
            var surfaces = Constructions(a.Constructions, b.Constructions, out newSurfaces);

            var planes = PlanesChange(a.Planes, b.Planes, b.Features > a.Features);

            if (sameSolid && sameTree && surfaces == null && planes == null)
                r.Line = b.Name + ": sem mudança no sólido" + (b.Constructions.Count > 0 ? ", nas construções" : "") + ", na quantidade de planos nem na árvore";
            else
            {
                var parts = new List<string>();
                if (!va.HasValue || !vb.HasValue) parts.Add("volume não medido");
                else if (sameVolume) parts.Add("volume igual");
                else parts.Add("volume " + Num(va.Value) + " → " + Num(vb.Value) + " mm³ (" + Delta(vb.Value - va.Value) + ")");
                parts.Add(a.Faces == b.Faces ? "faces iguais" : "faces " + a.Faces + " → " + b.Faces);
                parts.Add(!a.HasBoxes || !b.HasBoxes ? "caixa não medida" : sameBox ? "caixa igual" : BoxChange(a, b));
                parts.Add(a.Features == b.Features ? "features iguais" : "features " + a.Features + " → " + b.Features);
                if (a.Bodies.Count != b.Bodies.Count) parts.Add("corpos " + a.Bodies.Count + " → " + b.Bodies.Count);
                if (surfaces != null) parts.Add(surfaces);
                if (planes != null) parts.Add(planes);
                if (!treeRead) parts.Add("árvore não medida");
                else if (a.Tree.Count == b.Tree.Count) { if (!SameTree(a.Tree, b.Tree)) parts.Add("na árvore mudou nome, ordem ou situação de item"); }
                else if (b.Tree.Count - a.Tree.Count != b.Features - a.Features) parts.Add("itens na árvore " + a.Tree.Count + " → " + b.Tree.Count);
                r.Line = b.Name + ": " + string.Join("; ", parts);
            }

            if (treeRead) TreeWarnings(a, b, sameSolid && !newSurfaces, r);
            // Medido (SE 226.00.11.04): OffsetSurfaces.Add em peça síncrona devolve igFeatureOK e só deixa isto.
            if (b.Constructions.Count > a.Constructions.Count && b.Constructions.Count(x => x.Unread) > a.Constructions.Count(x => x.Unread))
                r.Warnings.Add("Entrou uma construção sem corpo que se leia: a superfície pode não ter sido criada, mesmo com status OK.");
            if (a.Bodies.Count == b.Bodies.Count && b.Bodies.Count(x => x.Solid) < a.Bodies.Count(x => x.Solid)) r.Warnings.Add("O corpo deixou de ser sólido.");
        }

        /// <summary>null = todas lidas e iguais. changed: mudou de fato, e não só "não deu para ler".</summary>
        private static string Constructions(List<BodyShot> a, List<BodyShot> b, out bool changed)
        {
            int blind = Math.Max(a.Count(x => x.Unread), b.Count(x => x.Unread));
            bool noArea = a.Concat(b).Any(x => !x.Unread && !x.Area.HasValue);
            changed = a.Count != b.Count || a.Where((x, i) => !SameConstruction(x, b[i])).Any();
            if (!changed && blind == 0 && !noArea) return null;

            var parts = new List<string>();
            int fa = a.Sum(x => x.Faces), fb = b.Sum(x => x.Faces), sa = a.Count(x => x.Solid), sb = b.Count(x => x.Solid);
            if (changed)
            {
                if (fa != fb) parts.Add("faces " + fa + " → " + fb);
                double aa = a.Sum(x => x.Area ?? 0), ab = b.Sum(x => x.Area ?? 0);
                if (!noArea && !SameVolume(aa, ab)) parts.Add("área " + Num(aa) + " → " + Num(ab) + " mm², " + Delta(ab - aa));
                if (sa != sb) parts.Add("fechadas em sólido " + sa + " → " + sb);
                if (parts.Count == 0 && a.Count == b.Count) parts.Add("forma, posição ou ordem");
            }
            if (noArea) parts.Add("área não medida");
            if (blind > 0) parts.Add(blind + (blind == 1 ? " não respondeu" : " não responderam"));
            var head = a.Count != b.Count ? "construções " + a.Count + " → " + b.Count : changed ? "construções mudaram" : "construções sem mudança no que se leu";
            return parts.Count == 0 ? head : head + " (" + string.Join("; ", parts) + ")";
        }

        private static bool SameConstruction(BodyShot x, BodyShot y)
        {
            if (x.Unread || y.Unread) return x.Unread == y.Unread;
            return x.Faces == y.Faces && x.Solid == y.Solid && SameBox(x.Box, y.Box)
                && (!x.Area.HasValue || !y.Area.HasValue || SameVolume(x.Area.Value, y.Area.Value));
        }

        private static void TreeWarnings(Snapshot a, Snapshot b, bool sameSolid, CheckResult r)
        {
            var failed = new List<string>();
            var noEffect = new List<string>();
            foreach (var g in b.Tree.GroupBy(f => f.Name))
            {
                var old = a.Tree.Where(f => f.Name == g.Key).ToList();
                bool isNew = g.Count() > old.Count;
                if (g.Count(f => f.Failed) > old.Count(f => f.Failed))
                {
                    var label = g.Last(f => f.Failed).Label;
                    failed.Add(isNew ? label + " entrou com FALHA na árvore. Apague antes de tentar de novo." : label + " passou a FALHAR.");
                }
                else if (isNew) noEffect.Add(g.Key);
            }
            r.Warnings.AddRange(failed.Take(5));
            if (failed.Count > 5) r.Warnings.Add("E mais " + (failed.Count - 5) + " com falha: veja se_feature_tree.");
            if (sameSolid && b.Features > a.Features && noEffect.Count > 0)
                r.Warnings.Add(string.Join(", ", noEffect.Take(5)) + ": entrou na árvore sem mudar volume, faces nem caixa.");
        }

        private static string Describe(Snapshot s)
        {
            if (s.Assembly != null) return AssemblyCheck.Describe(s.Assembly);
            int c = s.Constructions.Count;
            var extra = c == 0 ? "" : ", " + c + (c == 1 ? " construção" : " construções");
            if (s.Bodies.Count == 0) return "sem corpo" + extra;
            var t = (s.Bodies.Count > 1 ? s.Bodies.Count + " corpos, " : "") + s.Faces + (s.Faces == 1 ? " face" : " faces");
            return s.Light ? t + " (conferência resumida)" : t + ", " + (s.Volume.HasValue ? Num(s.Volume.Value) + " mm³" : "volume não medido") + extra;
        }

        /// <summary>Ruído medido entre duas leituras: até 4e-15 relativo.</summary>
        internal static bool SameVolume(double x, double y) { return Math.Abs(x - y) <= 1e-9 * Math.Max(Math.Abs(x), Math.Abs(y)); }

        private static bool Near(double x, double y) { return Math.Abs(x - y) < 1e-6; } // mm

        private static bool SameBoxes(Snapshot a, Snapshot b)
        {
            if (a.Bodies.Count != b.Bodies.Count) return SameBox(a.Box, b.Box);
            return !a.Bodies.Where((x, i) => !SameBox(x.Box, b.Bodies[i].Box)).Any();
        }

        private static bool SameBox(double[] x, double[] y)
        {
            if (x == null || y == null) return x == y;
            return !x.Where((v, i) => !Near(v, y[i])).Any();
        }

        private static bool SameTree(List<FeatureShot> x, List<FeatureShot> y)
        {
            return x.Count == y.Count && !x.Where((f, i) => f.Name != y[i].Name || f.Status != y[i].Status).Any();
        }

        private static string BoxChange(Snapshot a, Snapshot b)
        {
            double[] x = a.Box, y = b.Box;
            if (x == null) return "caixa nenhuma → " + Size(y) + " mm";
            if (y == null) return "caixa " + Size(x) + " mm → nenhuma";
            if (SameBox(x, y)) return "caixa total igual, a de um dos corpos mudou";
            if (Enumerable.Range(0, 3).All(i => Near(x[i + 3] - x[i], y[i + 3] - y[i]))) return "caixa do mesmo tamanho, em outra posição";
            return Size(x) == Size(y) ? "caixa mudou menos de 0,01 mm" : "caixa " + Size(x) + " → " + Size(y) + " mm";
        }

        private static string Size(double[] b) { return string.Join(" × ", Enumerable.Range(0, 3).Select(i => Num(b[i + 3] - b[i]))); }
        private static string Steps(int n) { return n == 1 ? "1 passo" : n + " passos"; }
        private static string Num(double v) { return v.ToString("0.##", CultureInfo.InvariantCulture).Replace('.', ','); }

        private static string Delta(double d)
        {
            return (d < 0 ? "−" : "+") + Small(Math.Abs(d));
        }

        /// <summary>Valor positivo que não some no arredondamento.</summary>
        internal static string Small(double v) { return v >= 0.01 ? Num(v) : v.ToString("G3", CultureInfo.InvariantCulture).Replace('.', ','); }

        /// <summary>O motivo, sem as dicas do ComErrors: elas são para quem fez a chamada, não para a leitura da conferência.</summary>
        private static string Why(Exception ex)
        {
            var hr = ComErrors.HResult(ex);
            if (hr == 0x80010001 || hr == 0x8001010A) return "Solid Edge ocupado ou com um diálogo aberto";
            var text = ComErrors.Describe(ex);
            int end = text.IndexOf("): ", StringComparison.Ordinal);
            if (end > 0) return text.Substring(0, end + 1);
            return text.Length <= 200 ? text : text.Substring(0, 200) + "…";
        }
    }

    /// <summary>O que a conferência diz: uma linha sempre, avisos só quando há algo errado.</summary>
    internal sealed class CheckResult
    {
        public string Line;
        public readonly List<string> Warnings = new List<string>();
        /// <summary>Não havia documento em nenhuma das fotos.</summary>
        public bool NoDocument;

        /// <summary>Para juntar a um texto (mensagem de erro).</summary>
        public string AsText() { return "Conferência: " + Line + string.Concat(Warnings.Select(w => "\nAviso: " + w)); }
    }

    internal sealed class Snapshot
    {
        /// <summary>null = documento não identificado.</summary>
        public string Key;
        public string Name;
        /// <summary>Por que não foi medido; null = medido.</summary>
        public string Reason;
        public bool NoDocument;
        /// <summary>Resumida: só quantidade de corpos, faces, features e planos.</summary>
        public bool Light;
        public long Ms;
        /// <summary>Tempo à espera do documento ativo, fora de Ms.</summary>
        public long WaitedMs;
        /// <summary>null = não é montagem.</summary>
        public AssemblyShot Assembly;
        public List<BodyShot> Bodies = new List<BodyShot>();
        /// <summary>Features dos corpos (Model.Features). A árvore conta também os planos de referência.</summary>
        public int Features;
        /// <summary>Planos de referência, contando os 3 de origem e os sem nome; null = não lida.</summary>
        public int? Planes;
        /// <summary>Superfícies e corpos de construção; vazia também na resumida, que não os lê.</summary>
        public List<BodyShot> Constructions = new List<BodyShot>();
        /// <summary>null = não lida.</summary>
        public List<FeatureShot> Tree;
        public int? Undo;
        public bool Dirty;

        public int Faces { get { return Bodies.Sum(b => b.Faces); } }
        public double? Volume { get { return Bodies.All(b => b.Volume.HasValue) ? (double?)Bodies.Sum(b => b.Volume.Value) : null; } }
        public bool HasBoxes { get { return Bodies.All(b => b.Box != null); } }

        /// <summary>Caixa de todos os corpos juntos, em mm; null = sem corpo ou não lida.</summary>
        public double[] Box
        {
            get
            {
                if (Bodies.Count == 0 || !HasBoxes) return null;
                return Enumerable.Range(0, 6).Select(i => i < 3 ? Bodies.Min(b => b.Box[i]) : Bodies.Max(b => b.Box[i])).ToArray();
            }
        }
    }

    internal sealed class BodyShot
    {
        public int Faces;
        public bool Solid;
        /// <summary>Só em construção: o corpo não respondeu.</summary>
        public bool Unread;
        /// <summary>mm²; só em construção. null = não lida.</summary>
        public double? Area;
        /// <summary>mm³; null = não é sólido ou não foi lido.</summary>
        public double? Volume;
        /// <summary>mm: xmin, ymin, zmin, xmax, ymax, zmax.</summary>
        public double[] Box;
    }

    internal sealed class FeatureShot
    {
        public string Name;
        /// <summary>Nome que aparece na árvore do usuário; lido só das que falharam.</summary>
        public string Shown;
        public string Label { get { return string.IsNullOrEmpty(Shown) || Shown == Name ? Name : Shown + " (" + Name + ")"; } }
        public long Status;
        public bool Failed { get { return Status == Se.IgFeatureFailed; } }
    }
}
