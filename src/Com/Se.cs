using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;

namespace SolidEdgeMcp.Com
{
    /// <summary>
    /// Conexão com o Solid Edge e chamadas late-bound.
    /// Tudo passa por Type.InvokeMember: de fora do processo do SE o binder `dynamic`
    /// não recebe type info pelo proxy e falha até em doc.Name (errors.md).
    /// </summary>
    internal static class Se
    {
        public const double M = 1000.0;             // metros → mm
        public const uint IgFeatureOK = 1216476310;  // 0x4877F5D6
        public const uint IgFeatureFailed = 1216476311;

        private static object _app;
        private static int _pid;

        /// <summary>A conferência está lendo: uma leitura dela que falhe não descarta os handles do agente.</summary>
        internal static bool KeepHandles;

        /// <summary>A conexão que já existe, sem testar nem refazer; null = nenhuma.</summary>
        internal static object Current { get { return _app; } }

        // ------------------------------------------------------------------ conexão

        public static object App()
        {
            if (_app != null)
            {
                try { Get(_app, "Name"); return _app; }
                catch (Exception ex)
                {
                    Log.Warn("Conexão anterior com o SE morreu (" + ComErrors.Describe(ex) + ") — reconectando.");
                    Release();
                }
            }
            if (Config.SePid != 0)
            {
                _app = SeInstances.Find(Config.SePid);
                if (_app == null) throw new SeToolException(NotReached(Config.SePid, SeInstances.Open()));
                Log.Info("Conectado ao Solid Edge do PID " + Config.SePid);
                return _app;
            }
            try
            {
                _app = Marshal.GetActiveObject("SolidEdge.Application");
            }
            catch (Exception ex)
            {
                throw new SeToolException("Não encontrei um Solid Edge aberto (" + ComErrors.Describe(ex) + "). "
                    + "Abra o Solid Edge e tente de novo. Se ele já está aberto: confira se o SE e o programa de IA rodam com o MESMO nível de privilégio "
                    + "(um como administrador e outro não = instâncias invisíveis entre si na ROT).");
            }
            Log.Info("Conectado ao Solid Edge " + SafeStr(TryGet(_app, "Version")));
            return _app;
        }

        /// <summary>Processo do Solid Edge conectado; 0 = não deu para saber.</summary>
        public static int ProcessId()
        {
            var app = App();
            if (_pid == 0)
            {
                _pid = PidOf(app);
            }
            return _pid;
        }

        public static int PidOf(object app)
        {
            uint pid;
            GetWindowThreadProcessId(new IntPtr(ToInt(Get(app, "hWnd"), 0)), out pid);
            return (int)pid;
        }

        /// <summary>O Solid Edge pedido não foi alcançado. Nunca se liga a outro no lugar: seria mexer no modelo errado.</summary>
        internal static string NotReached(int pid, List<KeyValuePair<int, string>> open)
        {
            var others = string.Join("; ", open.ConvertAll(p => "PID " + p.Key + (string.IsNullOrEmpty(p.Value) ? "" : " (" + p.Value + ")")));
            if (!open.Exists(p => p.Key == pid))
                return "O Solid Edge pedido (PID " + pid + ") não está mais aberto. " + (others.Length == 0 ? "Nenhum outro está aberto. " : "Abertos agora: " + others + ". ")
                     + "Não me liguei a outro para não mexer no modelo errado: inicie a conversa de novo a partir do Solid Edge certo.";
            return "O Solid Edge do PID " + pid + " está aberto, mas não consegui chegar a ele. Com vários abertos, quem me leva a cada um é a guia MCP: "
                 + "abra um documento nele, veja se a guia aparece e tente de novo. Sem a guia (ou com uma anterior à 1.5.0), só chego a ele se tiver aberto "
                 + "um documento com nome que não se repita nos outros. Confira também se ele e o programa de IA rodam com o mesmo nível de privilégio.";
        }

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);

        public static void Release()
        {
            _pid = 0;
            Handles.Clear();
            if (_app != null) { try { Marshal.ReleaseComObject(_app); } catch { } }
            _app = null;
        }

        public static object ActiveDocument()
        {
            var app = App();
            var docs = TryGet(app, "Documents");
            int count = docs != null ? ToInt(TryGet(docs, "Count"), 0) : 0;
            if (count == 0) throw new SeToolException("O Solid Edge está aberto mas não há documento aberto.");
            var doc = Get(app, "ActiveDocument");
            if (doc == null) throw new SeToolException("ActiveDocument veio nulo (nenhuma janela de documento ativa).");
            return doc;
        }

        // ------------------------------------------------------------------ invoke

        public static object Get(object o, string name, params object[] args)
        {
            return Invoke(o, name, BindingFlags.GetProperty, args, null);
        }

