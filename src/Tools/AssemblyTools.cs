using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using SolidEdgeMcp.Com;

namespace SolidEdgeMcp.Tools
{
    /// <summary>
    /// Montagem: posicionar peças e criar relações SEM as armadilhas confirmadas ao vivo (SE 2026, 2026-10-01):
    ///  1. Occurrences.AddByFilename FIXA cada ocorrência (GroundRelation3d automática). Com tudo fixo,
    ///     relações nascem "Status 1" mas DetailedStatus 4 (entre fixas) e não governam nada.
    ///  2. AddPlanar: NormalsAligned = TRUE para ENCOSTO (faces opostas), FALSE para NIVELAMENTO.
    ///     Ao contrário da leitura intuitiva — com o valor trocado a peça vira 180°. A PROPRIEDADE da relação não é invertida.
    ///  3. ConstrainingPoint1/2 precisam estar SOBRE as faces (coordenadas da montagem, metros).
    ///     (0,0,0) fora da face deixa a ocorrência sobredefinida (32776) e a relação insatisfeita (5).
    ///  4. AddPlanar com plano de referência devolve E_INVALIDARG mas CRIA uma relação oculta.
    ///  5. AddAxial IGNORA o NormalsAligned: a peça mantém o sentido que tinha. Quem escolhe é AxialRelation3d.Orientation
    ///     (SE 2026, 2026-12-31).
    /// </summary>
    internal static class AssemblyTools
    {
        private static readonly Dictionary<int, string> RelStatus = new Dictionary<int, string>
        {
            { 0, "desconhecido" }, { 1, "resolvida" }, { 2, "suprimida" }, { 3, "entre membros de conjunto" },
            { 4, "ENTRE PEÇAS FIXAS (não governa nada)" }, { 5, "NÃO SATISFEITA" }, { 6, "geometria ausente" }
        };

        private static readonly Dictionary<int, string> OccStatus = new Dictionary<int, string>
        {
            { 1, "bem definida" }, { 2, "fixa" }, { 4, "subdefinida" }, { 32776, "SOBREDEFINIDA" },
            { 32784, "inconsistente" }, { 32800, "sem alteração" }, { 32832, "não algébrica" }, { 32896, "desconhecido" }
        };

