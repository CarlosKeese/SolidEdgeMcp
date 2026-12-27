using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using SolidEdgeMcp.AutoEdm;
using SolidEdgeMcp.Com;

namespace SolidEdgeMcp.Tools
{
    /// <summary>
    /// Descoberta da API ao vivo — a regra da skill: NUNCA chutar assinatura de memória.
    /// se_api_search/se_inspect primeiro, se_call depois.
    /// </summary>
    internal static class ExploreTools
    {
        private const string PathHelp = "Caminho a partir de app | doc (documento ativo) | sel (SelectSet) | hN (handle). Ex.: doc.Models.Item(1).Body, doc.RefPlanes.Item(1), h12.Geometry, sel.Item(1).";

        /// <summary>Prefixos de métodos que só leem — liberados mesmo em modo somente-leitura.</summary>
        private static readonly HashSet<string> NavMembers = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { "Application", "Parent", "Document", "Documents", "ActiveDocument", "ActiveWindow", "Windows" };

        public static IEnumerable<ToolDef> Defs()
        {
            yield return new ToolDef
            {
                Name = "se_inspect",
                Title = "Inspecionar objeto (Spy)",
                Description = "Mostra o tipo COM de um objeto ao vivo e TODOS os seus membros com assinatura completa (tipos, [out], [in,out], [opt]) e os valores das propriedades sem argumento. Coleções (Count+Item) mostram os primeiros itens. Use antes de qualquer se_call. " + PathHelp,
                InputSchema = Schema.Object("path!", Schema.Str(PathHelp),
                                            "values", Schema.Bool("Ler valores das propriedades sem argumento (padrão true)"),
                                            "members", Schema.Bool("Trazer as assinaturas (padrão true). false = só os valores: resposta bem menor, para reler um objeto cujo tipo você já conhece"),
                                            "filter", Schema.Str("Regex para filtrar membros pelo nome (opcional)"),
                                            "collectionPreview", Schema.Int("Quantos itens mostrar se for coleção (padrão 5)")),
                Handler = Inspect
            };
            yield return new ToolDef
            {
                Name = "se_get",
                Title = "Ler valor",
                Description = "Avalia um caminho de propriedades e devolve o valor (objetos COM viram handles reutilizáveis). " + PathHelp + " Comprimentos vêm em METROS, como na API.",
                InputSchema = Schema.Object("path!", Schema.Str(PathHelp)),
                Handler = Get
            };
            yield return new ToolDef
            {
                Name = "se_call",
                MayWrite = true,
                Checked = true,
                Title = "Chamar método/propriedade",
                Description = "Chama um método (kind=method), lê propriedade indexada (kind=get) ou grava propriedade (kind=put) num objeto. "
                    + "Pode ALTERAR ou APAGAR; para só ler um caminho, prefira se_get. Em modo somente-leitura só são liberados get e métodos que começam com Get/Is/Has/Convert/Find/Item. "
                    + "Argumentos: números, strings, true/false, \"@h5\" (handle), {\"$missing\":true} p/ [opt], {\"$nullDispatch\":true} p/ IDispatch nulo, "
                    + "{\"$array\":\"SolidEdgeGeometry.Face\",\"items\":[\"@h3\"]} p/ SAFEARRAY(IDispatch), {\"$doubleArray\":[...]}, "
                    + "{\"$dispatch\":[\"@h3\",null]} p/ objetos de tipos diferentes ou nulos (BlueSurfs.Add), {\"$list\":[0,{\"$doubleArray\":[0.01,0]}]} p/ lista mista VARIANT (origens do loft), "
                    + "{\"$out\":\"double[]\",\"size\":3} p/ [out]/[in,out] (by-ref, volta em outArgs; objeto COM de saída = \"dispatch\", lista de textos = \"string[]\"), {\"$int\":2}/{\"$double\":1} p/ forçar tipo. "
                    + "Se o retorno tiver .Status, o resultado informa igFeatureOK/igFeatureFailed — SE NÃO lança erro quando uma feature falha. "
                    + "Quando a chamada pode alterar, 'conferencia' diz o que mudou no documento ativo (peça, chapa ou montagem) e 'avisos', o que saiu errado.",
                InputSchema = Schema.Object("target!", Schema.Str(PathHelp),
                                            "member!", Schema.Str("Nome do método ou propriedade"),
                                            "kind", Schema.Enum("method (padrão) | get | put", "method", "get", "put"),
                                            "args", Schema.Arr("Lista de argumentos (ver descrição). Para put: [valor].")),
                Handler = Call
            };
            yield return new ToolDef
            {
                Name = "se_api_dump",
                Title = "Regerar o arquivo da API",
                Description = "Relê TODAS as bibliotecas (type libraries) do Solid Edge instalado e regrava o arquivo que se_api_search consulta: interfaces, assinaturas, descrições oficiais e valores de enums. "
                    + "Não depende do documento aberto. Raramente é preciso: a busca gera o arquivo sozinha, uma vez por versão do Solid Edge.",
                InputSchema = Schema.Object(),
                Handler = a => ApiDump()
            };
            yield return new ToolDef
            {
                Name = "se_api_search",
                Title = "Buscar na API",
                Description = "Busca por regex em TODA a API do Solid Edge instalado (peça, montagem, desenho, constantes...): assinatura, descrição oficial e biblioteca de cada resultado, "
                    + "mais as notas medidas da skill sobre os membros achados ('notas'), que valem mais que a descrição. As linhas são 'Tipo.Membro(...)'. "
                    + "Ex.: 'Holes\\.AddSync', '^Occurrences\\.' (membros de um tipo), '^FeaturePropertyConstants\\.' (valores de um enum), 'igQueryCylinder'. "
                    + "Sem assinatura que sirva, procura nas descrições, que estão em inglês. Funciona também com o Solid Edge fechado.",
                InputSchema = Schema.Object("pattern!", Schema.Str("Expressão regular (sem diferenciar maiúsculas)"),
                                            "max", Schema.Int("Máximo de linhas (padrão 80)")),
                Handler = ApiSearch
            };
            yield return new ToolDef
            {
                Name = "se_hole_table",
                Title = "Tabela de furos/roscas do SE",
                Description = "Lê os dados de furação instalados com o Solid Edge (HOLES.TXT e a pasta de bancos .xlsx por norma), localizados via Application.GetGlobalParameter. Dá as STRINGS exatas que a API aceita (ex.: tipo de rosca 'M6', não 'M6x1').",
                InputSchema = Schema.Object("filter", Schema.Str("Texto a procurar nas linhas (ex.: 'M8')"),
                                            "max", Schema.Int("Máximo de linhas (padrão 60)")),
                Handler = HoleTable
            };
        }

