using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using SolidEdgeMcp.AutoEdm;
using SolidEdgeMcp.Guide;
using SolidEdgeMcp.Com;

namespace SolidEdgeMcp.Tools
{
    /// <summary>Ferramentas de leitura com resultado já em mm e com o "porquê" de cada número.</summary>
    internal static class ReadTools
    {
        public static IEnumerable<ToolDef> Defs()
        {
            yield return new ToolDef
            {
                Name = "se_status",
                Title = "Status do Solid Edge",
                Description = "Conecta ao Solid Edge aberto (ROT) e informa versão, documentos abertos, documento ativo, modo de modelagem (síncrono/ordenado), estado da guia MCP, se outro programa de IA está usando o Solid Edge, modo do conector (leitura/escrita) e onde estão log e dump da API. Chame primeiro.",
                InputSchema = Schema.Object(),
                Ungated = true,
                NoQueue = true,
                Handler = a => Status()
            };
            yield return new ToolDef
            {
                Name = "se_reconnect",
                Title = "Reconectar",
                Description = "Descarta a conexão e todos os handles e reconecta ao Solid Edge. Use após RPC_E_DISCONNECTED ou depois de reabrir o SE.",
                InputSchema = Schema.Object(),
                Ungated = true,
                NoQueue = true,
                Handler = a => { Se.Release(); return Status(); }
            };
            yield return new ToolDef
            {
                Name = "se_document_properties",
                Title = "Propriedades do documento",
                Description = "Lê os PropertySets do documento ativo (Resumo, Personalizadas, Projeto...). Atenção: 'Número da Revisão' é CONTADOR DE SALVAMENTOS; a revisão que o usuário preenche é 'Revisão'/'Revision' no grupo Resumo.",
                InputSchema = Schema.Object("includeEmpty", Schema.Bool("Incluir propriedades vazias (padrão false)")),
                Handler = Properties
            };
            yield return new ToolDef
            {
                Name = "se_feature_tree",
                Title = "Árvore de features",
                Description = "Lista a árvore do PathFinder da peça ativa (DesignEdgebarFeatures): nome, tipo numérico, Status (igFeatureOK/igFeatureFailed) e grupos com seus filhos. Features em vermelho aparecem como igFeatureFailed.",
                InputSchema = Schema.Object("max", Schema.Int("Máximo de itens (padrão 500)")),
                Handler = FeatureTree
            };
            yield return new ToolDef
            {
                Name = "se_part_geometry",
                Title = "Geometria da peça",
                Description = "Resumo geométrico da peça ativa, em mm: caixa envolvente de cada corpo (GetExactRange), contagem de faces por tipo (plano, cilindro, cone, toro, esfera) e tabela de DIÂMETROS cilíndricos (raio exato de Geometry.Radius) indicando se a face dá a volta completa (furo/pino) ou é só um canto. Bom para conferir furação, postiços e blanks.",
                InputSchema = Schema.Object("listCylinders", Schema.Bool("Listar cada face cilíndrica individualmente com handle (padrão false)"),
                                            "maxFaces", Schema.Int("Limite de faces cilíndricas analisadas (padrão 2000)")),
                Handler = PartGeometry
            };
            yield return new ToolDef
            {
                Name = "se_selection",
                Title = "Seleção atual",
                Description = "Descreve o que o usuário selecionou no Solid Edge (SelectSet): tipo, tipo geométrico, raio, caixa em mm e um handle para usar em se_inspect/se_call. Arestas NÃO aparecem no SelectSet com a ferramenta Selecionar do SE — só faces/features/planos.",
                InputSchema = Schema.Object("max", Schema.Int("Máximo de itens (padrão 50)")),
                Handler = Selection
            };
            yield return new ToolDef
            {
                Name = "se_assembly_occurrences",
                Title = "Componentes da montagem",
                Description = "Lista as ocorrências da montagem ativa: nome, arquivo, posição (mm) e rotação (graus) via GetTransform by-ref, mais um resumo por arquivo (quantidade) útil como lista de materiais do molde.",
                InputSchema = Schema.Object("max", Schema.Int("Máximo de ocorrências (padrão 1000)"),
                                            "transforms", Schema.Bool("Ler posição/rotação (padrão true)")),
                Handler = Occurrences
            };
        }