        public static IEnumerable<ToolDef> Defs()
        {
            const string occHelp = "Ocorrência: handle (\"h12\"), índice 1-based (\"3\") ou nome (\"03_Placa_Cavidade_Inferior.par:1\").";
            yield return new ToolDef
            {
                Name = "se_occurrence_faces",
                Title = "Faces de uma ocorrência",
                Description = "Lista as faces de uma ocorrência da montagem ativa com handle pronto para se_relate: tipo (plano/cilindro), Ø, caixa e um PONTO SOBRE A FACE já em coordenadas da MONTAGEM (mm), e para planos o eixo normal e a cota. " + occHelp,
                InputSchema = Schema.Object("occurrence!", Schema.Str(occHelp),
                                            "type", Schema.Enum("plane | cylinder | all (padrão all)", "plane", "cylinder", "all"),
                                            "max", Schema.Int("Máximo de faces (padrão 100)")),
                Handler = OccurrenceFaces
            };
            yield return new ToolDef
            {
                Name = "se_relate",
                Additive = true,
                Title = "Criar relação de montagem",
                Description = "Cria UMA relação entre faces de duas ocorrências e verifica o resultado: kind=contact (encosto, faces opostas), flush (nivelamento, faces no mesmo sentido) ou axial (cilindro com cilindro). Usa NormalsAligned correto (contact=true, flush=false) e pontos SOBRE as faces automaticamente. Informa status da relação, das ocorrências e quanto a ocorrência 1 se moveu — se ela virar ou andar sem querer, a resposta avisa. Pegue as faces com se_occurrence_faces.",
                Writes = true,
                Checked = true,
                InputSchema = Schema.Object("kind!", Schema.Enum("contact | flush | axial", "contact", "flush", "axial"),
                                            "occurrence1!", Schema.Str("Ocorrência que vai se mover. " + occHelp),
                                            "face1!", Schema.Str("Handle da face (de se_occurrence_faces da ocorrência 1)"),
                                            "occurrence2!", Schema.Str("Ocorrência de referência. " + occHelp),
                                            "face2!", Schema.Str("Handle da face (de se_occurrence_faces da ocorrência 2)"),
                                            "offset_mm", Schema.Num("Offset (planar), no sentido da normal da face 1: negativo AVANÇA a face 1 para fora da peça dela, positivo recua. Em contact, positivo abre folga e negativo interpenetra."),
                                            "flipAxial", Schema.Bool("Só axial: põe a ocorrência 1 no sentido contrário ao que ela já tem (gira 180°). Sem isto, ela mantém o sentido.")),
                Handler = Relate
            };
            yield return new ToolDef
            {
                Name = "se_relations",
                Title = "Relações da montagem",
                Description = "Diagnóstico das relações da montagem ativa: tipo, ocorrências envolvidas, status detalhado (resolvida / entre peças fixas / não satisfeita), offset, e o status de cada ocorrência (bem definida, fixa, subdefinida, SOBREDEFINIDA). Detecta as fixações automáticas criadas pelo AddByFilename.",
                InputSchema = Schema.Object("max", Schema.Int("Máximo de relações listadas (padrão 300)")),
                Handler = Relations
            };
            yield return new ToolDef
            {
                Name = "se_unground",
                Title = "Remover fixações automáticas",
                Description = "Apaga as relações de fixação (GroundRelation3d) de todas as ocorrências, exceto a indicada em 'keep' (que é fixada se ainda não estiver). Necessário depois de inserir peças por API, porque o AddByFilename fixa cada uma.",
                Writes = true,
                Checked = true,
                InputSchema = Schema.Object("keep!", Schema.Str("Ocorrência que deve continuar fixa. " + occHelp)),
                Handler = Unground
            };
            yield return new ToolDef
            {
                Name = "se_place_part",
                Additive = true,
                Title = "Inserir peça na montagem",
                Description = "Insere um arquivo na montagem ativa (Occurrences.AddByFilename), posiciona a origem em mm e, por padrão, REMOVE a fixação automática que o SE cria — para que as relações criadas depois realmente governem a peça.",
                Writes = true,
                Checked = true,
                InputSchema = Schema.Object("path!", Schema.Str("Caminho completo do .par/.asm"),
                                            "x_mm", Schema.Num("Origem X (mm)"), "y_mm", Schema.Num("Origem Y (mm)"), "z_mm", Schema.Num("Origem Z (mm)"),
                                            "ground", Schema.Bool("Manter fixa (padrão false)")),
                Handler = PlacePart
            };
        }

        // ------------------------------------------------------------------ helpers

        internal static object ActiveAssembly()
        {
            var doc = Se.ActiveDocument();
            if (!Seh.IsAssembly(doc)) throw new SeToolException("O documento ativo não é uma montagem (" + Seh.DocKind(doc) + ").");
            return doc;
        }

        internal static object ResolveOcc(object asm, string spec)
        {
            if (string.IsNullOrWhiteSpace(spec)) throw new SeToolException("Ocorrência não informada.");
            spec = spec.Trim();
            if (Handles.IsHandle(spec)) return Handles.Resolve(spec);
            var occs = Se.Get(asm, "Occurrences");
            int idx;
            if (int.TryParse(spec, NumberStyles.Integer, CultureInfo.InvariantCulture, out idx)) return Se.Member(occs, "Item", idx);
            object partial = null;
            foreach (var o in Se.Items(occs))
            {
                var n = Se.SafeStr(Se.TryGet(o, "Name")) ?? "";
                if (n.Equals(spec, StringComparison.OrdinalIgnoreCase)) return o;
                if (partial == null && n.StartsWith(spec, StringComparison.OrdinalIgnoreCase)) partial = o;
            }
            if (partial != null) return partial;
            throw new SeToolException("Ocorrência '" + spec + "' não encontrada na montagem.");
        }

        private static string OccName(object occ) { return Se.SafeStr(Se.TryGet(occ, "Name")); }

        /// <summary>Transformação peça→montagem. Sem rotação: só translação. Com rotação: usa GetMatrix e detecta o layout.</summary>
        private sealed class OccFrame
        {
            public double[] O = new double[3];
            public double[] A = new double[3];
            public double[] M;      // 16
            public bool RowVector;  // translação em 12,13,14
            public string Note;

            public bool Rotated { get { return A.Any(a => Math.Abs(a) > 1e-9); } }

