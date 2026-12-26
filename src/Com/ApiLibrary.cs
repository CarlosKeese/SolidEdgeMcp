using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using ComTypes = System.Runtime.InteropServices.ComTypes;

namespace SolidEdgeMcp.Com
{
    /// <summary>
    /// A API inteira do Solid Edge instalado, num arquivo de texto por versão: lê os type libraries da pasta Program (os .tlb
    /// e os embutidos em .dll/.exe/.ocx/.dcx), sem depender do documento aberto e sem registrar nada no Windows.
    /// Se a pasta não for encontrada, sobra o caminho antigo: as bibliotecas que os objetos vivos alcançam (arquivo "parcial").
    /// </summary>
    internal static class ApiLibrary
    {
        private const string Format = "##### API 2 ";
        public const string Complete = Format + "completa";
        public const string Partial = Format + "parcial";

        /// <summary>As que respondem quase toda pergunta vêm primeiro: a busca devolve na ordem do arquivo.</summary>
        private static readonly string[] First =
        { "framewrk.tlb", "Part.tlb", "assembly.tlb", "draft.tlb", "geometry.tlb", "fwksupp.tlb", "constant.tlb", "PropAuto.dll" };

        /// <summary>Embutidas que não dá para achar pelo registro (SEScreenCapture.dll não é registrada no SE 2026).</summary>
        private static readonly string[] KnownEmbedded = { "PropAuto.dll", "SEScreenCapture.dll" };

        public static string PathFor(string seVersion)
        {
            var v = string.IsNullOrEmpty(seVersion) ? "unknown" : Regex.Replace(seVersion, @"[^\w\.]", "_");
            return Path.Combine(Config.DataDir, "SE_API_dump_" + v + ".txt");
        }

        /// <summary>Falso também para o arquivo das versões até a 1.8, que tinha outro formato.</summary>
        public static bool IsComplete(string path) { return FirstLine(path).StartsWith(Complete, StringComparison.Ordinal); }
        public static bool IsCurrentFormat(string path) { return FirstLine(path).StartsWith(Format, StringComparison.Ordinal); }

        /// <summary>
        /// O arquivo a usar sem um Solid Edge que diga a versão: o completo mais novo da versão principal instalada (major; 0 = não
        /// se sabe). O Edge.exe não serve para o nome exato: nele a versão é 226.00.01.004 e a do programa aberto, 226.00.11.04.
        /// </summary>
        public static string Newest(string dataDir, int major)
        {
            if (!Directory.Exists(dataDir)) return null;
            return Directory.GetFiles(dataDir, "SE_API_dump_" + (major > 0 ? major + "." : "") + "*.txt")
                .Where(IsComplete).OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
        }

        private static string FirstLine(string path)
        {
            try { return File.Exists(path) ? File.ReadLines(path).FirstOrDefault() ?? "" : ""; }
            catch (IOException) { return ""; }
        }

        // ------------------------------------------------------------------ onde estão

