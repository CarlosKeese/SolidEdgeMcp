using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SolidEdgeMcp.Com;

namespace SolidEdgeMcp.Tools
{
    internal static class Registry
    {
        public static IEnumerable<ToolDef> All()
        {
            return ReadTools.Defs()
                .Concat(ExploreTools.Defs())
                .Concat(BatchTool.Defs())
                .Concat(AssemblyTools.Defs())
                .Concat(ClearanceTool.Defs())
                .Concat(ScreenshotTool.Defs())
                .Concat(WriteTools.Defs())
                .Concat(SkillGuide.Defs());
        }
    }

    internal static class Seh
    {
        /// <summary>GNTTypePropertyConstants — lido de .Geometry.Type (NUNCA de Face.Type, que é sempre igFace).</summary>
        public static readonly Dictionary<long, string> Gnt = new Dictionary<long, string>
        {
            { 167551091, "igBody" }, { 167551075, "igFace" }, { 167551093, "igEdge" }, { 167551101, "igVertex" },
            { -1909484335, "igPlane" }, { -114972029, "igCylinder" }, { -114972031, "igCone" },
            { -114972027, "igSphere" }, { -114972025, "igTorus" }, { 1465959633, "igBSplineSurface" },
            { 167551105, "igCircle" }, { 167551107, "igEllipse" }, { 167551109, "igLine" }, { 167551103, "igBSplineCurve" },
        };

        /// <summary>FeatureTopologyQueryTypeConstants — para INDEXAR Body.Faces[...]</summary>
        public static readonly KeyValuePair<int, string>[] FaceQueries =
        {
            new KeyValuePair<int, string>(1, "all"),
            new KeyValuePair<int, string>(6, "plane"),
            new KeyValuePair<int, string>(10, "cylinder"),
            new KeyValuePair<int, string>(7, "cone"),
            new KeyValuePair<int, string>(8, "torus"),
            new KeyValuePair<int, string>(9, "sphere"),
        };

        public static string GeomTypeName(object topo)
        {
            var g = Se.TryGet(topo, "Geometry");
            if (g == null) return null;
            var t = Se.TryGet(g, "Type");
            if (t == null) return TypeInfoReader.TypeName(g);
            long v;
            try { v = Convert.ToInt64(t); } catch { return t.ToString(); }
            string n;
            return Gnt.TryGetValue(v, out n) ? n : v.ToString();
        }

        public static string DocKind(object doc)
        {
            var full = Se.SafeStr(Se.TryGet(doc, "FullName")) ?? Se.SafeStr(Se.TryGet(doc, "Name")) ?? "";
            switch (Path.GetExtension(full).ToLowerInvariant())
            {
                case ".par": return "peça (.par)";
                case ".asm": return "montagem (.asm)";
                case ".psm": return "chapa (.psm)";
                case ".dft": return "desenho (.dft)";
                case ".pwd": return "soldagem (.pwd)";
            }
            var type = Se.ToInt(Se.TryGet(doc, "Type"), -1);
            if (type == 1) return "peça";
            if (type == 3) return "montagem";
            return "tipo " + type;
        }

        public static bool IsAssembly(object doc)
        {
            return Se.ToInt(Se.TryGet(doc, "Type"), -1) == 3 || DocKind(doc).StartsWith("montagem");
        }

        public static string ModelingModeName(object doc)
        {
            var m = Se.TryGet(doc, "ModelingMode");
            if (m == null) return null;
            var v = Se.ToInt(m, 0);
            return v == 1 ? "síncrono (1)" : v == 2 ? "ordenado (2)" : v.ToString();
        }

        public static Dictionary<string, object> DocSummary(object doc)
        {
            var d = new Dictionary<string, object>
            {
                { "name", Se.SafeStr(Se.TryGet(doc, "Name")) },
                { "fullName", Se.SafeStr(Se.TryGet(doc, "FullName")) },
                { "kind", DocKind(doc) },
                { "type", Se.ToInt(Se.TryGet(doc, "Type"), -1) },
            };
            var mm = ModelingModeName(doc);
            if (mm != null) d["modelingMode"] = mm;
            var ro = Se.TryGet(doc, "ReadOnly"); if (ro != null) d["readOnly"] = ro;
            var dirty = Se.TryGet(doc, "Dirty"); if (dirty != null) d["unsavedChanges"] = dirty;
            return d;
        }

        public static object RequirePart(out object doc)
        {
            doc = Se.ActiveDocument();
            if (IsAssembly(doc))
                throw new SeToolException("O documento ativo é uma MONTAGEM. Use se_assembly_occurrences, ou abra/ative a peça.");
            var models = Se.TryGet(doc, "Models");
            if (models == null) throw new SeToolException("O documento ativo (" + DocKind(doc) + ") não expõe Models.");
            return models;
        }
    }
}