        // ------------------------------------------------------------------

        private static object Status()
        {
            var app = Se.App();
            var r = new Dictionary<string, object>
            {
                { "connected", true },
                { "seVersion", Se.SafeStr(Se.TryGet(app, "Version")) },
                { "connectorMode", Config.AllowWrite ? "ESCRITA (SE_MCP_MODE=write)" : "somente-leitura" },
                { "connectorVersion", Program.ServerVersion },
            };
            if (Config.ShortList) r["listaDeFerramentas"] = "curta (SE_MCP_TOOLS=essencial): as do AutoEDM não aparecem na lista; veja-as com autoedm_ferramentas e use autoedm_chamar";
            var pid = McpServer.SolidEdgePid();
            r["solidEdgePid"] = pid;
            var others = SeInstances.Open().Where(p => p.Key != pid).Select(p => (object)("PID " + p.Key + ": " + p.Value)).ToList();
            if (others.Count > 0) r["outrosSolidEdgeAbertos"] = others; // o usuário pode estar olhando para um deles
            var holder = SeQueue.Holder(pid);
            if (holder != null) r["ocupadoPor"] = holder;
            var guide = WriteGate.AskGuide();
            r["guiaMcp"] = GuideClient.Explain(guide);
            // "Desligado" barra também a leitura dos documentos, e a do AutoEDM.
            if (guide == GuideState.Off) { r["writeAllowed"] = false; return r; }
            var bridge = WriteGate.Probe == null ? BridgeState.NotInstalled : WriteGate.Probe();
            r["autoedm"] = AutoEdmBridge.Explain(bridge);
            r["writeAllowed"] = Config.AllowWrite && guide == GuideState.Write && WriteGate.Opens(bridge);
            var docs = Se.TryGet(app, "Documents");
            var list = new List<object>();
            foreach (var d in Se.Items(docs, 100)) list.Add(Seh.DocSummary(d));
            r["openDocuments"] = list;
            try
            {
                var active = Se.Get(app, "ActiveDocument");
                if (active != null) r["activeDocument"] = Seh.DocSummary(active);
            }
            catch { r["activeDocument"] = null; }

            var asm = InteropTypes.Assembly;
            r["typedArrays"] = asm != null ? "Interop.SolidEdge: " + InteropTypes.LoadedFrom : "DispatchWrapper[] (Interop.SolidEdge.dll não encontrado)";
            var dump = ApiLibrary.PathFor(Se.SafeStr(Se.TryGet(app, "Version")));
            r["apiDump"] = ApiLibrary.IsComplete(dump) ? dump : "(ainda não gerado: a primeira se_api_search gera)";
            r["logFile"] = Log.FilePath;
            r["handles"] = Handles.Count;
            return r;
        }

        private static object Properties(Dictionary<string, object> a)
        {
            bool includeEmpty = Json.Bool(a, "includeEmpty", false);
            var doc = Se.ActiveDocument();
            var sets = Se.Get(doc, "Properties");
            var result = new Dictionary<string, object> { { "document", Se.SafeStr(Se.TryGet(doc, "Name")) } };
            var groups = new List<object>();
            foreach (var set in Se.Items(sets))
            {
                var props = new Dictionary<string, object>();
                foreach (var p in Se.Items(set))
                {
                    var name = Se.SafeStr(Se.TryGet(p, "Name"));
                    if (name == null) continue;
                    var v = Values.ToJson(Se.TryGet(p, "Value"));
                    if (!includeEmpty && (v == null || (v is string && ((string)v).Length == 0))) continue;
                    props[name] = v;
                }
                groups.Add(new Dictionary<string, object> { { "set", Se.SafeStr(Se.TryGet(set, "Name")) }, { "properties", props } });
            }
            result["propertySets"] = groups;
            return result;
        }

