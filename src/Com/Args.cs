using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace SolidEdgeMcp.Com
{
    /// <summary>
    /// Localiza o Interop.SolidEdge.dll (PIA) para criar arrays TIPADOS — Face[], Profile[], Body[] —
    /// que marshalam como SAFEARRAY(IDispatch). object[] vira SAFEARRAY(VARIANT) e dá DISP_E_TYPEMISMATCH.
    /// O PIA só é usado para isso; todo o resto continua late-bound.
    /// </summary>
    internal static class InteropTypes
    {
        private static Assembly _asm;
        private static bool _tried;
        public static string LoadedFrom;

        public static Assembly Assembly
        {
            get
            {
                if (_tried) return _asm;
                _tried = true;
                foreach (var p in Candidates())
                {
                    try
                    {
                        if (!File.Exists(p)) continue;
                        _asm = Assembly.LoadFrom(p);
                        LoadedFrom = p;
                        Log.Info("Interop.SolidEdge carregado de " + p);
                        break;
                    }
                    catch (Exception ex) { Log.Warn("Falha ao carregar " + p + ": " + ex.Message); }
                }
                if (_asm == null) Log.Warn("Interop.SolidEdge.dll não encontrado — arrays tipados usarão DispatchWrapper[] (rota não validada em campo).");
                return _asm;
            }
        }

        private static IEnumerable<string> Candidates()
        {
            if (!string.IsNullOrEmpty(Config.InteropPath))
            {
                if (Directory.Exists(Config.InteropPath)) yield return Path.Combine(Config.InteropPath, "Interop.SolidEdge.dll");
                else yield return Config.InteropPath;
            }
            var exeDir = Path.GetDirectoryName(typeof(InteropTypes).Assembly.Location) ?? ".";
            yield return Path.Combine(exeDir, "Interop.SolidEdge.dll");
            yield return Path.Combine(exeDir, "lib", "Interop.SolidEdge.dll");

            // cache NuGet do usuário (projetos AutoEDM & cia. já baixaram o pacote)
            var home = Environment.GetEnvironmentVariable("USERPROFILE") ?? Environment.GetEnvironmentVariable("HOME");
            if (string.IsNullOrEmpty(home)) yield break;
            var pkgRoot = Path.Combine(home, ".nuget", "packages", "interop.solidedge");
            if (!Directory.Exists(pkgRoot)) yield break;
            string[] found;
            try { found = Directory.GetFiles(pkgRoot, "Interop.SolidEdge.dll", SearchOption.AllDirectories); }
            catch { yield break; }
            foreach (var f in found.OrderByDescending(f => f, StringComparer.OrdinalIgnoreCase)) yield return f;
        }

        public static Type Resolve(string typeName)
        {
            var asm = Assembly;
            if (asm == null) return null;
            var t = asm.GetType(typeName, false, true);
            if (t == null && !typeName.Contains("."))
            {
                foreach (var ns in new[] { "SolidEdgeGeometry", "SolidEdgePart", "SolidEdgeFramework", "SolidEdgeAssembly", "SolidEdgeDraft" })
                {
                    t = asm.GetType(ns + "." + typeName, false, true);
                    if (t != null) break;
                }
            }
            return t;
        }
    }

    /// <summary>
    /// Converte argumentos JSON em argumentos COM.
    /// Formas aceitas (para cada argumento):
    ///   12 → int  | 0.02 → double | "texto" → BSTR | true/false → bool | "@h5" → objeto do handle h5
    ///   {"$handle":"h5"}                         objeto COM
    ///   {"$path":"doc.RefPlanes.Item(1)"}       objeto obtido por caminho (sem precisar de se_get antes)
    ///   {"$int":2} {"$double":1} {"$short":1}    força o tipo
    ///   {"$missing":true}                        parâmetro [opt] omitido (Type.Missing)
    ///   {"$nullDispatch":true}                   IDispatch nulo (DispatchWrapper(null)) — NÃO use null cru
    ///   {"$array":"SolidEdgePart.Profile","items":["@h3"]}   SAFEARRAY(IDispatch) tipado
    ///   {"$dispatch":["@h3",null]}               SAFEARRAY(IDispatch) sem tipo: objetos de tipos diferentes e nulos
    ///   {"$list":[0,{"$doubleArray":[0.01,0]}]}  SAFEARRAY(VARIANT): cada item em qualquer forma desta lista, menos $out e $ref
    ///   {"$doubleArray":[0,0,0]} {"$intArray":[1,2]}          SAFEARRAY de valores
    ///   {"$out":"double[]","size":3}             parâmetro [out]/[in,out] by-ref (também "double","int","bool","string","object","string[]","SolidEdgeGeometry.Face[]")
    ///   {"$out":"dispatch"}                      [out] IDispatch*: um objeto COM volta como handle. "object" é só para VARIANT*
    ///   {"$ref":&lt;qualquer forma acima&gt;}          passa by-ref com valor de entrada
    /// </summary>
    internal static class ArgBuilder
    {
        /// <summary>Item do tipo errado em $array vira erro, em vez de ser ignorado com uma nota. Ligado durante um lote, onde ninguém lê a nota a tempo.</summary>
        internal static bool Strict;

        public static object[] Build(object[] json, out bool[] byRef, List<string> notes)
        {
            json = json ?? new object[0];
            var args = new object[json.Length];
            byRef = new bool[json.Length];
            for (int i = 0; i < json.Length; i++)
                args[i] = One(json[i], ref byRef[i], notes, i);
            return args;
        }

        private static object One(object j, ref bool byRef, List<string> notes, int idx)
        {
            if (j == null) return null;
            if (j is string)
            {
                var s = (string)j;
                if (s.StartsWith("@") && Handles.IsRef(s)) return Handles.Resolve(s);
                return s;
            }
            if (j is bool) return j;
            if (j is int) return j;
            if (j is long) { var l = (long)j; return l >= int.MinValue && l <= int.MaxValue ? (object)(int)l : (double)l; }
            if (j is decimal) return Convert.ToDouble(j, CultureInfo.InvariantCulture);
            if (j is double) return j;

            var d = j as Dictionary<string, object>;
            if (d == null) throw new SeToolException("Argumento " + idx + " em formato não suportado: " + Json.Serialize(j));

            object v;
            if (d.TryGetValue("$handle", out v)) return Handles.Resolve(Convert.ToString(v));
            if (d.TryGetValue("$path", out v))
            {
                var o = PathResolver.Resolve(Convert.ToString(v), null);
                notes.Add("$path " + v + " → " + (TypeInfoReader.TypeName(o) ?? (o == null ? "null" : o.GetType().Name)));
                return o;
            }
            if (d.TryGetValue("$int", out v)) return Convert.ToInt32(v, CultureInfo.InvariantCulture);
            if (d.TryGetValue("$short", out v)) return Convert.ToInt16(v, CultureInfo.InvariantCulture);
            if (d.TryGetValue("$double", out v)) return Convert.ToDouble(v, CultureInfo.InvariantCulture);
            if (d.TryGetValue("$bool", out v)) return Convert.ToBoolean(v, CultureInfo.InvariantCulture);
            if (d.TryGetValue("$string", out v)) return Convert.ToString(v, CultureInfo.InvariantCulture);
            if (d.ContainsKey("$missing")) return Type.Missing;
            if (d.ContainsKey("$nullDispatch")) return new DispatchWrapper(null);
            if (d.TryGetValue("$doubleArray", out v)) return ToList(v).Select(x => Convert.ToDouble(x, CultureInfo.InvariantCulture)).ToArray();
            if (d.TryGetValue("$intArray", out v)) return ToList(v).Select(x => Convert.ToInt32(x, CultureInfo.InvariantCulture)).ToArray();
            if (d.TryGetValue("$dispatch", out v)) return ToList(v).Select((x, i) => DispatchItem(x, notes, idx, i)).ToArray();
            if (d.TryGetValue("$list", out v)) return ToList(v).Select((x, i) => ListItem(x, notes, idx, i)).ToArray();
            if (d.TryGetValue("$array", out v))
                return TypedArray(Convert.ToString(v), ToList(d.ContainsKey("items") ? d["items"] : null), notes);
            if (d.TryGetValue("$out", out v))
            {
                byRef = true;
                int size = d.ContainsKey("size") ? Convert.ToInt32(d["size"], CultureInfo.InvariantCulture) : 0;
                return OutPlaceholder(Convert.ToString(v), size, notes);
            }
            if (d.TryGetValue("$ref", out v))
            {
                byRef = true;
                bool dummy = false;
                return One(v, ref dummy, notes, idx);
            }
            throw new SeToolException("Argumento " + idx + ": objeto sem chave reconhecida ($handle, $path, $int, $double, $missing, $nullDispatch, $array, $dispatch, $list, $out, $ref...).");
        }

        /// <summary>Item de $list. By-ref só existe para o argumento inteiro: dentro da lista, $out e $ref não teriam para onde voltar.</summary>
        private static object ListItem(object x, List<string> notes, int idx, int item)
        {
            bool byRef = false;
            var v = One(x, ref byRef, notes, idx);
            if (byRef) throw new SeToolException("Argumento " + idx + ", item " + item + ": $out e $ref não valem dentro de $list. Use {\"$ref\":{\"$list\":[...]}} no argumento inteiro.");
            return v;
        }

        /// <summary>Item de $dispatch: um objeto COM ou nulo. Texto ou número aqui é engano, e o Solid Edge só diria E_INVALIDARG.</summary>
        private static DispatchWrapper DispatchItem(object x, List<string> notes, int idx, int item)
        {
            var d = x as Dictionary<string, object>;
            if (x == null || (d != null && d.ContainsKey("$nullDispatch"))) return new DispatchWrapper(null);
            if (x is string)
            {
                var named = Handles.Resolve((string)x);
                if (named is string || named is ValueType) throw new SeToolException("Argumento " + idx + ", item " + item + ": '" + x + "' é um valor, não um objeto.");
                return new DispatchWrapper(named);
            }
            if (d == null || !(d.ContainsKey("$handle") || d.ContainsKey("$path")))
                throw new SeToolException("Argumento " + idx + ", item " + item + ": $dispatch só aceita handles (\"@h3\"), {\"$path\":...} ou null. Para misturar com números, use $list.");
            var o = ListItem(x, notes, idx, item);
            if (o == null) throw new SeToolException("Argumento " + idx + ", item " + item + ": o caminho não devolveu objeto. Se a posição deve ir vazia, use null.");
            return new DispatchWrapper(o);
        }

        private static List<object> ToList(object v)
        {
            if (v == null) return new List<object>();
            var a = v as IEnumerable;
            if (a == null || v is string) return new List<object> { v };
            return a.Cast<object>().ToList();
        }

        private static object TypedArray(string typeName, List<object> items, List<string> notes)
        {
            var objs = items.Select(x =>
            {
                var s = x as string;
                if (s != null) return Handles.Resolve(s);
                var dd = x as Dictionary<string, object>;
                if (dd != null && dd.ContainsKey("$handle")) return Handles.Resolve(Convert.ToString(dd["$handle"]));
                throw new SeToolException("Itens de $array devem ser handles (\"@h3\").");
            }).ToList();

            var t = InteropTypes.Resolve(typeName);
            if (t != null)
            {
                var arr = Array.CreateInstance(t, objs.Count);
                int skipped = 0, k = 0;
                for (int i = 0; i < objs.Count; i++)
                {
                    try { arr.SetValue(objs[i], k); k++; }
                    catch (Exception ex)
                    {
                        if (Strict) throw new SeToolException("$array: o item " + i + " não é " + t.FullName + " (" + ComErrors.Describe(ex) + "). Nada foi chamado.");
                        skipped++;
                        notes.Add("item " + i + " não é " + t.FullName + " (" + ComErrors.Describe(ex) + ") — ignorado");
                    }
                }
                if (skipped > 0)
                {
                    var shrunk = Array.CreateInstance(t, k);
                    Array.Copy(arr, shrunk, k);
                    arr = shrunk;
                }
                notes.Add("$array " + t.FullName + "[" + arr.Length + "] via Interop.SolidEdge (" + InteropTypes.LoadedFrom + ")");
                return arr;
            }
            notes.Add("$array " + typeName + ": Interop.SolidEdge.dll não encontrado — usando DispatchWrapper[] (ROTA NÃO VALIDADA; se der DISP_E_TYPEMISMATCH, coloque o Interop.SolidEdge.dll ao lado do exe ou aponte SE_MCP_INTEROP)");
            return objs.Select(o => new DispatchWrapper(o)).ToArray();
        }

        private static object OutPlaceholder(string type, int size, List<string> notes)
        {
            switch (type.ToLowerInvariant())
            {
                case "double": return 0.0;
                case "int": return 0;
                case "short": return (short)0;
                case "bool": return false;
                case "string": return "";
                case "object": case "variant": return null;
                case "dispatch": return new DispatchWrapper(null); // null iria como VT_EMPTY, e um IDispatch* recusa (DISP_E_TYPEMISMATCH, medido)
                case "double[]": return new double[size];
                case "int[]": return new int[size];
                case "string[]": return new string[size]; // SAFEARRAY(BSTR): pode ir vazia, o Solid Edge a troca pela dele (medido)
            }
            if (type.EndsWith("[]"))
            {
                var t = InteropTypes.Resolve(type.Substring(0, type.Length - 2));
                if (t == null)
                    throw new SeToolException("$out " + type + " precisa do Interop.SolidEdge.dll (para gerar o array tipado). Coloque-o ao lado do exe ou defina SE_MCP_INTEROP.");
                notes.Add("$out " + t.FullName + "[" + size + "] by-ref");
                return Array.CreateInstance(t, size);
            }
            throw new SeToolException("$out com tipo desconhecido: " + type + ". Use double, int, short, bool, string, object (VARIANT), dispatch (objeto COM), double[], int[], string[] ou um array tipado, como SolidEdgeGeometry.Face[].");
        }
    }

    /// <summary>
    /// Caminhos do tipo  doc.Models.Item(1).Body.Faces(1)  ou  h12.Geometry.
    /// Raízes: app | doc (ActiveDocument) | sel (ActiveDocument.SelectSet) | hN (handle).
    /// Argumentos entre parênteses: números, "strings", true/false, @hN.
    /// </summary>
    internal static class PathResolver
    {
        public static object Resolve(string path, List<string> trail)
        {
            if (string.IsNullOrWhiteSpace(path)) path = "app";
            var segs = Split(path.Trim());
            object cur;
            int start = 1;
            var root = segs[0];
            string rootName; List<object> rootArgs;
            ParseSeg(root, out rootName, out rootArgs);
            var rn = rootName.ToLowerInvariant();
            if (rn == "app" || rn == "application") cur = Se.App();
            else if (rn == "doc" || rn == "activedocument") cur = Se.ActiveDocument();
            else if (rn == "sel" || rn == "selectset") cur = Se.Get(Se.ActiveDocument(), "SelectSet");
            else if (Handles.IsRef(rootName)) cur = Handles.Resolve(rootName);
            else { cur = Se.App(); start = 0; }
            if (rootArgs.Count > 0 && start == 1) cur = Se.Member(cur, "Item", rootArgs.ToArray());
            if (trail != null) trail.Add(root + " → " + (TypeInfoReader.TypeName(cur) ?? (cur == null ? "null" : cur.GetType().Name)));

            for (int i = start; i < segs.Count; i++)
            {
                string name; List<object> a;
                ParseSeg(segs[i], out name, out a);
                if (cur == null) throw new SeToolException("O elo anterior a '" + segs[i] + "' veio NULO (caminho: " + string.Join(".", segs.Take(i)) + ").");
                ReadGuard.Check(cur, name); // fora do try: a recusa não é "falhou em"
                try
                {
                    cur = Se.Member(cur, name, a.ToArray());
                }
                catch (Exception ex)
                {
                    throw new SeToolException("Falhou em '" + segs[i] + "' (depois de " + string.Join(".", segs.Take(i)) + "): " + ComErrors.Describe(ex));
                }
                if (trail != null) trail.Add(segs[i] + " → " + (cur == null ? "null" : TypeInfoReader.TypeName(cur) ?? Convert.ToString(Values.ToJson(cur, 5), CultureInfo.InvariantCulture)));
            }
            return cur;
        }

        private static List<string> Split(string p)
        {
            var r = new List<string>();
            var sb = new StringBuilder();
            int depth = 0; bool q = false;
            foreach (var c in p)
            {
                if (c == '"') q = !q;
                if (!q && c == '(') depth++;
                if (!q && c == ')') depth--;
                if (!q && depth == 0 && c == '.') { r.Add(sb.ToString().Trim()); sb.Clear(); continue; }
                sb.Append(c);
            }
            if (sb.Length > 0) r.Add(sb.ToString().Trim());
            return r;
        }

        private static void ParseSeg(string seg, out string name, out List<object> args)
        {
            args = new List<object>();
            int p = seg.IndexOf('(');
            if (p < 0) { name = seg; return; }
            name = seg.Substring(0, p).Trim();
            var inner = seg.Substring(p + 1, seg.LastIndexOf(')') - p - 1);
            var sb = new StringBuilder(); bool q = false;
            var parts = new List<string>();
            foreach (var c in inner)
            {
                if (c == '"') q = !q;
                if (c == ',' && !q) { parts.Add(sb.ToString()); sb.Clear(); continue; }
                sb.Append(c);
            }
            if (sb.ToString().Trim().Length > 0) parts.Add(sb.ToString());
            foreach (var raw in parts)
            {
                var s = raw.Trim();
                int iv; double dv;
                if (s.StartsWith("\"") && s.EndsWith("\"") && s.Length >= 2) args.Add(s.Substring(1, s.Length - 2));
                else if (s == "true" || s == "false") args.Add(s == "true");
                else if (Handles.IsHandle(s) || (s.StartsWith("@") && Handles.IsRef(s))) args.Add(Handles.Resolve(s));
                else if (int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out iv)) args.Add(iv);
                else if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out dv)) args.Add(dv);
                else args.Add(s);
            }
        }
    }
}