            public double[] ToAsm(double[] p)
            {
                if (!Rotated || M == null) return new[] { p[0] + O[0], p[1] + O[1], p[2] + O[2] };
                if (RowVector)
                    return new[]
                    {
                        p[0] * M[0] + p[1] * M[4] + p[2] * M[8] + M[12],
                        p[0] * M[1] + p[1] * M[5] + p[2] * M[9] + M[13],
                        p[0] * M[2] + p[1] * M[6] + p[2] * M[10] + M[14]
                    };
                return new[]
                {
                    M[0] * p[0] + M[1] * p[1] + M[2] * p[2] + M[3],
                    M[4] * p[0] + M[5] * p[1] + M[6] * p[2] + M[7],
                    M[8] * p[0] + M[9] * p[1] + M[10] * p[2] + M[11]
                };
            }
        }

        private static OccFrame Frame(object occ)
        {
            var f = new OccFrame();
            var args = new object[] { 0.0, 0.0, 0.0, 0.0, 0.0, 0.0 };
            Se.Invoke(occ, "GetTransform", BindingFlags.InvokeMethod, args, new[] { true, true, true, true, true, true });
            for (int i = 0; i < 3; i++) { f.O[i] = Convert.ToDouble(args[i]); f.A[i] = Convert.ToDouble(args[i + 3]); }
            if (!f.Rotated) return f;
            try
            {
                var margs = new object[] { new double[16] };
                Se.Invoke(occ, "GetMatrix", BindingFlags.InvokeMethod, margs, new[] { true });
                var m = Se.ToDoubles(margs[0]);
                if (m != null && m.Length >= 16)
                {
                    f.M = m;
                    Func<int, int, int, bool> match = (a, b, c) => Math.Abs(m[a] - f.O[0]) < 1e-9 && Math.Abs(m[b] - f.O[1]) < 1e-9 && Math.Abs(m[c] - f.O[2]) < 1e-9;
                    if (match(12, 13, 14)) f.RowVector = true;
                    else if (match(3, 7, 11)) f.RowVector = false;
                    else { f.M = null; f.Note = "layout da matriz não identificado — coordenadas sem rotação"; }
                }
            }
            catch (Exception ex) { f.Note = "GetMatrix falhou (" + ComErrors.Describe(ex) + ") — coordenadas sem rotação"; }
            return f;
        }

        /// <summary>Ponto garantidamente SOBRE a face: o primeiro vértice (coordenadas da peça, m). Fallback: centro da caixa.</summary>
        private static double[] PointOnFace(object face, out string how)
        {
            try
            {
                var verts = Se.TryGet(face, "Vertices");
                var v = Se.Items(verts, 1).FirstOrDefault();
                if (v != null)
                {
                    var a = new object[] { new double[3] };
                    Se.Invoke(v, "GetPointData", BindingFlags.InvokeMethod, a, new[] { true });
                    var p = Se.ToDoubles(a[0]);
                    if (p != null && p.Length >= 3) { how = "vértice"; return p; }
                }
            }
            catch { }
            // Faces sem vértice (cilindro inteiro, face plana circular): ponto inicial da 1ª aresta.
            try
            {
                var e = Se.Items(Se.TryGet(face, "Edges"), 1).FirstOrDefault();
                if (e != null)
                {
                    var a = new object[] { new double[3], new double[3] };
                    Se.Invoke(e, "GetEndPoints", BindingFlags.InvokeMethod, a, new[] { true, true });
                    var p = Se.ToDoubles(a[0]);
                    if (p != null && p.Length >= 3) { how = "aresta"; return p; }
                }
            }
            catch { }
            // Último recurso geométrico: meio do domínio paramétrico (u,v) da face.
            try
            {
                var rg = new object[] { new double[2], new double[2] };
                Se.Invoke(face, "GetParamRange", BindingFlags.InvokeMethod, rg, new[] { true, true });
                var mn = Se.ToDoubles(rg[0]); var mx = Se.ToDoubles(rg[1]);
                if (mn != null && mx != null && mn.Length >= 2 && mx.Length >= 2)
                {
                    var a = new object[] { 1, new[] { (mn[0] + mx[0]) / 2, (mn[1] + mx[1]) / 2 }, new double[3] };
                    Se.Invoke(face, "GetPointAtParam", BindingFlags.InvokeMethod, a, new[] { false, true, true });
                    var p = Se.ToDoubles(a[2]);
                    if (p != null && p.Length >= 3) { how = "parâmetro"; return p; }
                }
            }
            catch { }
            string r;
            var box = Se.RangeMm(face, true, out r);
            how = "centro da caixa (pode não estar sobre a face!)";
            if (box == null) return null;
            return new[] { (box[0] + box[3]) / 2000.0, (box[1] + box[4]) / 2000.0, (box[2] + box[5]) / 2000.0 };
        }