        private static object FeatureTree(Dictionary<string, object> a)
        {
            int max = Json.Int(a, "max", 500);
            var doc = Se.ActiveDocument();
            var result = new Dictionary<string, object> { { "document", Seh.DocSummary(doc) } };
            object feats = Se.TryGet(doc, "DesignEdgebarFeatures");
            string source = "DesignEdgebarFeatures";
            if (feats == null)
            {
                var models = Se.TryGet(doc, "Models");
                var m1 = models != null && Se.ToInt(Se.TryGet(models, "Count"), 0) > 0 ? Se.Member(models, "Item", 1) : null;
                feats = Se.TryGet(m1, "Features");
                source = "Models.Item(1).Features";
            }
            if (feats == null) throw new SeToolException("Não achei a árvore de features neste documento (" + Seh.DocKind(doc) + ").");
            result["source"] = source;

            var items = new List<object>();
            int failed = 0, n = 0;
            foreach (var f in Se.Items(feats, max))
            {
                n++;
                var e = Feature(f);
                if ((string)e["status"] == "igFeatureFailed") failed++;
                var sys = e.ContainsKey("systemName") ? e["systemName"] as string : null;
                if (sys != null && sys.StartsWith("Group_"))
                {
                    var kids = new List<object>();
                    foreach (var k in Se.Items(f, 200)) kids.Add(Feature(k));
                    e["group"] = kids;
                }
                items.Add(e);
            }
            result["count"] = Se.ToInt(Se.TryGet(feats, "Count"), n);
            result["failedFeatures"] = failed;
            result["features"] = items;
            return result;
        }

        private static Dictionary<string, object> Feature(object f)
        {
            var name = Se.SafeStr(Se.TryGet(f, "Name"));
            var edgebar = Se.SafeStr(Se.TryGet(f, "EdgebarName"));
            var e = new Dictionary<string, object> { { "name", name } };
            if (edgebar != null && edgebar != name) e["edgebarName"] = edgebar;
            var sys = Se.SafeStr(Se.TryGet(f, "SystemName"));
            if (sys != null && sys != name) e["systemName"] = sys;
            var type = Se.TryGet(f, "Type");
            if (type != null) e["type"] = Values.ToJson(type);
            e["comType"] = TypeInfoReader.TypeName(f);
            e["status"] = Se.StatusName(Se.Status(f));
            var sup = Se.TryGet(f, "Suppress"); if (sup != null) e["suppressed"] = sup;
            e["handle"] = Handles.Register(f);
            return e;
        }