        // ------------------------------------------------------------------

        private static object Inspect(Dictionary<string, object> a)
        {
            var path = Json.Str(a, "path", "app");
            bool values = Json.Bool(a, "values", true);
            int preview = Json.Int(a, "collectionPreview", 5);
            var filter = Json.Str(a, "filter");
            var re = string.IsNullOrEmpty(filter) ? null : new System.Text.RegularExpressions.Regex(filter, System.Text.RegularExpressions.RegexOptions.IgnoreCase);

            var trail = new List<string>();
            var obj = PathResolver.Resolve(path, trail);
            if (obj == null) return new Dictionary<string, object> { { "path", path }, { "value", null }, { "trail", trail } };
            if (!System.Runtime.InteropServices.Marshal.IsComObject(obj))
                return new Dictionary<string, object> { { "path", path }, { "value", Values.ToJson(obj) }, { "note", "Não é objeto COM." } };

            var r = new Dictionary<string, object>
            {
                { "path", path },
                { "handle", Handles.Register(obj) },
                { "comType", TypeInfoReader.TypeName(obj) },
                { "typeLibrary", TypeInfoReader.LibName(obj) },
            };

            var members = TypeInfoReader.Members(obj);
            if (members.Count == 0) r["note"] = "Sem type info via IDispatch — tente se_call direto ou inspecione o .Object/.Parent.";