        public static object Call(object o, string name, params object[] args)
        {
            return Invoke(o, name, BindingFlags.InvokeMethod, args, null);
        }

        /// <summary>Propriedade indexada OU método (DISPATCH_METHOD|DISPATCH_PROPERTYGET), como o VB faz.</summary>
        public static object Member(object o, string name, params object[] args)
        {
            return Invoke(o, name, BindingFlags.InvokeMethod | BindingFlags.GetProperty, args, null);
        }

        public static void Set(object o, string name, object value)
        {
            Invoke(o, name, BindingFlags.SetProperty, new[] { value }, null);
        }

        /// <summary>
        /// Chamada com parâmetros by-ref. Sem ParameterModifier, [out]/[in,out] voltam vazios
        /// ou zerados em late binding (GetRange, GetTransform, GetRGBAVals...).
        /// Os valores de saída ficam no próprio array <paramref name="args"/>.
        /// </summary>
        public static object Invoke(object o, string name, BindingFlags kind, object[] args, bool[] byRef)
        {
            if (o == null) throw new SeToolException("Chamada '" + name + "' sobre referência nula. Divida a cadeia e veja qual elo veio nulo.");
            args = args ?? new object[0];
            ParameterModifier[] mods = null;
            if (byRef != null && args.Length > 0)
            {
                var pm = new ParameterModifier(args.Length);
                bool any = false;
                for (int i = 0; i < args.Length && i < byRef.Length; i++) { pm[i] = byRef[i]; any |= byRef[i]; }
                if (any) mods = new[] { pm };
            }
            try
            {
                return o.GetType().InvokeMember(name, kind, null, o, args, mods, CultureInfo.InvariantCulture, null);
            }
            catch (TargetInvocationException tie)
            {
                if (!KeepHandles && tie.InnerException != null && ComErrors.IsDisconnect(tie.InnerException)) Handles.Clear();
                throw tie.InnerException ?? tie;
            }
        }

        public static object TryGet(object o, string name, params object[] args)
        {
            if (o == null) return null;
            try { return Get(o, name, args); } catch { return null; }
        }

        public static object TryMember(object o, string name, params object[] args)
        {
            if (o == null) return null;
            try { return Member(o, name, args); } catch { return null; }
        }

        // ------------------------------------------------------------------ helpers de geometria

        /// <summary>
        /// Caixa envolvente em mm: [xmin,ymin,zmin,xmax,ymax,zmax].
        /// exact=true → GetExactRange primeiro (testes de planicidade/tolerância fina);
        /// exact=false → GetRange primeiro (só erra para MAIOR — bom para dimensionar blank).
        /// </summary>
        public static double[] RangeMm(object o, bool exact, out string route)
        {
            var order = exact ? new[] { "GetExactRange", "GetRange" } : new[] { "GetRange", "GetExactRange" };
            foreach (var m in order)
            {
                try
                {
                    var args = new object[] { new double[3], new double[3] };
                    Invoke(o, m, BindingFlags.InvokeMethod, args, new[] { true, true });
                    var a = ToDoubles(args[0]); var b = ToDoubles(args[1]);
                    if (a != null && b != null && a.Length >= 3 && b.Length >= 3)
                    {
                        route = m;
                        return new[] { a[0] * M, a[1] * M, a[2] * M, b[0] * M, b[1] * M, b[2] * M };
                    }
                }
                catch { }
            }
            route = null;
            return null;
        }

        public static Dictionary<string, object> RangeJson(double[] r, string route)
        {
            if (r == null) return null;
            return new Dictionary<string, object>
            {
                { "min_mm", new[] { R(r[0]), R(r[1]), R(r[2]) } },
                { "max_mm", new[] { R(r[3]), R(r[4]), R(r[5]) } },
                { "size_mm", new[] { R(r[3] - r[0]), R(r[4] - r[1]), R(r[5] - r[2]) } },
                { "via", route }
            };
        }

        public static uint? Status(object feature)
        {
            var s = TryGet(feature, "Status");
            if (s == null) return null;
            try { return unchecked((uint)Convert.ToInt64(s, CultureInfo.InvariantCulture)); } catch { return null; }
        }

        public static string StatusName(uint? s)
        {
            if (s == null) return null;
            if (s == IgFeatureOK) return "igFeatureOK";
            if (s == IgFeatureFailed) return "igFeatureFailed";
            return s.Value.ToString(CultureInfo.InvariantCulture);
        }

        // ------------------------------------------------------------------ conversões

        public static double[] ToDoubles(object a)
        {
            var arr = a as Array;
            if (arr == null) return null;
            var r = new double[arr.Length];
            int i = 0;
            foreach (var x in arr) r[i++] = Convert.ToDouble(x, CultureInfo.InvariantCulture);
            return r;
        }

