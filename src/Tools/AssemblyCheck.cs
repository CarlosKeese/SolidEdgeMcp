using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using SolidEdgeMcp.Com;

namespace SolidEdgeMcp.Tools
{
    /// <summary>
    /// A parte de montagem da conferência (docs/PLANO_CONFERENCIA.md, fase 2): peças que entraram, saíram, andaram ou mudaram
    /// de situação, e relações que não governam. Só o primeiro nível: o que muda dentro de uma submontagem não aparece.
    /// </summary>
    internal static class AssemblyCheck
    {
        /// <summary>Peças + relações. Medido (SE 226.00.11.04): 2 ms por item, então isto é cerca de 1 s por foto. Acima, só as quantidades.</summary>
        internal static int MaxItems = 500;
        private const int Over = 32776, Inconsistent = 32784;           // OccurrenceStatusConstants
        /// <summary>Diz o que não foi olhado: alterar uma peça ou submontagem por dentro não muda nada do que esta foto lê (medido).</summary>
        private const string Same = "mesmas peças, posições e situações nesta montagem, e mesma quantidade de planos; o interior das peças e submontagens não é medido";
        private const double MovedMm = 0.001, TurnedDeg = 0.001;

        private static readonly Dictionary<int, string> RelType = new Dictionary<int, string> // ObjectType
        {
            { 1959028688, "de fixação" }, { 1472929712, "axial" }, { -2058948880, "plana" }, { -31813184, "de ponto" },
            { 1290792304, "angular" }, { 918452310, "tangente" }, { -1356510324, "de came" }, { -1244417873, "de engrenagem" },
            { -890093169, "de plano central" }, { 1917428400, "de conjunto rígido" }, { -1356510323, "de caminho" }
        };

        // ------------------------------------------------------------------ foto

        internal static AssemblyShot Read(object doc, bool light)
        {
            var s = new AssemblyShot();
            var occs = Se.Get(doc, "Occurrences"); var rels = Se.Get(doc, "Relations3d");
            s.Parts = ChangeCheck.Count(occs); s.Relations = ChangeCheck.Count(rels);
            s.Planes = ChangeCheck.CountPlanes(doc, "AsmRefPlanes");
            if (light || s.Parts + s.Relations > MaxItems) return s;

            s.Occurrences = new List<OccurrenceShot>();
            for (int i = 1; i <= s.Parts; i++)
            {
                var o = Se.Member(occs, "Item", i);
                s.Occurrences.Add(new OccurrenceShot
                {
                    Id = Int(Se.Get(o, "OccurrenceID")), Name = Se.SafeStr(Se.Get(o, "Name")) ?? "(sem nome)", Status = Int(Se.Get(o, "Status")),
                    Matrix = Matrix(o)
                });
            }
            s.Links = new List<RelationShot>();
            for (int i = 1; i <= s.Relations; i++)
            {
                var rel = Se.Member(rels, "Item", i);
                var r = new RelationShot { Type = Int(Se.Get(rel, "Type")), Status = Int(Se.Get(rel, "DetailedStatus")) };
                if (r.Bad) Name(rel, r);
                s.Links.Add(r);
            }
            return s;
        }

        /// <summary>De quem é a relação: lido só das que não governam, porque são mais seis leituras.</summary>
        private static void Name(object rel, RelationShot r)
        {
            string kind; if (!RelType.TryGetValue(r.Type, out kind)) kind = "do tipo " + r.Type;
            var ids = new List<string>(); var names = new List<string>();
            foreach (var side in new[] { "Occurrence1", "Occurrence2" })
            {
                var o = ChangeCheck.Optional(() => Se.Get(rel, side));
                ids.Add(o == null ? "?" : Se.SafeStr(ChangeCheck.Optional(() => Se.Get(o, "OccurrenceID"))) ?? "?");
                names.Add((o == null ? null : Se.SafeStr(ChangeCheck.Optional(() => Se.Get(o, "Name")))) ?? "(não lida)");
            }
            r.Key = r.Type + "|" + r.Status + "|" + string.Join("|", ids);
            r.Label = "Relação " + kind + " entre " + string.Join(" e ", names);
        }