            var props = new Dictionary<string, object>();
            var sigs = new List<string>();
            foreach (var m in members.OrderBy(m => m.Name))
            {
                if (re != null && !re.IsMatch(m.Name)) continue;
                sigs.Add(m.Signature);
                if (!values || m.Kind != "get" || m.ParamCount != 0) continue;
                if (NavMembers.Contains(m.Name)) { props[m.Name] = "(navegação — não expandido)"; continue; }
                try { props[m.Name] = Values.ToJson(Se.Get(obj, m.Name), 50); }
                catch (Exception ex) { props[m.Name] = "!! " + ComErrors.Describe(ex); }
            }
            if (values) r["values"] = props;
            if (Json.Bool(a, "members", true)) r["members"] = sigs;

            // coleção?
            var count = Se.TryGet(obj, "Count");
            if (count != null && members.Any(m => m.Name == "Item"))
            {
                var items = new List<object>();
                foreach (var it in Se.Items(obj, preview))
                {
                    var d = new Dictionary<string, object> { { "handle", Handles.Register(it) }, { "comType", TypeInfoReader.TypeName(it) } };
                    var nm = Se.SafeStr(Se.TryGet(it, "Name")); if (nm != null) d["name"] = nm;
                    items.Add(d);
                }
                r["collection"] = new Dictionary<string, object> { { "count", Values.ToJson(count) }, { "firstItems", items } };
            }
            r["trail"] = trail;

            // objeto de biblioteca que não é da instalação do SE: entra no arquivo da API, se ele já existe
            try
            {
                var api = ApiLibrary.PathFor(Se.SafeStr(Se.TryGet(Se.App(), "Version")));
                if (ApiLibrary.IsCurrentFormat(api))
                {
                    var added = TypeInfoReader.HarvestTypeLibs(new[] { obj }, api);
                    if (added.Count > 0) r["apiDumpAdded"] = added;
                }
            }
            catch (Exception ex) { Log.Warn("harvest: " + ex.Message); }
            return r;
        }

        private static object Get(Dictionary<string, object> a)
        {
            var path = Json.Str(a, "path", "app");
            var trail = new List<string>();
            var v = PathResolver.Resolve(path, trail);
            var r = new Dictionary<string, object> { { "path", path }, { "value", Values.ToJson(v) }, { "trail", trail } };
            if (v != null && System.Runtime.InteropServices.Marshal.IsComObject(v))
            {
                var st = Se.Status(v);
                if (st != null) r["status"] = Se.StatusName(st);
            }
            return r;
        }

        /// <summary>O que uma chamada devolveu, ainda sem virar texto.</summary>
        internal sealed class Outcome
        {
            public object Returned;
            public object[] Args;
            public bool[] ByRef;
            public List<string> Notes = new List<string>();

            public Dictionary<string, object> Outs()
            {
                var outs = new Dictionary<string, object>();
                for (int i = 0; i < Args.Length; i++) if (ByRef[i]) outs[i.ToString(CultureInfo.InvariantCulture)] = Values.ToJson(Args[i]);
                return outs;
            }
        }

        internal static string KindOf(Dictionary<string, object> a) { return (Json.Str(a, "kind", "method") ?? "method").ToLowerInvariant(); }
        internal static bool IsKind(string kind) { return kind == "put" || kind == "get" || kind == "method"; }

        /// <summary>O que se pede à trava antes da chamada; null = a chamada só lê, pelo nome.</summary>
        internal static string WriteReason(string kind, string member)
        {
            if (kind == "put") return "gravar a propriedade '" + member + "'";
            if (kind == "method" && !ReadGuard.ReadsByName(member)) return "o método '" + member + "' (só Get*/Is*/Has*/Convert*/Find*/Item são de leitura); chamá-lo";
            return null;
        }

