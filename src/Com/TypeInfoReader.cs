using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using ComTypes = System.Runtime.InteropServices.ComTypes;

namespace SolidEdgeMcp.Com
{
    [ComImport, Guid("00020400-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IDispatchInfo
    {
        [PreserveSig] int GetTypeInfoCount(out int count);
        [PreserveSig] int GetTypeInfo(int iTInfo, int lcid, out ComTypes.ITypeInfo typeInfo);
    }

    internal sealed class MemberSig
    {
        public string Name;
        public string Kind;          // method | get | put | putref
        public string ReturnType;
        public List<string> Params = new List<string>();
        public int ParamCount;
        public int OptionalCount;

        public string Signature
        {
            get { return Kind + " " + Name + "(" + string.Join(", ", Params) + ") -> " + ReturnType; }
        }
    }

    /// <summary>
    /// IDispatch → ITypeInfo → ITypeLib: o "Solid Edge Spy" caseiro da skill (discovery.md).
    /// Emite TIPOS e DIREÇÃO dos parâmetros ([out], [in,out], [opt]) — é o que prevê erros de marshaling.
    /// </summary>
    internal static class TypeInfoReader
    {
        public static ComTypes.ITypeInfo GetTypeInfo(object com)
        {
            if (com == null || !Marshal.IsComObject(com)) return null;
            try
            {
                var d = com as IDispatchInfo;
                if (d == null) return null;
                int n;
                if (d.GetTypeInfoCount(out n) != 0 || n == 0) return null;
                ComTypes.ITypeInfo ti;
                return d.GetTypeInfo(0, 0, out ti) == 0 ? ti : null;
            }
            catch { return null; }
        }

        public static string TypeName(object com)
        {
            var ti = GetTypeInfo(com);
            return ti == null ? null : DocName(ti, -1);
        }

        public static string LibName(object com)
        {
            var ti = GetTypeInfo(com);
            if (ti == null) return null;
            try
            {
                ComTypes.ITypeLib lib; int idx;
                ti.GetContainingTypeLib(out lib, out idx);
                string name, doc, help; int ctx;
                lib.GetDocumentation(-1, out name, out doc, out ctx, out help);
                return name;
            }
            catch { return null; }
        }

        private static string DocName(ComTypes.ITypeInfo ti, int memid)
        {
            try
            {
                string name, doc, help; int ctx;
                ti.GetDocumentation(memid, out name, out doc, out ctx, out help);
                return name;
            }
            catch { return null; }
        }

        // ------------------------------------------------------------------ membros

        public static List<MemberSig> Members(object com)
        {
            var ti = GetTypeInfo(com);
            var result = new List<MemberSig>();
            if (ti == null) return result;
            var seen = new HashSet<string>();
            CollectMembers(ti, result, seen, new HashSet<string>(), null);
            return result;
        }

        private static readonly HashSet<string> SkipBase = new HashSet<string> { "IUnknown", "IDispatch" };

        private static void CollectMembers(ComTypes.ITypeInfo ti, List<MemberSig> result, HashSet<string> seen, HashSet<string> visited, ISet<ComTypes.ITypeLib> libsOut)
        {
            var tname = DocName(ti, -1) ?? "?";
            if (SkipBase.Contains(tname) || !visited.Add(tname)) return;

            IntPtr pAttr;
            ti.GetTypeAttr(out pAttr);
            var attr = (ComTypes.TYPEATTR)Marshal.PtrToStructure(pAttr, typeof(ComTypes.TYPEATTR));
            ti.ReleaseTypeAttr(pAttr);

            for (int i = 0; i < attr.cFuncs; i++)
            {
                IntPtr pf;
                ti.GetFuncDesc(i, out pf);
                try
                {
                    var fd = (ComTypes.FUNCDESC)Marshal.PtrToStructure(pf, typeof(ComTypes.FUNCDESC));
                    // restrito (1) ou oculto (0x40): QueryInterface, Invoke etc.
                    if ((fd.wFuncFlags & 0x1) != 0 || (fd.wFuncFlags & 0x40) != 0) continue;
                    var sig = ReadFunc(ti, fd, libsOut);
                    if (sig == null) continue;
                    if (seen.Add(sig.Kind + ":" + sig.Name)) result.Add(sig);
                }
                finally { ti.ReleaseFuncDesc(pf); }
            }

            for (int i = 0; i < attr.cImplTypes; i++)
            {
                try
                {
                    int href; ComTypes.ITypeInfo bti;
                    ti.GetRefTypeOfImplType(i, out href);
                    ti.GetRefTypeInfo(href, out bti);
                    CollectMembers(bti, result, seen, visited, libsOut);
                }
                catch { }
            }
        }

        private static MemberSig ReadFunc(ComTypes.ITypeInfo ti, ComTypes.FUNCDESC fd, ISet<ComTypes.ITypeLib> libsOut)
        {
            var names = new string[fd.cParams + 1];
            int cNames;
            ti.GetNames(fd.memid, names, names.Length, out cNames);
            var sig = new MemberSig { Name = names[0] };
            switch ((int)fd.invkind)
            {
                case 1: sig.Kind = "method"; break;
                case 2: sig.Kind = "get"; break;
                case 4: sig.Kind = "put"; break;
                case 8: sig.Kind = "putref"; break;
                default: sig.Kind = "?"; break;
            }
            sig.ReturnType = TypeStr(ti, fd.elemdescFunc.tdesc, libsOut);
            int elemSize = Marshal.SizeOf(typeof(ComTypes.ELEMDESC));
            for (int j = 0; j < fd.cParams; j++)
            {
                var ed = (ComTypes.ELEMDESC)Marshal.PtrToStructure(new IntPtr(fd.lprgelemdescParam.ToInt64() + j * elemSize), typeof(ComTypes.ELEMDESC));
                var flags = (int)ed.desc.paramdesc.wParamFlags;
                var dir = new List<string>();
                if ((flags & 1) != 0 && (flags & 2) != 0) dir.Add("in,out");
                else if ((flags & 2) != 0) dir.Add("out");
                if ((flags & 8) != 0) dir.Add("retval");
                if ((flags & 16) != 0) { dir.Add("opt"); sig.OptionalCount++; }
                var pname = j + 1 < cNames ? names[j + 1] : (sig.Kind == "put" || sig.Kind == "putref" ? "value" : "p" + j);
                var prefix = dir.Count > 0 ? "[" + string.Join(",", dir) + "] " : "";
                sig.Params.Add(prefix + pname + ": " + TypeStr(ti, ed.tdesc, libsOut));
            }
            sig.ParamCount = fd.cParams;
            return sig;
        }

        private static string TypeStr(ComTypes.ITypeInfo ti, ComTypes.TYPEDESC td, ISet<ComTypes.ITypeLib> libsOut)
        {
            switch (td.vt)
            {
                case 26: // VT_PTR
                    return TypeStr(ti, (ComTypes.TYPEDESC)Marshal.PtrToStructure(td.lpValue, typeof(ComTypes.TYPEDESC)), libsOut) + "*";
                case 27: // VT_SAFEARRAY
                    return "SAFEARRAY(" + TypeStr(ti, (ComTypes.TYPEDESC)Marshal.PtrToStructure(td.lpValue, typeof(ComTypes.TYPEDESC)), libsOut) + ")";
                case 29: // VT_USERDEFINED
                    try
                    {
                        ComTypes.ITypeInfo rti;
                        ti.GetRefTypeInfo(unchecked((int)td.lpValue.ToInt64()), out rti);
                        if (libsOut != null)
                        {
                            ComTypes.ITypeLib lib; int idx;
                            rti.GetContainingTypeLib(out lib, out idx);
                            libsOut.Add(lib);
                        }
                        return DocName(rti, -1) ?? "USERDEFINED";
                    }
                    catch { return "USERDEFINED"; }
                default:
                    return VtName(td.vt);
            }
        }

        private static string VtName(short vt)
        {
            switch (vt)
            {
                case 0: return "EMPTY";
                case 2: return "short";
                case 3: return "int";
                case 4: return "float";
                case 5: return "double";
                case 6: return "CURRENCY";
                case 7: return "DATE";
                case 8: return "BSTR";
                case 9: return "IDispatch";
                case 10: return "SCODE";
                case 11: return "bool";
                case 12: return "VARIANT";
                case 13: return "IUnknown";
                case 16: return "sbyte";
                case 17: return "byte";
                case 18: return "ushort";
                case 19: return "uint";
                case 20: return "long";
                case 21: return "ulong";
                case 22: return "int";
                case 23: return "uint";
                case 24: return "void";
                case 25: return "HRESULT";
                case 30: return "LPSTR";
                case 31: return "LPWSTR";
                default: return "VT_" + vt;
            }
        }

        // ------------------------------------------------------------------ dump cumulativo do typelib ("SDK offline")

        private static readonly Regex LibHeader = new Regex(@"^##### LIB (\S+) \[?(\{[0-9A-Fa-f\-]+\})\]?", RegexOptions.Compiled);

        public static string DumpPath(string seVersion)
        {
            var v = string.IsNullOrEmpty(seVersion) ? "unknown" : Regex.Replace(seVersion, @"[^\w\.]", "_");
            return Path.Combine(Config.DataDir, "SE_API_dump_" + v + ".txt");
        }

        public static HashSet<string> DumpedLibGuids(string path)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!File.Exists(path)) return set;
            foreach (var line in File.ReadLines(path))
            {
                var m = LibHeader.Match(line);
                if (m.Success) set.Add(m.Groups[2].Value);
            }
            return set;
        }

        /// <summary>
        /// Acrescenta ao arquivo os typelibs alcançáveis a partir dos objetos semente que ainda não estão lá
        /// (inclui libs referenciadas por tipos USERDEFINED, ex.: o lib de constantes).
        /// </summary>
        public static List<string> HarvestTypeLibs(IEnumerable<object> seeds, string path)
        {
            var added = new List<string>();
            var done = DumpedLibGuids(path);
            var pending = new List<ComTypes.ITypeLib>();
            foreach (var s in seeds)
            {
                var ti = GetTypeInfo(s);
                if (ti == null) continue;
                try { ComTypes.ITypeLib lib; int idx; ti.GetContainingTypeLib(out lib, out idx); pending.Add(lib); } catch { }
            }

            int guard = 0;
            while (pending.Count > 0 && guard++ < 50)
            {
                var lib = pending[0]; pending.RemoveAt(0);
                string guid, name;
                LibIdentity(lib, out guid, out name);
                if (guid == null || done.Contains(guid)) continue;
                done.Add(guid);
                var referenced = new HashSet<ComTypes.ITypeLib>();
                var sb = new StringBuilder();
                DumpLib(lib, name, guid, sb, referenced);
                File.AppendAllText(path, sb.ToString(), Encoding.UTF8);
                added.Add(name);
                foreach (var r in referenced) pending.Add(r);
            }
            return added;
        }

        private static void LibIdentity(ComTypes.ITypeLib lib, out string guid, out string name)
        {
            guid = null; name = null;
            try
            {
                IntPtr p;
                lib.GetLibAttr(out p);
                var a = (ComTypes.TYPELIBATTR)Marshal.PtrToStructure(p, typeof(ComTypes.TYPELIBATTR));
                lib.ReleaseTLibAttr(p);
                guid = a.guid.ToString("B");
                string doc, help; int ctx;
                lib.GetDocumentation(-1, out name, out doc, out ctx, out help);
            }
            catch { }
        }

        private static void DumpLib(ComTypes.ITypeLib lib, string name, string guid, StringBuilder sb, ISet<ComTypes.ITypeLib> referenced)
        {
            sb.AppendLine("##### LIB " + name + " " + guid + " — dump " + DateTime.Now.ToString("yyyy-MM-dd HH:mm"));
            int n = lib.GetTypeInfoCount();
            for (int i = 0; i < n; i++)
            {
                try
                {
                    ComTypes.ITypeInfo ti;
                    lib.GetTypeInfo(i, out ti);
                    IntPtr pAttr;
                    ti.GetTypeAttr(out pAttr);
                    var attr = (ComTypes.TYPEATTR)Marshal.PtrToStructure(pAttr, typeof(ComTypes.TYPEATTR));
                    ti.ReleaseTypeAttr(pAttr);
                    var tname = DocName(ti, -1);
                    switch (attr.typekind)
                    {
                        case ComTypes.TYPEKIND.TKIND_ENUM:
                            sb.AppendLine("=== enum " + tname + " ===");
                            for (int v = 0; v < attr.cVars; v++)
                            {
                                IntPtr pv;
                                ti.GetVarDesc(v, out pv);
                                try
                                {
                                    var vd = (ComTypes.VARDESC)Marshal.PtrToStructure(pv, typeof(ComTypes.VARDESC));
                                    object val = null;
                                    try { val = Marshal.GetObjectForNativeVariant(vd.desc.lpvarValue); } catch { }
                                    sb.AppendLine("  " + tname + "." + DocName(ti, vd.memid) + " = " + val);
                                }
                                finally { ti.ReleaseVarDesc(pv); }
                            }
                            break;
                        case ComTypes.TYPEKIND.TKIND_DISPATCH:
                        case ComTypes.TYPEKIND.TKIND_INTERFACE:
                            sb.AppendLine("=== interface " + tname + " (" + (attr.typekind == ComTypes.TYPEKIND.TKIND_DISPATCH ? "dispatch" : "vtable") + ") ===");
                            var members = new List<MemberSig>();
                            CollectMembers(ti, members, new HashSet<string>(), new HashSet<string>(), referenced);
                            foreach (var m in members) sb.AppendLine("  " + tname + "." + m.Signature);
                            break;
                        case ComTypes.TYPEKIND.TKIND_COCLASS:
                            sb.AppendLine("=== coclass " + tname + " ===");
                            break;
                    }
                }
                catch (Exception ex)
                {
                    sb.AppendLine("  !! tipo " + i + " ilegível: " + ex.Message);
                }
            }
        }

        public static List<string> Search(string path, string pattern, int max)
        {
            var re = new Regex(pattern, RegexOptions.IgnoreCase);
            var hits = new List<string>();
            if (!File.Exists(path)) return hits;
            var seen = new HashSet<string>();
            foreach (var raw in File.ReadLines(path))
            {
                var line = raw.Trim();   // linhas de membro são recuadas; ^ deve valer para o texto
                if (!re.IsMatch(line) || !seen.Add(line)) continue;  // libs repetidas no dump antigo
                hits.Add(line);
                if (hits.Count >= max) { hits.Add("... (limite de " + max + " resultados — refine o padrão)"); break; }
            }
            return hits;
        }
    }
}