        public static int ToInt(object o, int def)
        {
            try { return o == null ? def : Convert.ToInt32(o, CultureInfo.InvariantCulture); } catch { return def; }
        }

        public static string SafeStr(object o)
        {
            try { return o == null ? null : Convert.ToString(o, CultureInfo.InvariantCulture); } catch { return null; }
        }

        public static double R(double v, int digits = 4) { return Math.Round(v, digits); }

        public static IEnumerable<object> Items(object collection, int max = int.MaxValue)
        {
            int n = ToInt(TryGet(collection, "Count"), 0);
            for (int i = 1; i <= n && i <= max; i++)
            {
                object it = null;
                try { it = Member(collection, "Item", i); } catch (Exception ex) { Log.Warn("Item(" + i + "): " + ComErrors.Describe(ex)); }
                if (it != null) yield return it;
            }
        }
    }

    /// <summary>
    /// Objetos COM devolvidos ao agente ganham um handle ("h12") para serem usados
    /// em chamadas seguintes. Morrem juntos quando a conexão cai.
    /// </summary>
    internal static class Handles
    {
        private static readonly Dictionary<string, object> ById = new Dictionary<string, object>();
        private static readonly Dictionary<object, string> ByObj = new Dictionary<object, string>(new RefEq());
        private static int _next = 1;

        /// <summary>Resultados com nome do lote em execução (Tools.BatchTool); null fora dele. Um nome vale onde vale um handle.</summary>
        public static Dictionary<string, object> Names;

        public static string Register(object o)
        {
            string id;
            if (ByObj.TryGetValue(o, out id)) return id;
            id = "h" + (_next++);
            ById[id] = o; ByObj[o] = id;
            return id;
        }

        public static object Resolve(string id)
        {
            object o;
            if (id != null && id.StartsWith("@")) id = id.Substring(1);
            if (id != null && Names != null && Names.TryGetValue(id, out o))
            {
                if (o == null) throw new SeToolException("O resultado '" + id + "' veio nulo e não pode ser usado aqui.");
                return o;
            }
            if (id == null || !ById.TryGetValue(id, out o))
                throw new SeToolException("Handle '" + id + "' não existe (a conexão pode ter sido refeita, o que descarta todos os handles). Navegue de novo a partir de app/doc.");
            return o;
        }

        public static bool IsHandle(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            if (s.StartsWith("@")) s = s.Substring(1);
            if (s.Length < 2 || s[0] != 'h') return false;
            for (int i = 1; i < s.Length; i++) if (!char.IsDigit(s[i])) return false;
            return true;
        }

        /// <summary>Handle ou nome de resultado do lote em execução.</summary>
        public static bool IsRef(string s)
        {
            return IsHandle(s) || (Names != null && !string.IsNullOrEmpty(s) && Names.ContainsKey(s.TrimStart('@')));
        }

        public static bool Exists(string id) { return id != null && ById.ContainsKey(id.TrimStart('@')); }

        public static int Count { get { return ById.Count; } }

        public static void Clear()
        {
            ById.Clear(); ByObj.Clear();
            if (Names != null) Names.Clear();
        }

        private sealed class RefEq : IEqualityComparer<object>
        {
            public new bool Equals(object a, object b) { return ReferenceEquals(a, b); }
            public int GetHashCode(object o) { return System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(o); }
        }
    }

    /// <summary>Converte valores COM em algo serializável em JSON.</summary>
    internal static class Values
    {
        public static object ToJson(object v, int maxArray = 2000)
        {
            if (v == null || v is DBNull) return null;
            if (v is string || v is bool) return v;
            if (v is double || v is float || v is decimal) return Convert.ToDouble(v, CultureInfo.InvariantCulture);
            if (v is int || v is short || v is byte || v is sbyte || v is ushort) return Convert.ToInt32(v, CultureInfo.InvariantCulture);
            if (v is long || v is uint || v is ulong) return Convert.ToInt64(v, CultureInfo.InvariantCulture);
            if (v is Enum) return Convert.ToInt64(v, CultureInfo.InvariantCulture);
            if (v is DateTime) return ((DateTime)v).ToString("s");
            if (Marshal.IsComObject(v)) return HandleRef(v);
            var arr = v as Array;
            if (arr != null)
            {
                var list = new List<object>();
                foreach (var x in arr)
                {
                    if (list.Count >= maxArray) { list.Add("... (" + arr.Length + " elementos, truncado)"); break; }
                    list.Add(ToJson(x, maxArray));
                }
                return list;
            }
            return v.ToString();
        }

        public static Dictionary<string, object> HandleRef(object com)
        {
            var d = new Dictionary<string, object> { { "$handle", Handles.Register(com) } };
            var t = TypeInfoReader.TypeName(com);
            if (t != null) d["type"] = t;
            return d;
        }
    }
}