        /// <summary>Uma chamada, com a trava: a mesma para o se_call e para cada operação do lote.</summary>
        internal static Outcome Invoke(string targetPath, string member, string kind, object[] jsonArgs)
        {
            if (string.IsNullOrEmpty(member)) throw new SeToolException("Informe 'member'.");
            if (!IsKind(kind)) throw new SeToolException("kind deve ser method, get ou put.");
            // A trava vem antes de tudo, inclusive do caminho do alvo.
            var writes = WriteReason(kind, member);
            if (writes != null) WriteGate.Demand(writes);

            var o = new Outcome();
            var notes = o.Notes;
            var args = o.Args = ArgBuilder.Build(jsonArgs, out o.ByRef, notes);
            var target = PathResolver.Resolve(targetPath, null);

            BindingFlags flags = kind == "put" ? BindingFlags.SetProperty
                               : kind == "get" ? BindingFlags.GetProperty
                               : BindingFlags.InvokeMethod;
            if (kind == "get") ReadGuard.Check(target, member);

            try
            {
                Log.Info("se_call " + targetPath + "." + member + " [" + kind + "] args=" + args.Length);
                o.Returned = Se.Invoke(target, member, flags, args, o.ByRef);
                return o;
            }
            catch (Exception ex)
            {
                var sigs = TypeInfoReader.Members(target).Where(m => m.Name.Equals(member, StringComparison.OrdinalIgnoreCase)).Select(m => m.Signature).ToList();
                var msg = ComErrors.Describe(ex);
                if (sigs.Count > 0) msg += " | assinatura real: " + string.Join(" || ", sigs);
                else msg += " | '" + member + "' NÃO está na type info de " + (TypeInfoReader.TypeName(target) ?? "?") + " — confira com se_inspect.";
                if (notes.Count > 0) msg += " | notas: " + string.Join("; ", notes);
                throw new SeToolException(msg);
            }
        }

        private static object Call(Dictionary<string, object> a)
        {
            var targetPath = Json.Str(a, "target");
            var member = Json.Str(a, "member");
            var kind = KindOf(a);
            var o = Invoke(targetPath, member, kind, Json.Arr(a, "args"));
            var ret = o.Returned;
            var notes = o.Notes;

            var r = new Dictionary<string, object>
            {
                { "target", targetPath }, { "member", member }, { "kind", kind },
                { "returned", Values.ToJson(ret) }
            };
            var outs = o.Outs();
            if (outs.Count > 0) r["outArgs"] = outs;
            if (ret != null && System.Runtime.InteropServices.Marshal.IsComObject(ret))
            {
                var st = Se.Status(ret);
                if (st != null)
                {
                    r["status"] = Se.StatusName(st);
                    if (st == Se.IgFeatureFailed)
                        r["warning"] = "A feature foi criada com FALHA e continua na árvore (o SE não desfaz). Delete-a (se_call <handle> Delete) antes de tentar de novo.";
                }
            }
            if (notes.Count > 0) r["notes"] = notes;
            return r;
        }

        private static object ApiDump()
        {
            var app = Se.App();
            var path = ApiLibrary.PathFor(Se.SafeStr(Se.TryGet(app, "Version")));
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var dir = ApiLibrary.ProgramDir(Se.PidOf(app));
            var r = new Dictionary<string, object> { { "file", path }, { "programFolder", dir } };
            if (dir != null)
            {
                var failed = ApiLibrary.Build(path, ApiLibrary.Files(dir));
                if (failed.Count > 0) r["unreadable"] = failed;
            }
            else
            {
                r["warning"] = "Pasta Program do Solid Edge não encontrada: o arquivo só tem as bibliotecas que o documento aberto alcança. "
                    + "Um membro que não aparece pode existir; confira com se_inspect.";
                TypeInfoReader.HarvestTypeLibs(LiveSeeds(app), path);
            }
            r["libraries"] = File.ReadLines(path).Select(l => TypeInfoReader.LibHeader.Match(l)).Where(m => m.Success).Select(m => m.Groups[1].Value).ToList();
            r["seconds"] = Math.Round(clock.Elapsed.TotalSeconds, 1);
            return r;
        }

