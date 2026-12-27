using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using SolidEdgeMcp.Com;

namespace SolidEdgeMcp.Tools
{
    /// <summary>
    /// Ferramentas que criam/gravam. Política da skill: nunca mexer no ModelingMode do documento do
    /// usuário e nunca "tentar o outro modo" como fallback. Aqui só se cria documento NOVO ou se grava cópia.
    /// </summary>
    internal static class WriteTools
    {
        public static IEnumerable<ToolDef> Defs()
        {
            yield return new ToolDef
            {
                Name = "se_new_block",
                Checked = true,
                Additive = true,
                Title = "Nova peça: bloco ou cilindro",
                Description = "Cria uma PEÇA NOVA (não salva) com um bloco retangular centrado na origem ou um cilindro, pela receita validada esboço+extrusão (ProfileSets → Lines2d/Circles2d → End(1) → AddFiniteExtrudedProtrusion com Profile[] tipado). Ideal para blank de postiço/eletrodo ou peça de teste. Mede o corpo no fim.",
                Writes = true,
                InputSchema = Schema.Object("shape!", Schema.Enum("rect = bloco | cyl = cilindro", "rect", "cyl"),
                                            "width_mm", Schema.Num("Largura X (rect)"),
                                            "length_mm", Schema.Num("Comprimento Y (rect)"),
                                            "diameter_mm", Schema.Num("Diâmetro (cyl)"),
                                            "height_mm!", Schema.Num("Altura Z da extrusão")),
                Handler = NewBlock
            };
            yield return new ToolDef
            {
                Name = "se_save_copy_as",
                Title = "Salvar cópia",
                Description = "Grava uma CÓPIA do documento ativo com SaveCopyAs (o documento aberto continua o mesmo — diferente de SaveAs, que renomearia a peça dentro da montagem). A extensão define o formato (.par/.asm/.stp/.x_t/.igs/.stl...; exportação por extensão não validada em campo).",
                Writes = true,
                InputSchema = Schema.Object("path!", Schema.Str("Caminho completo do arquivo de destino no Windows"),
                                            "overwrite", Schema.Bool("Sobrescrever se existir (padrão false)")),
                Handler = SaveCopy
            };
        }

        private static object NewBlock(Dictionary<string, object> a)
        {
            var shape = Json.Str(a, "shape", "rect");
            var h = Json.Num(a, "height_mm");
            if (h == null || h <= 0) throw new SeToolException("height_mm deve ser > 0.");
            double w = 0, l = 0, dia = 0;
            if (shape == "rect")
            {
                w = Json.Num(a, "width_mm") ?? 0; l = Json.Num(a, "length_mm") ?? 0;
                if (w <= 0 || l <= 0) throw new SeToolException("Para rect informe width_mm e length_mm > 0.");
            }
            else
            {
                dia = Json.Num(a, "diameter_mm") ?? 0;
                if (dia <= 0) throw new SeToolException("Para cyl informe diameter_mm > 0.");
            }

            var log = new List<string>();
            var app = Se.App();
            var docs = Se.Get(app, "Documents");
            var doc = Se.Call(docs, "Add", "SolidEdge.PartDocument");
            if (doc == null) throw new SeToolException("Documents.Add devolveu nulo.");
            try { Se.Call(app, "DoIdle"); } catch { }
            var mode = Se.ToInt(Se.TryGet(doc, "ModelingMode"), 0);
            log.Add("Nova peça: " + Se.SafeStr(Se.TryGet(doc, "Name")) + ", ModelingMode=" + mode);

            var psets = Se.Get(doc, "ProfileSets");
            int psBefore = Se.ToInt(Se.TryGet(psets, "Count"), -1);
            var ps = Se.Call(psets, "Add");
            var plane = Se.Member(Se.Get(doc, "RefPlanes"), "Item", 1);
            var profiles = Se.Get(ps, "Profiles");
            var profile = Se.Call(profiles, "Add", plane);

            if (shape == "rect")
            {
                double x = w / 2000.0, y = l / 2000.0; // mm → m, metade
                var lines = Se.Get(profile, "Lines2d");
                Se.Call(lines, "AddBy2Points", -x, -y, x, -y);
                Se.Call(lines, "AddBy2Points", x, -y, x, y);
                Se.Call(lines, "AddBy2Points", x, y, -x, y);
                Se.Call(lines, "AddBy2Points", -x, y, -x, -y);
                log.Add("Retângulo " + w + " × " + l + " mm centrado na origem (plano RefPlanes.Item(1))");
            }
            else
            {
                Se.Call(Se.Get(profile, "Circles2d"), "AddByCenterRadius", 0.0, 0.0, dia / 2000.0);
                log.Add("Círculo Ø" + dia + " mm na origem");
            }
            var endStatus = Se.Call(profile, "End", 1);
            log.Add("Profile.End(1) = " + Se.SafeStr(endStatus) + " (diagnóstico; 0 = válido)");