        private static double[] Matrix(object occurrence)
        {
            var args = new object[] { new double[16] };
            Se.Invoke(occurrence, "GetMatrix", BindingFlags.InvokeMethod, args, new[] { true });
            var m = Se.ToDoubles(args[0]);
            if (m == null || m.Length < 16) throw new SeToolException("GetMatrix não devolveu a posição.");
            return m;
        }

        private static int Int(object v) { return Convert.ToInt32(v, CultureInfo.InvariantCulture); }

        // ------------------------------------------------------------------ comparação (sem COM)

        /// <param name="movers">Nomes das peças que o pedido pode mover; null = não se sabe, e então ninguém é acusado.</param>
        internal static void Compare(string name, AssemblyShot a, AssemblyShot b, ICollection<string> movers, CheckResult r)
        {
            var parts = new List<string>();
            var planes = ChangeCheck.PlanesChange(a.Planes, b.Planes, false);
            if (a.Occurrences == null || b.Occurrences == null)
            {
                if (a.Parts != b.Parts) parts.Add("peças " + a.Parts + " → " + b.Parts);
                if (a.Relations != b.Relations) parts.Add("relações " + a.Relations + " → " + b.Relations);
                if (planes != null) parts.Add(planes);
                r.Line = name + ": conferência resumida (montagem grande ou lenta de medir): "
                       + (parts.Count == 0 ? "mesma quantidade de peças, de relações e de planos" : string.Join("; ", parts)) + "; posições e situações não medidas";
                return;
            }

            var old = a.Occurrences.ToDictionary(o => o.Id);
            var now = b.Occurrences.ToDictionary(o => o.Id);
            var added = b.Occurrences.Where(o => !old.ContainsKey(o.Id)).ToList();
            var gone = a.Occurrences.Where(o => !now.ContainsKey(o.Id)).ToList();
            var both = b.Occurrences.Where(o => old.ContainsKey(o.Id)).Select(o => new { Old = old[o.Id], New = o }).ToList();
            var moved = both.Select(p => new { p.New.Name, How = Move(p.Old.Matrix, p.New.Matrix) }).Where(p => p.How != null).ToList();

            if (added.Count + gone.Count > 0)
            {
                var who = new List<string>();
                if (added.Count > 0) who.Add("entrou " + List(added.Select(o => o.Name)));
                if (gone.Count > 0) who.Add("saiu " + List(gone.Select(o => o.Name)));
                parts.Add("peças " + a.Parts + " → " + b.Parts + " (" + string.Join("; ", who) + ")");
            }
            if (moved.Count > 0) parts.Add("andou " + List(moved.Select(m => m.Name + " (" + m.How + ")")));
            var changed = both.Where(p => p.Old.Status != p.New.Status).Select(p => p.New.Name + " " + Situation(p.Old.Status) + " → " + Situation(p.New.Status)).ToList();
            if (changed.Count > 0) parts.Add("situação: " + List(changed));
            var renamed = both.Where(p => p.Old.Name != p.New.Name).Select(p => p.Old.Name + " → " + p.New.Name).ToList();
            if (renamed.Count > 0) parts.Add("nome ou arquivo: " + List(renamed));
            if (a.Relations != b.Relations) parts.Add("relações " + a.Relations + " → " + b.Relations);
            else if (a.Links.Where((x, i) => x.Type != b.Links[i].Type || x.Status != b.Links[i].Status).Any()) parts.Add("relações: mesma quantidade, mudou tipo, ordem ou situação");
            if (planes != null) parts.Add(planes);

            r.Line = name + ": " + (parts.Count == 0 ? Same : string.Join("; ", parts));

            var warn = new List<string>();
            foreach (var o in b.Occurrences.Where(o => o.Status == Over || o.Status == Inconsistent))
            {
                OccurrenceShot was;
                if (!old.TryGetValue(o.Id, out was) || was.Status != o.Status) warn.Add(o.Name + " ficou " + Situation(o.Status) + ": há relações sobrando ou em conflito.");
            }
            foreach (var g in b.Links.Where(l => l.Bad).GroupBy(l => l.Key))
                if (g.Count() > a.Links.Count(l => l.Key == g.Key)) warn.Add(g.First().Label + ": " + (g.First().Status == 0 ? "situação desconhecida, o Solid Edge não a resolveu" : AssemblyTools.RelStatusText(g.First().Status)) + ".");
            if (movers != null)
                foreach (var m in moved.Where(m => !movers.Contains(m.Name))) warn.Add(m.Name + " andou (" + m.How + ") sem ser a peça do pedido.");
            r.Warnings.AddRange(warn.Take(5));
            if (warn.Count > 5) r.Warnings.Add("E mais " + (warn.Count - 5) + " avisos: veja se_relations.");
        }