        private static bool OnFace(string how) { return how == "vértice" || how == "aresta" || how == "parâmetro"; }

        private static double[] Mm(double[] m) { return m == null ? null : m.Select(x => Se.R(x * Se.M, 3)).ToArray(); }

        private static Dictionary<string, object> FrameJson(OccFrame f)
        {
            var d = new Dictionary<string, object>
            {
                { "origin_mm", Mm(f.O) },
                { "rotation_deg", f.A.Select(a => Se.R(a * 180 / Math.PI, 3)).ToArray() }
            };
            if (f.Note != null) d["note"] = f.Note;
            return d;
        }

        private static string OccStatusName(object occ)
        {
            return OccStatusText(Se.ToInt(Se.TryGet(occ, "Status"), -1));
        }

        internal static string OccStatusText(int s) { string n; return OccStatus.TryGetValue(s, out n) ? n : s.ToString(CultureInfo.InvariantCulture); }

        private static string RelStatusName(object rel)
        {
            return RelStatusText(Se.ToInt(Se.TryGet(rel, "DetailedStatus"), -1));
        }

        internal static string RelStatusText(int s) { string n; return RelStatus.TryGetValue(s, out n) ? n : s.ToString(CultureInfo.InvariantCulture); }

        // ------------------------------------------------------------------ tools

        private static object OccurrenceFaces(Dictionary<string, object> a)
        {
            var asm = ActiveAssembly();
            var occ = ResolveOcc(asm, Json.Str(a, "occurrence"));
            var type = Json.Str(a, "type", "all");
            int max = Json.Int(a, "max", 100);
            int q = type == "plane" ? 6 : type == "cylinder" ? 10 : 1;
            var frame = Frame(occ);
            var doc = Se.Get(occ, "OccurrenceDocument");
            var body = Se.TryGet(Se.Items(Se.Get(doc, "Models"), 1).FirstOrDefault(), "Body");
            if (body == null) throw new SeToolException("A ocorrência não tem corpo legível (é submontagem?).");
            var list = new List<object>();
            foreach (var f in Se.Items(Se.Member(body, "Faces", q), max))
            {
                var e = new Dictionary<string, object> { { "handle", Handles.Register(f) } };
                var gt = Seh.GeomTypeName(f); e["geometry"] = gt;
                var rad = Se.TryGet(Se.TryGet(f, "Geometry"), "Radius");
                if (rad != null) e["diameter_mm"] = Se.R(2 * Convert.ToDouble(rad, CultureInfo.InvariantCulture) * Se.M, 3);
                string r;
                var box = Se.RangeMm(f, true, out r);
                if (box != null)
                {
                    // caixa em coordenadas da montagem (8 cantos se houver rotação)
                    var pts = new List<double[]>();
                    for (int i = 0; i < 8; i++)
                        pts.Add(frame.ToAsm(new[] { ((i & 1) == 0 ? box[0] : box[3]) / 1000, ((i & 2) == 0 ? box[1] : box[4]) / 1000, ((i & 4) == 0 ? box[2] : box[5]) / 1000 }));
                    var mn = new[] { pts.Min(p => p[0]), pts.Min(p => p[1]), pts.Min(p => p[2]) };
                    var mx = new[] { pts.Max(p => p[0]), pts.Max(p => p[1]), pts.Max(p => p[2]) };
                    e["boxAsm_min_mm"] = Mm(mn); e["boxAsm_max_mm"] = Mm(mx);
                    if (gt == "igPlane")
                    {
                        var ext = new[] { mx[0] - mn[0], mx[1] - mn[1], mx[2] - mn[2] };
                        int ax = Array.IndexOf(ext, ext.Min());
                        if (ext[ax] < 1e-7) e["plane"] = "XYZ"[ax] + " = " + Se.R(mn[ax] * Se.M, 3).ToString(CultureInfo.InvariantCulture) + " mm";
                    }
                }
                string how;
                var p0 = PointOnFace(f, out how);
                if (p0 != null) { e["pointOnFaceAsm_mm"] = Mm(frame.ToAsm(p0)); e["pointFrom"] = how; }
                list.Add(e);
            }
            return new Dictionary<string, object>
            {
                { "occurrence", OccName(occ) }, { "occurrenceHandle", Handles.Register(occ) },
                { "frame", FrameJson(frame) }, { "faces", list }
            };
        }