            var notes = new List<string>();
            object profileArray = MakeTypedArray("SolidEdgePart.Profile", profile, notes);
            log.AddRange(notes);
            var models = Se.Get(doc, "Models");
            object model;
            try
            {
                model = Se.Call(models, "AddFiniteExtrudedProtrusion", 1, profileArray, 2, h.Value / 1000.0);
            }
            catch (Exception ex)
            {
                throw new SeToolException("AddFiniteExtrudedProtrusion falhou: " + ComErrors.Describe(ex) + " | log: " + string.Join(" / ", log));
            }

            // provar pelo resultado, não pelo retorno não-nulo
            var body = Se.TryGet(model, "Body");
            string route;
            var box = Se.RangeMm(body, true, out route);
            int faces = Se.ToInt(Se.TryGet(Se.TryMember(body, "Faces", 1), "Count"), 0);
            log.Add("Corpo: " + faces + " faces");

            if (mode == 1)
            {
                // síncrono: o esboço ordenado ficaria órfão e indeletável pelo usuário.
                // Live 2026-09-30: Delete() no proxy guardado do ProfileSet NÃO remove (sem erro);
                // pela coleção, re-buscada depois da feature, remove. Verificar pela contagem.
                var sets = Se.Get(doc, "ProfileSets");
                int n = Se.ToInt(Se.TryGet(sets, "Count"), 0);
                for (int i = n; i > Math.Max(psBefore, 0); i--)
                {
                    try { Se.Call(Se.Member(sets, "Item", i), "Delete"); }
                    catch (Exception ex) { log.Add("ProfileSets.Item(" + i + ").Delete: " + ComErrors.Describe(ex)); }
                }
                int psAfter = Se.ToInt(Se.TryGet(Se.Get(doc, "ProfileSets"), "Count"), -1);
                log.Add(psAfter <= Math.Max(psBefore, 0) ? "Esboço auxiliar removido (ProfileSets " + psAfter + ")" : "ATENÇÃO: esboço auxiliar NÃO saiu (ProfileSets " + psAfter + ")");
            }
            else log.Add("Documento ordenado: o esboço pertence à feature e foi mantido.");

            return new Dictionary<string, object>
            {
                { "document", Seh.DocSummary(doc) },
                { "documentHandle", Handles.Register(doc) },
                { "ok", faces > 0 },
                { "bodyFaces", faces },
                { "boundingBox", Se.RangeJson(box, route) },
                { "log", log },
                { "note", "Documento NÃO salvo. Use se_save_copy_as ou salve no SE." }
            };
        }

        internal static object MakeTypedArray(string typeName, object item, List<string> notes)
        {
            var t = InteropTypes.Resolve(typeName);
            if (t != null)
            {
                var arr = Array.CreateInstance(t, 1);
                arr.SetValue(item, 0);
                notes.Add(typeName + "[] via Interop.SolidEdge");
                return arr;
            }
            notes.Add(typeName + "[] indisponível (sem Interop.SolidEdge.dll) — usando DispatchWrapper[] (rota não validada)");
            return new[] { new System.Runtime.InteropServices.DispatchWrapper(item) };
        }

        private static object SaveCopy(Dictionary<string, object> a)
        {
            var path = Json.Str(a, "path");
            bool overwrite = Json.Bool(a, "overwrite", false);
            if (string.IsNullOrEmpty(path) || !Path.IsPathRooted(path)) throw new SeToolException("Informe um caminho absoluto em 'path'.");
            var doc = Se.ActiveDocument();
            var full = Se.SafeStr(Se.TryGet(doc, "FullName"));
            if (!string.IsNullOrEmpty(full) && string.Equals(Path.GetFullPath(full), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase))
                throw new SeToolException("O destino é o próprio arquivo do documento. Escolha outro caminho.");
            if (File.Exists(path) && !overwrite) throw new SeToolException("Já existe '" + path + "'. Passe overwrite=true para sobrescrever.");
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) throw new SeToolException("A pasta '" + dir + "' não existe.");

            Se.Call(doc, "SaveCopyAs", path);
            var fi = new FileInfo(path);
            return new Dictionary<string, object>
            {
                { "source", full },
                { "saved", fi.Exists },
                { "path", path },
                { "bytes", fi.Exists ? (object)fi.Length : null }
            };
        }
    }
}