        private static object PartGeometry(Dictionary<string, object> a)
        {
            bool listCyl = Json.Bool(a, "listCylinders", false);
            int maxFaces = Json.Int(a, "maxFaces", 2000);
            object doc;
            var models = Seh.RequirePart(out doc);
            var result = new Dictionary<string, object> { { "document", Seh.DocSummary(doc) }, { "units", "mm" } };
            var bodies = new List<object>();
            int mi = 0;
            foreach (var model in Se.Items(models))
            {
                mi++;
                var body = Se.TryGet(model, "Body");
                var b = new Dictionary<string, object> { { "model", mi }, { "name", Se.SafeStr(Se.TryGet(model, "Name")) } };
                if (body == null) { b["note"] = "Model sem Body legível"; bodies.Add(b); continue; }
                b["bodyHandle"] = Handles.Register(body);
                string route;
                b["boundingBox"] = Se.RangeJson(Se.RangeMm(body, true, out route), route);

                var counts = new Dictionary<string, object>();
                foreach (var q in Seh.FaceQueries)
                {
                    var faces = Se.TryMember(body, "Faces", q.Key);
                    counts[q.Value] = faces == null ? null : (object)Se.ToInt(Se.TryGet(faces, "Count"), 0);
                }
                b["faceCounts"] = counts;

                var cyls = Se.TryMember(body, "Faces", 10);
                var byDia = new SortedDictionary<double, int[]>(); // Ø → [faces, voltaCompleta]
                var perFace = new List<object>();
                int read = 0, unreadable = 0;
                foreach (var f in Se.Items(cyls, maxFaces))
                {
                    read++;
                    var g = Se.TryGet(f, "Geometry");
                    var rObj = Se.TryGet(g, "Radius");
                    if (rObj == null) { unreadable++; continue; }
                    double dia = Math.Round(2 * Convert.ToDouble(rObj, CultureInfo.InvariantCulture) * Se.M, 3);
                    bool full = WrapsFullTurn(f);
                    int[] acc;
                    if (!byDia.TryGetValue(dia, out acc)) byDia[dia] = acc = new int[2];
                    acc[0]++; if (full) acc[1]++;
                    if (listCyl)
                    {
                        string rr;
                        perFace.Add(new Dictionary<string, object>
                        {
                            { "handle", Handles.Register(f) }, { "diameter_mm", dia }, { "fullTurn", full },
                            { "box", Se.RangeJson(Se.RangeMm(f, true, out rr), rr) }
                        });
                    }
                }
                b["cylinders"] = byDia.Select(kv => (object)new Dictionary<string, object>
                {
                    { "diameter_mm", kv.Key }, { "faces", kv.Value[0] }, { "fullTurnFaces", kv.Value[1] },
                    { "reading", kv.Value[1] == kv.Value[0] ? "furo/pino (360°)" : kv.Value[1] == 0 ? "raio/canto parcial" : "misto" }
                }).ToList();
                if (unreadable > 0) b["cylindersWithoutRadius"] = unreadable;
                if (listCyl) b["cylinderFaces"] = perFace;
                bodies.Add(b);
            }
            result["bodies"] = bodies;
            if (mi == 0) result["note"] = "A peça não tem Models (só superfícies de construção?).";
            result["howToRead"] = "fullTurn = Face.GetParamRange abre ~2π numa das componentes (cilindro completo). Raio vem de Geometry.Radius (exato), não de caixa.";
            return result;
        }

        /// <summary>Face.GetParamRange: numa face cilíndrica, uma componente é ÂNGULO (rad). ~2π = volta completa. Não converter m→mm.</summary>
        private static bool WrapsFullTurn(object face)
        {
            try
            {
                var args = new object[] { new double[2], new double[2] };
                Se.Invoke(face, "GetParamRange", BindingFlags.InvokeMethod, args, new[] { true, true });
                var a = Se.ToDoubles(args[0]); var b = Se.ToDoubles(args[1]);
                if (a == null || b == null) return false;
                for (int i = 0; i < Math.Min(a.Length, b.Length); i++)
                    if (Math.Abs(Math.Abs(b[i] - a[i]) - 2 * Math.PI) < 1e-3) return true;
            }
            catch { }
            return false;
        }