        private static object Relate(Dictionary<string, object> a)
        {
            var asm = ActiveAssembly();
            var kind = (Json.Str(a, "kind") ?? "").ToLowerInvariant();
            if (kind != "contact" && kind != "flush" && kind != "axial") throw new SeToolException("kind deve ser contact, flush ou axial.");
            var occ1 = ResolveOcc(asm, Json.Str(a, "occurrence1"));
            var occ2 = ResolveOcc(asm, Json.Str(a, "occurrence2"));
            var face1 = Handles.Resolve(Json.Str(a, "face1"));
            var face2 = Handles.Resolve(Json.Str(a, "face2"));
            var before = Frame(occ1);
            ChangeCheck.Movers = new[] { OccName(occ1) };
            var notes = new List<string>();
            var warn = new List<string>();
            bool flip = kind == "axial" && Json.Bool(a, "flipAxial", false);

            object r1, r2;
            try { r1 = Se.Call(asm, "CreateReference", occ1, face1); r2 = Se.Call(asm, "CreateReference", occ2, face2); }
            catch (Exception ex)
            {
                throw new SeToolException("CreateReference falhou (" + ComErrors.Describe(ex) + "). A face precisa vir de occurrence.OccurrenceDocument NESTA sessão da montagem — se ela foi fechada/reaberta, liste as faces de novo com se_occurrence_faces.");
            }
            var rels = Se.Get(asm, "Relations3d");
            object rel;
            if (kind == "axial")
            {
                rel = Se.Call(rels, "AddAxial", r1, r2, true);   // o último argumento não tem efeito
                notes.Add("AddAxial: a peça mantém o sentido que tinha");
                if (flip)
                {
                    // A relação já existe: falha aqui vira aviso, para a resposta trazer o handle dela.
                    try { notes.Add("Orientation = " + FlipAxial(rel) + " (flipAxial: sentido invertido)"); }
                    catch (Exception ex)
                    {
                        warn.Add("flipAxial NÃO foi aplicado (" + (ex is SeToolException ? ex.Message : ComErrors.Describe(ex)) + "). A relação axial foi criada; confira o sentido da peça.");
                    }
                }
            }
            else
            {
                bool aligned = kind == "contact";   // confirmado ao vivo: encosto = true, nivelamento = false
                string h1, h2;
                var p1 = PointOnFace(face1, out h1); var p2 = PointOnFace(face2, out h2);
                // Live 2026-10-01: um handle de face pode ficar OBSOLETO após a montagem regenerar
                // (Vertices/Edges → E_FAIL). Centro de caixa não serve: pode cair num furo e fora da face.
                if (p1 == null || p2 == null || !OnFace(h1) || !OnFace(h2))
                    throw new SeToolException("Não consegui ler um vértice de uma das faces — o handle provavelmente ficou obsoleto depois que a montagem regenerou. Rode se_occurrence_faces de novo e use os handles novos.");
                var q1 = before.ToAsm(p1); var q2 = Frame(occ2).ToAsm(p2);
                rel = Se.Call(rels, "AddPlanar", r1, r2, aligned, q1, q2);
                notes.Add("AddPlanar(NormalsAligned=" + aligned + ", pontos " + h1 + "/" + h2 + " = " + string.Join(",", Mm(q1)) + " | " + string.Join(",", Mm(q2)) + " mm)");
                var off = Json.Num(a, "offset_mm");
                if (off != null && Math.Abs(off.Value) > 0)
                {
                    Se.Set(rel, "Offset", off.Value / 1000.0);
                    notes.Add("Offset = " + off.Value + " mm");
                }
            }