        /// <summary>Objetos do documento aberto, um de cada biblioteca que se alcança por eles.</summary>
        private static List<object> LiveSeeds(object app)
        {
            var seeds = new List<object> { app };
            Action<string, object> add = (label, o) => { if (o != null) seeds.Add(o); };

            object doc = null;
            try { doc = Se.Get(app, "ActiveDocument"); } catch { }
            if (doc != null)
            {
                add("doc", doc);
                add("doc.SelectSet", Se.TryGet(doc, "SelectSet"));
                if (Seh.IsAssembly(doc))
                {
                    var occs = Se.TryGet(doc, "Occurrences");
                    add("doc.Occurrences", occs);
                    add("doc.Occurrences.Item(1)", Se.Items(occs, 1).FirstOrDefault());
                    add("doc.Relations3d", Se.TryGet(doc, "Relations3d"));
                }
                else
                {
                    var models = Se.TryGet(doc, "Models");
                    add("doc.Models", models);
                    var m1 = Se.Items(models, 1).FirstOrDefault();
                    add("Models.Item(1)", m1);
                    var body = Se.TryGet(m1, "Body");
                    add("Body", body);
                    var face = Se.Items(Se.TryMember(body, "Faces", 1), 1).FirstOrDefault();
                    add("Face", face);
                    add("Face.Geometry", Se.TryGet(face, "Geometry"));
                    add("Edge", Se.Items(Se.TryMember(body, "Edges", 1), 1).FirstOrDefault());
                    add("doc.RefPlanes", Se.TryGet(doc, "RefPlanes"));
                    add("doc.Constructions", Se.TryGet(doc, "Constructions"));
                    add("doc.ProfileSets", Se.TryGet(doc, "ProfileSets"));
                    add("doc.HoleDataCollection", Se.TryGet(doc, "HoleDataCollection"));
                }
                foreach (var s in Se.Items(Se.TryGet(doc, "SelectSet"), 5)) add("seleção", s);
            }
            return seeds;
        }

        private static object ApiSearch(Dictionary<string, object> a)
        {
            var pattern = Json.Str(a, "pattern");
            if (string.IsNullOrEmpty(pattern)) throw new SeToolException("Informe 'pattern'.");
            int max = Math.Max(1, Json.Int(a, "max", 80));
            object app;
            try { app = Se.App(); }
            catch (SeToolException ex) { return SearchOffline(pattern, max, ex); }
            var path = ApiLibrary.PathFor(Se.SafeStr(Se.TryGet(app, "Version")));
            object generated = null;
            if (!ApiLibrary.IsComplete(path)) generated = ApiDump();
            return SearchResult(path, pattern, max, generated);
        }

        /// <summary>Sem Solid Edge ao alcance: a busca só lê um arquivo, e a instalação basta para achá-lo ou gerá-lo.</summary>
        private static object SearchOffline(string pattern, int max, SeToolException notReached)
        {
            var dir = ApiLibrary.ProgramDir(0);
            var exe = dir == null ? null : FileVersionInfo.GetVersionInfo(Path.Combine(dir, "Edge.exe"));
            var path = ApiLibrary.Newest(Config.DataDir, exe == null ? 0 : exe.FileMajorPart);
            if (path == null)
            {
                if (dir == null) throw notReached;
                path = ApiLibrary.PathFor(exe.FileVersion);
                ApiLibrary.Build(path, ApiLibrary.Files(dir));
            }
            var r = SearchResult(path, pattern, max, null);
            r["semSolidEdge"] = "Nenhum Solid Edge ao alcance: a resposta vem do arquivo da API gerado em " + File.GetLastWriteTime(path).ToString("dd/MM/yyyy")
                + ". Se o Solid Edge foi atualizado depois disso, repita com ele aberto.";
            return r;
        }