        internal static string Describe(AssemblyShot s)
        {
            return s.Parts + (s.Parts == 1 ? " peça, " : " peças, ") + s.Relations + (s.Relations == 1 ? " relação" : " relações");
        }

        /// <summary>null = não saiu do lugar. A translação está em 12-14 ou em 3, 7 e 11, conforme o layout; a outra é zero.</summary>
        internal static string Move(double[] x, double[] y)
        {
            double mm = Math.Sqrt(Enumerable.Range(0, 3).Sum(i => Math.Pow(y[12 + i] + y[4 * i + 3] - x[12 + i] - x[4 * i + 3], 2))) * 1000;
            // Giro entre as duas rotações, sem ângulos de Euler (que saltam): a norma da diferença é 2√2·sen(giro/2).
            double diff = Math.Sqrt(new[] { 0, 1, 2, 4, 5, 6, 8, 9, 10 }.Sum(i => Math.Pow(y[i] - x[i], 2)));
            double deg = 2 * Math.Asin(Math.Min(1, diff / (2 * Math.Sqrt(2)))) * 180 / Math.PI;
            var how = new List<string>();
            if (mm > MovedMm) how.Add(ChangeCheck.Small(mm) + " mm");
            if (deg > TurnedDeg) how.Add("girou " + ChangeCheck.Small(deg) + "°");
            return how.Count == 0 ? null : string.Join(", ", how);
        }

        private static string Situation(int status) { return AssemblyTools.OccStatusText(status); }

        private static string List(IEnumerable<string> items)
        {
            var all = items.ToList();
            return string.Join(", ", all.Take(5)) + (all.Count > 5 ? " e mais " + (all.Count - 5) : "");
        }
    }

    internal sealed class AssemblyShot
    {
        public int Parts, Relations;
        /// <summary>Planos de referência da própria montagem; null = não lida.</summary>
        public int? Planes;
        /// <summary>null = foto resumida.</summary>
        public List<OccurrenceShot> Occurrences;
        public List<RelationShot> Links;
    }

    internal sealed class OccurrenceShot
    {
        public int Id, Status;
        public string Name;
        /// <summary>16 valores, translação em metros.</summary>
        public double[] Matrix;
    }

    internal sealed class RelationShot
    {
        public int Type, Status;
        /// <summary>Tipo, situação e peças; só das que não governam.</summary>
        public string Key;
        public string Label;
        /// <summary>
        /// Relation3dDetailedStatusConstants: entre fixas (4), não satisfeita (5), geometria ausente (6). A desconhecida (0) entra porque
        /// é nela que cai a relação antiga quando uma nova a contradiz (medido).
        /// </summary>
        public bool Bad { get { return Status == 0 || (Status >= 4 && Status <= 6); } }
    }
}