            var after = Frame(occ1);
            double moved = Math.Sqrt(Enumerable.Range(0, 3).Sum(i => Math.Pow((after.O[i] - before.O[i]) * Se.M, 2)));
            double turned = Enumerable.Range(0, 3).Max(i => Math.Abs(after.A[i] - before.A[i])) * 180 / Math.PI;
            var r = new Dictionary<string, object>
            {
                { "relationHandle", Handles.Register(rel) },
                { "relationStatus", RelStatusName(rel) },
                { "occurrence1", OccName(occ1) + " — " + OccStatusName(occ1) },
                { "occurrence2", OccName(occ2) + " — " + OccStatusName(occ2) },
                { "before", FrameJson(before) }, { "after", FrameJson(after) },
                { "moved_mm", Se.R(moved, 4) }, { "rotated_deg", Se.R(turned, 3) },
                { "notes", notes }
            };
            if (turned > 1 && flip) notes.Add("A ocorrência 1 girou " + Se.R(turned, 1) + "° e andou " + Se.R(moved, 3) + " mm (flipAxial pedido). A posição ao longo do eixo continua livre: confira.");
            else if (turned > 1 && kind == "axial") warn.Add("A ocorrência 1 GIROU " + Se.R(turned, 1) + "° (pode ser só em torno do próprio eixo). Se ficou no sentido errado, apague a relação (se_call <handle> Delete) e refaça com flipAxial.");
            else if (turned > 1) warn.Add("A ocorrência 1 GIROU " + Se.R(turned, 1) + "°. Se virou 180°, o tipo está trocado (contact↔flush). Apague a relação (se_call <handle> Delete) e refaça.");
            else if (moved > 0.01) warn.Add("A ocorrência 1 andou " + Se.R(moved, 3) + " mm — confira se era o esperado (offset/sinal).");
            var st = Se.ToInt(Se.TryGet(rel, "DetailedStatus"), -1);
            if (st == 4) warn.Add("Relação entre peças FIXAS: não governa nada. Rode se_unground mantendo só a peça-base fixa.");
            if (st == 5) warn.Add("Relação NÃO SATISFEITA: confira se as faces estão no lugar certo e o tipo contact/flush.");
            if (Se.ToInt(Se.TryGet(occ1, "Status"), 0) == 32776) warn.Add("Ocorrência 1 SOBREDEFINIDA: há relações redundantes/conflitantes — veja se_relations.");
            if (warn.Count > 0) r["warnings"] = warn;
            return r;
        }

        /// <summary>
        /// Inverte o sentido de uma relação axial recém-criada e devolve o Orientation gravado (1 = alinhado, 2 = oposto).
        /// O vetor do eixo não aponta "para fora" da peça; só vale comparar os dois da própria relação.
        /// </summary>
        internal static int FlipAxial(object rel)
        {
            double before = AxisDot(rel);
            int orientation = before > 0 ? 2 : 1;
            Se.Set(rel, "Orientation", orientation);
            if (AxisDot(rel) * before > 0) throw new SeToolException("o Solid Edge aceitou Orientation = " + orientation + ", mas o eixo não inverteu");
            return orientation;
        }

        private static double AxisDot(object rel)
        {
            var v1 = AxisVector(rel, "GetGeometry1"); var v2 = AxisVector(rel, "GetGeometry2");
            double dot = v1[0] * v2[0] + v1[1] * v2[1] + v1[2] * v2[2];
            if (Math.Abs(dot) < 0.5) throw new SeToolException("os eixos não ficaram paralelos");
            return dot;
        }

        private static double[] AxisVector(object rel, string getter)
        {
            var args = new object[] { 0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0 };   // tipo, ponto (3), vetor (3)
            Se.Invoke(rel, getter, BindingFlags.InvokeMethod, args, new[] { true, true, true, true, true, true, true });
            return new[] { Convert.ToDouble(args[4]), Convert.ToDouble(args[5]), Convert.ToDouble(args[6]) };
        }