        private static object Selection(Dictionary<string, object> a)
        {
            int max = Json.Int(a, "max", 50);
            var doc = Se.ActiveDocument();
            var sel = Se.Get(doc, "SelectSet");
            int count = Se.ToInt(Se.TryGet(sel, "Count"), 0);
            var items = new List<object>();
            foreach (var raw in Se.Items(sel, max))
            {
                var it = raw;
                var e = new Dictionary<string, object>();
                // a skill avisa: o item do SelectSet pode ser um wrapper — tente .Object
                if (Se.TryGet(it, "Geometry") == null)
                {
                    var inner = Se.TryGet(it, "Object");
                    if (inner != null) { e["unwrapped"] = ".Object"; it = inner; }
                }
                e["comType"] = TypeInfoReader.TypeName(it);
                e["handle"] = Handles.Register(it);
                var name = Se.SafeStr(Se.TryGet(it, "Name")); if (name != null) e["name"] = name;
                var gt = Seh.GeomTypeName(it); if (gt != null) e["geometry"] = gt;
                var g = Se.TryGet(it, "Geometry");
                var rad = Se.TryGet(g, "Radius");
                if (rad != null) e["diameter_mm"] = Se.R(2 * Convert.ToDouble(rad, CultureInfo.InvariantCulture) * Se.M, 4);
                var area = Se.TryGet(it, "Area");
                if (area != null) e["area_mm2"] = Se.R(Convert.ToDouble(area, CultureInfo.InvariantCulture) * 1e6, 3);
                string route;
                var box = Se.RangeMm(it, true, out route);
                if (box != null) e["box"] = Se.RangeJson(box, route);
                var st = Se.Status(it); if (st != null) e["status"] = Se.StatusName(st);
                items.Add(e);
            }
            return new Dictionary<string, object>
            {
                { "document", Se.SafeStr(Se.TryGet(doc, "Name")) },
                { "count", count },
                { "items", items },
                { "note", count == 0 ? "Nada selecionado. Peça ao usuário para selecionar faces/features no SE e chame de novo." : null }
            };
        }

        private static object Occurrences(Dictionary<string, object> a)
        {
            int max = Json.Int(a, "max", 1000);
            bool tf = Json.Bool(a, "transforms", true);
            var doc = Se.ActiveDocument();
            if (!Seh.IsAssembly(doc)) throw new SeToolException("O documento ativo não é montagem (" + Seh.DocKind(doc) + ").");
            var occs = Se.Get(doc, "Occurrences");
            var list = new List<object>();
            var byFile = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var o in Se.Items(occs, max))
            {
                var file = Se.SafeStr(Se.TryGet(o, "OccurrenceFileName"));
                var e = new Dictionary<string, object>
                {
                    { "name", Se.SafeStr(Se.TryGet(o, "Name")) },
                    { "file", file },
                    { "handle", Handles.Register(o) }
                };
                foreach (var p in new[] { "Visible", "Subassembly", "IncludeInBom", "Quantity" })
                {
                    var v = Se.TryGet(o, p);
                    if (v != null) e[p] = Values.ToJson(v);
                }
                if (tf)
                {
                    // 6 [out] doubles — sem ParameterModifier voltam TODOS zero (erro de ~23 mm já visto)
                    var args = new object[] { 0.0, 0.0, 0.0, 0.0, 0.0, 0.0 };
                    try
                    {
                        Se.Invoke(o, "GetTransform", BindingFlags.InvokeMethod, args, new[] { true, true, true, true, true, true });
                        var v = args.Select(x => Convert.ToDouble(x, CultureInfo.InvariantCulture)).ToArray();
                        e["origin_mm"] = new[] { Se.R(v[0] * Se.M), Se.R(v[1] * Se.M), Se.R(v[2] * Se.M) };
                        e["rotation_deg"] = new[] { Se.R(v[3] * 180 / Math.PI, 3), Se.R(v[4] * 180 / Math.PI, 3), Se.R(v[5] * 180 / Math.PI, 3) };
                    }
                    catch (Exception ex) { e["transformError"] = ComErrors.Describe(ex); }
                }
                list.Add(e);
                var key = file ?? "(sem arquivo)";
                int c; byFile.TryGetValue(key, out c); byFile[key] = c + 1;
            }
            return new Dictionary<string, object>
            {
                { "document", Se.SafeStr(Se.TryGet(doc, "Name")) },
                { "count", Se.ToInt(Se.TryGet(occs, "Count"), list.Count) },
                { "byFile", byFile.OrderBy(kv => Path.GetFileName(kv.Key)).Select(kv => (object)new Dictionary<string, object> { { "file", kv.Key }, { "qty", kv.Value } }).ToList() },
                { "occurrences", list },
                { "note", "Rotação em graus vem de 3 ângulos de Euler cuja ordem o typelib não documenta. Para pose exata com inclinação em X/Y use Occurrence.GetMatrix via se_call." }
            };
        }
    }
}