        internal static Dictionary<string, object> SearchResult(string path, string pattern, int max, object generated)
        {
            bool byHelp;
            var hits = ApiLibrary.Search(path, pattern, out byHelp);
            var shown = hits.Take(max).ToList();
            var r = new Dictionary<string, object> { { "file", path }, { "pattern", pattern }, { "total", hits.Count }, { "hits", shown.Select(h => h.ToString()).ToList() } };
            if (hits.Count > shown.Count) r["limit"] = "Mostrando " + shown.Count + " de " + hits.Count + ": refine o padrão.";
            if (byHelp) r["tip"] = "Nenhuma assinatura serve; estes foram achados pela descrição.";
            if (hits.Count == 0)
                r["tip"] = ApiLibrary.IsComplete(path)
                    ? "Nada em toda a API desta instalação: um membro com esse nome não existe aqui. Tente parte do nome, ou veja o objeto vivo com se_inspect."
                    : "Sem resultado, mas o arquivo está incompleto (ver 'dumpGenerated'): confira com se_inspect.";
            var notes = SkillGuide.Embedded.Notes(shown.Select(h => h.Member).Where(m => m != null).Distinct().Take(20));
            if (notes.Count > 0) r["notas"] = notes;
            if (generated != null) r["dumpGenerated"] = generated;
            return r;
        }

        private static object HoleTable(Dictionary<string, object> a)
        {
            var filter = Json.Str(a, "filter");
            int max = Json.Int(a, "max", 60);
            var app = Se.App();
            var r = new Dictionary<string, object>();

            string holesTxt = GlobalParam(app, 61);   // seApplicationGlobalHoleSizeFile
            string holesDir = GlobalParam(app, 498);  // seApplicationGlobalHolesDatabaseFolder
            r["holesTxt"] = holesTxt;
            r["holesDatabaseFolder"] = holesDir;

            if (!string.IsNullOrEmpty(holesDir) && Directory.Exists(holesDir))
                r["standards"] = Directory.GetFiles(holesDir, "*.xlsx").Select(f => Path.GetFileNameWithoutExtension(f)).ToList();

            if (!string.IsNullOrEmpty(holesTxt) && File.Exists(holesTxt))
            {
                var lines = File.ReadAllLines(holesTxt, System.Text.Encoding.Default)
                    .Where(l => l.Trim().Length > 0 && (string.IsNullOrEmpty(filter) || l.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0))
                    .Take(max).ToList();
                r["holesTxtLines"] = lines;
                r["holesTxtColumns"] = "Ø nominal; Ø menor interno; Ø menor externo; TIPO DE ROSCA (string exata p/ ThreadDataByDescription); família — sem passo";
            }
            else r["note"] = "HOLES.TXT não localizado pelo GetGlobalParameter.";
            r["reminder"] = "Furo roscado: HoleType=33 (igRegularHole) + TreatmentType=37 (igTappedHole) + IgnoreSavedDefaultValues=true; Standard = nome do .xlsx, SubType='Standard Thread', Size='M6'.";
            return r;
        }

        private static string GlobalParam(object app, int param)
        {
            try
            {
                var args = new object[] { param, "" };
                Se.Invoke(app, "GetGlobalParameter", BindingFlags.InvokeMethod, args, new[] { false, true });
                return Se.SafeStr(args[1]);
            }
            catch (Exception ex)
            {
                Log.Warn("GetGlobalParameter(" + param + "): " + ComErrors.Describe(ex));
                return null;
            }
        }
    }
}