        private static object Relations(Dictionary<string, object> a)
        {
            var asm = ActiveAssembly();
            int max = Json.Int(a, "max", 300);
            var rels = Se.Get(asm, "Relations3d");
            var list = new List<object>();
            var byStatus = new Dictionary<string, int>();
            int grounds = 0;
            int i = 0;
            foreach (var rel in Se.Items(rels, max))
            {
                i++;
                var type = TypeInfoReader.TypeName(rel) ?? "?";
                var e = new Dictionary<string, object> { { "index", i }, { "type", type }, { "handle", Handles.Register(rel) } };
                if (type.StartsWith("Ground"))
                {
                    grounds++;
                    e["occurrence"] = OccName(Se.TryGet(rel, "Occurrence"));
                }
                else
                {
                    e["occurrence1"] = OccName(Se.TryGet(rel, "Occurrence1")) ?? "(ilegível — relação órfã?)";
                    e["occurrence2"] = OccName(Se.TryGet(rel, "Occurrence2")) ?? "(ilegível — relação órfã?)";
                    var off = Se.TryGet(rel, "Offset");
                    if (off != null && Math.Abs(Convert.ToDouble(off)) > 1e-12) e["offset_mm"] = Se.R(Convert.ToDouble(off) * Se.M, 4);
                }
                var sn = RelStatusName(rel);
                e["status"] = sn;
                if (true.Equals(Se.TryGet(rel, "Suppress"))) e["suppressed"] = true;
                int c; byStatus.TryGetValue(sn, out c); byStatus[sn] = c + 1;
                list.Add(e);
            }
            var occs = new List<object>();
            foreach (var o in Se.Items(Se.Get(asm, "Occurrences")))
                occs.Add(new Dictionary<string, object> { { "name", OccName(o) }, { "status", OccStatusName(o) }, { "handle", Handles.Register(o) } });
            var r = new Dictionary<string, object>
            {
                { "count", Se.ToInt(Se.TryGet(rels, "Count"), list.Count) },
                { "byStatus", byStatus.Select(kv => (object)(kv.Key + ": " + kv.Value)).ToList() },
                { "occurrences", occs },
                { "relations", list }
            };
            if (grounds > 1) r["warning"] = grounds + " fixações. Peças inseridas por API vêm fixas — use se_unground para deixar só a peça-base.";
            return r;
        }

        private static object Unground(Dictionary<string, object> a)
        {
            var asm = ActiveAssembly();
            var keep = ResolveOcc(asm, Json.Str(a, "keep"));
            var keepName = OccName(keep);
            ChangeCheck.Movers = new string[0];
            var rels = Se.Get(asm, "Relations3d");
            var toDelete = new List<object>();
            bool keepGrounded = false;
            foreach (var rel in Se.Items(rels))
            {
                if (!(TypeInfoReader.TypeName(rel) ?? "").StartsWith("Ground")) continue;
                if (OccName(Se.TryGet(rel, "Occurrence")) == keepName) { if (keepGrounded) toDelete.Add(rel); else keepGrounded = true; }
                else toDelete.Add(rel);
            }
            int deleted = 0; var errors = new List<string>();
            foreach (var rel in toDelete)
            {
                try { Se.Call(rel, "Delete"); deleted++; } catch (Exception ex) { errors.Add(ComErrors.Describe(ex)); }
            }
            if (!keepGrounded) Se.Call(Se.Get(asm, "Relations3d"), "AddGround", keep);
            var r = new Dictionary<string, object>
            {
                { "kept", keepName }, { "groundsDeleted", deleted }, { "groundAdded", !keepGrounded },
                { "relationsNow", Se.ToInt(Se.TryGet(Se.Get(asm, "Relations3d"), "Count"), -1) },
                { "next", "Verifique com se_relations: relações antigas criadas quando tudo estava fixo podem precisar ser refeitas." }
            };
            if (errors.Count > 0) r["errors"] = errors;
            return r;
        }

        private static object PlacePart(Dictionary<string, object> a)
        {
            var asm = ActiveAssembly();
            var path = Json.Str(a, "path");
            if (string.IsNullOrEmpty(path) || !System.IO.File.Exists(path)) throw new SeToolException("Arquivo não encontrado: " + path);
            ChangeCheck.Movers = new string[0];
            var occ = Se.Call(Se.Get(asm, "Occurrences"), "AddByFilename", path);
            if (occ == null) throw new SeToolException("AddByFilename devolveu nulo.");
            double x = (Json.Num(a, "x_mm") ?? 0) / 1000, y = (Json.Num(a, "y_mm") ?? 0) / 1000, z = (Json.Num(a, "z_mm") ?? 0) / 1000;
            Se.Call(occ, "PutOrigin", x, y, z);
            var name = OccName(occ);
            bool keep = Json.Bool(a, "ground", false);
            int removed = 0;
            if (!keep)
            {
                foreach (var rel in Se.Items(Se.Get(asm, "Relations3d")).ToList())
                {
                    if ((TypeInfoReader.TypeName(rel) ?? "").StartsWith("Ground") && OccName(Se.TryGet(rel, "Occurrence")) == name)
                    {
                        try { Se.Call(rel, "Delete"); removed++; } catch { }
                    }
                }
            }
            return new Dictionary<string, object>
            {
                { "occurrence", name }, { "handle", Handles.Register(occ) },
                { "frame", FrameJson(Frame(occ)) },
                { "autoGroundRemoved", removed }, { "grounded", keep },
                { "status", OccStatusName(occ) }
            };
        }
    }
}