        /// <summary>Pasta Program do Solid Edge em uso (pelo PID) ou, se não der, do registrado no Windows. null = não achou.</summary>
        public static string ProgramDir(int pid)
        {
            var candidates = new List<string>();
            if (pid > 0)
                try { using (var p = Process.GetProcessById(pid)) candidates.Add(p.MainModule.FileName); }
                catch (Exception ex) { Log.Warn("pasta do Solid Edge pelo PID " + pid + ": " + ex.Message); }
            try
            {
                using (var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\Edge.exe"))
                    if (k != null) candidates.Add(Convert.ToString(k.GetValue("")).Trim('"'));
            }
            catch (Exception ex) { Log.Warn("pasta do Solid Edge pelo registro: " + ex.Message); }
            foreach (var exe in candidates.Where(c => !string.IsNullOrEmpty(c)))
            {
                var dir = Path.GetDirectoryName(LongPath(exe));
                if (dir != null && File.Exists(Path.Combine(dir, "framewrk.tlb"))) return dir;
            }
            return null;
        }

        public static List<string> Files(string programDir)
        {
            var files = Directory.GetFiles(programDir, "*.tlb").ToList();
            files.AddRange(KnownEmbedded.Select(n => Path.Combine(programDir, n)).Where(File.Exists));
            files.AddRange(RegisteredIn(Path.GetDirectoryName(programDir.TrimEnd('\\'))));
            return files.Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(f => { int i = Array.FindIndex(First, n => n.Equals(Path.GetFileName(f), StringComparison.OrdinalIgnoreCase)); return i < 0 ? First.Length : i; })
                .ThenBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>HKCR\TypeLib\{libid}\{versão}\{lcid}\win64: arquivos da instalação que levam a biblioteca embutida.</summary>
        private static IEnumerable<string> RegisteredIn(string installRoot)
        {
            var found = new List<string>();
            var root = installRoot.TrimEnd('\\') + "\\";
            using (var all = Registry.ClassesRoot.OpenSubKey("TypeLib"))
                foreach (var id in Names(all))
                    using (var lib = Open(all, id))
                        foreach (var version in Names(lib))
                            using (var v = Open(lib, version))
                                foreach (var lcid in Names(v))
                                    foreach (var platform in new[] { "win64", "win32" })
                                        using (var k = Open(v, lcid + "\\" + platform))
                                        {
                                            var file = k == null ? "" : Convert.ToString(k.GetValue(""));
                                            if (file.Length == 0) continue;
                                            file = LongPath(Regex.Replace(file, @"\\\d+$", "").Trim('"')); // "x.dll\2": recurso 2
                                            if (file.StartsWith(root, StringComparison.OrdinalIgnoreCase)
                                                && !file.EndsWith(".tlb", StringComparison.OrdinalIgnoreCase) && File.Exists(file)) found.Add(file);
                                        }
            return found;
        }

        private static string[] Names(RegistryKey k) { return k == null ? new string[0] : k.GetSubKeyNames(); }

        /// <summary>null para a chave que este usuário não pode ler: uma dessas não pode parar a varredura.</summary>
        private static RegistryKey Open(RegistryKey k, string name)
        {
            try { return k.OpenSubKey(name); }
            catch (System.Security.SecurityException) { return null; }
        }

        private static string LongPath(string path)
        {
            if (path.IndexOf('~') < 0) return path;
            var sb = new StringBuilder(1024);
            uint n = GetLongPathName(path, sb, 1024);
            return n > 0 && n < 1024 ? sb.ToString() : path;
        }

        // ------------------------------------------------------------------ gerar

        /// <summary>
        /// Gera o arquivo. Escreve ao lado e troca no fim: outro servidor pode estar lendo o atual. Devolve os arquivos que não
        /// tinham biblioteca legível.
        /// </summary>
        public static List<string> Build(string path, IEnumerable<string> files)
        {
            var failed = new List<string>();
            var done = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var temp = path + "." + Process.GetCurrentProcess().Id + ".tmp";
            try
            {
                using (var w = new StreamWriter(temp, false, new UTF8Encoding(false)))
                {
                    w.WriteLine(Complete + " — " + DateTime.Now.ToString("yyyy-MM-dd HH:mm"));
                    foreach (var f in files)
                    {
                        ComTypes.ITypeLib lib;
                        int hr = LoadTypeLibEx(f, RegKindNone, out lib);
                        if (hr != 0 || lib == null) { failed.Add(Path.GetFileName(f)); Log.Warn("typelib " + f + ": 0x" + hr.ToString("X8")); continue; }
                        try
                        {
                            string guid, name;
                            TypeInfoReader.LibIdentity(lib, out guid, out name);
                            if (guid == null) { failed.Add(Path.GetFileName(f)); continue; }
                            if (!done.Add(guid)) continue;
                            var sb = new StringBuilder();
                            TypeInfoReader.DumpLib(lib, name, guid, sb, null);
                            w.Write(sb.ToString());
                        }
                        finally { Marshal.ReleaseComObject(lib); }
                    }
                }
                if (done.Count == 0) throw new SeToolException("Nenhum type library legível: a API não foi gerada.");
                try
                {
                    if (File.Exists(path)) File.Delete(path);
                    File.Move(temp, path);
                }
                catch (IOException) { if (!IsComplete(path)) throw; } // outro servidor terminou antes: vale o dele
            }
            finally { try { File.Delete(temp); } catch { } }
            return failed;
        }

        // ------------------------------------------------------------------ buscar

        internal sealed class Hit
        {
            /// <summary>"Occurrences.AddByFilename(...) -> Occurrence* (method)".</summary>
            public string Text;
            /// <summary>Descrição oficial (helpstring do type library), quando existe.</summary>
            public string Help;
            public readonly List<string> Libs = new List<string>();

            /// <summary>"Tipo.Membro"; null na linha que só abre um tipo.</summary>
            public string Member
            {
                get { var m = Regex.Match(Text, @"^\w+\.\w+"); return m.Success ? m.Value : null; }
            }

            public override string ToString()
            { return Text + (string.IsNullOrEmpty(Help) ? "" : "  // " + Help) + "  [" + string.Join(", ", Libs) + "]"; }
        }

        /// <summary>
        /// Procura nas assinaturas; só se nenhuma servir, nas descrições (byHelp). A mesma linha em várias bibliotecas é um
        /// resultado só, com todas elas: a mesma constante com OUTRO valor aparece separada, que é o que interessa ver.
        /// </summary>
        public static List<Hit> Search(string path, string pattern, out bool byHelp)
        {
            Regex re;
            try { re = new Regex(pattern, RegexOptions.IgnoreCase); }
            catch (ArgumentException ex) { throw new SeToolException("'pattern' não é uma expressão regular válida: " + ex.Message); }
            var bySignature = new Found(); var byText = new Found();
            var lib = "?";
            foreach (var raw in File.ReadLines(path))
            {
                if (raw.StartsWith("#####", StringComparison.Ordinal))
                {
                    var m = TypeInfoReader.LibHeader.Match(raw);
                    if (m.Success) lib = m.Groups[1].Value;
                    continue;
                }
                int tab = raw.IndexOf('\t');
                var text = (tab < 0 ? raw : raw.Substring(0, tab)).Trim(); // membros são recuados; ^ vale para o texto
                var help = tab < 0 ? null : raw.Substring(tab + 1);
                if (re.IsMatch(text)) bySignature.Add(text, help, lib);
                else if (help != null && re.IsMatch(help)) byText.Add(text, help, lib);
            }
            byHelp = bySignature.List.Count == 0 && byText.List.Count > 0;
            return byHelp ? byText.List : bySignature.List;
        }

        private sealed class Found
        {
            public readonly List<Hit> List = new List<Hit>();
            private readonly Dictionary<string, Hit> _byText = new Dictionary<string, Hit>(StringComparer.Ordinal);

            public void Add(string text, string help, string lib)
            {
                Hit h;
                if (!_byText.TryGetValue(text, out h)) { h = new Hit { Text = text }; _byText.Add(text, h); List.Add(h); }
                if (string.IsNullOrEmpty(h.Help)) h.Help = help;
                if (!h.Libs.Contains(lib)) h.Libs.Add(lib);
            }
        }

        private const int RegKindNone = 2; // só lê: nada é registrado no Windows

        [DllImport("oleaut32.dll", CharSet = CharSet.Unicode)]
        private static extern int LoadTypeLibEx(string file, int regKind, out ComTypes.ITypeLib lib);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern uint GetLongPathName(string path, StringBuilder result, uint size);
    }
}
