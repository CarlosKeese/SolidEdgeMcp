using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;

namespace SolidEdgeMcp.Setup
{
    /// <summary>Onde procurar. Nos testes, tudo aponta para uma pasta temporária.</summary>
    internal sealed class SetupPaths
    {
        public string Home, Roaming, Local, CodexHome, CopilotHome, ClaudeHome;
        /// <summary>claude.exe ou claude.cmd; null = não achado.</summary>
        public Func<string> ClaudeCli;
        /// <summary>Programa e argumentos; devolve a saída e lança SetupException se falhar.</summary>
        public Func<string, string[], string> Run = Cli.Run;

        public static SetupPaths ThisUser()
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return new SetupPaths
            {
                Home = home,
                Roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                Local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                CodexHome = FromEnv("CODEX_HOME"), CopilotHome = FromEnv("COPILOT_HOME"), ClaudeHome = FromEnv("CLAUDE_CONFIG_DIR"),
                ClaudeCli = () => Cli.FindClaude(home)
            };
        }

        /// <summary>Só esta pasta, sem variável de ambiente nem o claude de verdade.</summary>
        public static SetupPaths Under(string home)
        { return new SetupPaths { Home = home, Roaming = Path.Combine(home, @"AppData\Roaming"), Local = Path.Combine(home, @"AppData\Local"), ClaudeCli = () => null }; }

        private static string FromEnv(string name) { var v = Environment.GetEnvironmentVariable(name); return string.IsNullOrWhiteSpace(v) ? null : v; }
    }

    internal enum LinkState
    {
        Off, On,
        /// <summary>Ligado a outro executável: instalação antiga ou cópia de desenvolvimento.</summary>
        OtherPath,
        /// <summary>Extensão do Claude: quem cuida dela é o Claude e o instalador.</summary>
        Extension,
        /// <summary>Há arquivo, mas não dá para ler ou alterar com segurança.</summary>
        Unreadable
    }

    internal sealed class LinkInfo
    {
        public LinkState State;
        public ServerEntry Entry;
        /// <summary>Também há entrada em arquivo (só interessa com a extensão).</summary>
        public bool InFile;
        public string Problem;
    }

    /// <summary>Uma alteração já calculada, ainda não gravada.</summary>
    internal sealed class Change
    {
        public string Path, Before, After;
        public bool Bom;
        /// <summary>Em vez de gravar arquivo, o que rodar (Claude Code).</summary>
        public Action Command;
    }

    internal class AiClient
    {
        public string Name;
        /// <summary>O que fazer para o programa perceber a mudança.</summary>
        public string Next;
        public ConfigFormat Format;
        /// <summary>Um por instalação do programa (o Claude pode ter duas).</summary>
        public List<string> Files = new List<string>();
        public bool Present;
        /// <summary>Servidor dentro da extensão do Claude.</summary>
        public string ExtensionExe;
        /// <summary>Arquivos do Claude que já usa a extensão: pôr entrada neles duplicaria o servidor.</summary>
        public readonly HashSet<string> Covered = new HashSet<string>();

        public virtual LinkInfo Look(string exe)
        {
            var r = new LinkInfo();
            try
            {
                foreach (var f in Files)
                {
                    bool bom;
                    var e = Format.Read(TextFile.Read(f, out bom));
                    if (e == null) continue;
                    r.InFile = true;
                    if (r.Entry != null && r.State == LinkState.OtherPath) continue;
                    r.Entry = e;
                    r.State = SamePath(e.Command, exe) ? LinkState.On : LinkState.OtherPath;
                }
            }
            catch (SetupException ex) { r.State = LinkState.Unreadable; r.Problem = ex.Message; }
            if (ExtensionExe != null && r.State == LinkState.Off) r.State = LinkState.Extension;
            return r;
        }

        public virtual List<Change> PlanOn(string exe, bool readOnly, bool shortList = false) { return Plan((f, t) => Covered.Contains(f) && Format.Read(t) == null ? t : Format.Set(t, exe, readOnly, shortList)); }
        public virtual List<Change> PlanOff() { return Plan((f, t) => Format.Remove(t)); }

        private List<Change> Plan(Func<string, string, string> edit)
        {
            var r = new List<Change>();
            foreach (var f in Files)
            {
                bool bom;
                var before = TextFile.Read(f, out bom);
                var after = edit(f, before);
                if (after != before) r.Add(new Change { Path = f, Before = before, After = after, Bom = bom });
            }
            return r;
        }

        /// <summary>Confere tudo antes de gravar o primeiro: se algum arquivo mudou desde a leitura, nada é gravado.</summary>
        public static void Apply(List<Change> changes)
        {
            foreach (var c in changes.Where(x => x.Command == null))
            {
                bool bom;
                if (TextFile.Read(c.Path, out bom) != c.Before) throw new SetupException("O arquivo mudou enquanto a janela estava aberta. Nada foi gravado; tente de novo.\n" + c.Path);
            }
            foreach (var c in changes)
                if (c.Command != null) c.Command(); else TextFile.Write(c.Path, c.After, c.Bom);
        }

        protected static bool SamePath(string a, string b)
        { return string.Equals((a ?? "").Replace('/', '\\').Trim(), (b ?? "").Trim(), StringComparison.OrdinalIgnoreCase); }

        // ---------------------------------------------------------------- os programas (formatos conferidos em 2026-12-25; fontes no plano)

        public static List<AiClient> All(SetupPaths p)
        {
            var list = new List<AiClient>();

            var claude = new AiClient { Name = "Claude (aplicativo)", Format = new JsonFormat(), Next = "Feche o Claude por completo (inclusive perto do relógio) e abra de novo." };
            var dirs = new List<string> { Path.Combine(p.Roaming, "Claude") };
            try { dirs.AddRange(Directory.GetDirectories(Path.Combine(p.Local, "Claude-Data"))); } catch { } // versão da Microsoft Store
            foreach (var d in dirs.Where(Directory.Exists))
            {
                claude.Files.Add(Path.Combine(d, "claude_desktop_config.json"));
                var ext = Path.Combine(d, @"Claude Extensions\local.mcpb.carlos.solid-edge\server\SolidEdgeMcp.exe");
                if (File.Exists(ext)) { claude.ExtensionExe = ext; claude.Covered.Add(claude.Files.Last()); }
            }
            claude.Present = claude.Files.Count > 0;
            list.Add(claude);

            list.Add(new ClaudeCode(p));

            var codex = p.CodexHome ?? Path.Combine(p.Home, ".codex");
            list.Add(One("Codex", codex, "config.toml", new CodexFormat(), "Abra uma conversa nova no Codex."));

            var gemini = Path.Combine(p.Home, ".gemini");
            var g = One("Gemini CLI", gemini, "settings.json", new JsonFormat(), "Abra o Gemini CLI de novo.");
            g.Present = File.Exists(g.Files[0]); // a pasta também é do Antigravity
            list.Add(g);

            var anti = One("Google Antigravity", Path.Combine(gemini, "config"), "mcp_config.json",
                new JsonFormat(new Dictionary<string, object> { { "timeoutSeconds", 600 } }), "Reinicie o servidor 'solid-edge' na lista de MCP do Antigravity, ou abra-o de novo.");
            anti.Present = anti.Present || Directory.Exists(Path.Combine(gemini, "antigravity")) || Directory.Exists(Path.Combine(gemini, "antigravity-cli"));
            list.Add(anti);

            list.Add(One("Cursor / Grok Build", Path.Combine(p.Home, ".cursor"), "mcp.json",
                new JsonFormat(new Dictionary<string, object> { { "type", "stdio" } }), "Feche o programa e abra de novo."));

            list.Add(One("GitHub Copilot (VS Code e CLI)", p.CopilotHome ?? Path.Combine(p.Home, ".copilot"), "mcp-config.json",
                new JsonFormat(new Dictionary<string, object> { { "type", "stdio" }, { "tools", new object[] { "*" } } }), "Abra uma conversa nova; o VS Code pode pedir para confiar no servidor."));
            return list;
        }

        private static AiClient One(string name, string dir, string file, ConfigFormat format, string next)
        { return new AiClient { Name = name, Format = format, Next = next, Present = Directory.Exists(dir), Files = { Path.Combine(dir, file) } }; }
    }

    /// <summary>O ~/.claude.json é regravado o tempo todo pelo próprio Claude Code: aqui só se lê, e quem altera é o comando dele.</summary>
    internal sealed class ClaudeCode : AiClient
    {
        private readonly SetupPaths _p;

        public ClaudeCode(SetupPaths p)
        {
            _p = p; Name = "Claude Code"; Format = new JsonFormat(); Next = "Abra uma sessão nova do Claude Code.";
            Files.Add(Path.Combine(p.ClaudeHome ?? p.Home, ".claude.json"));
            Present = File.Exists(Files[0]) || p.ClaudeCli() != null;
        }

        public override List<Change> PlanOn(string exe, bool readOnly, bool shortList = false)
        {
            var cli = Need(CommandLine(exe, readOnly, shortList));
            var old = Look(exe).Entry;
            var add = new List<string> { "mcp", "add", "--scope", "user", Program.ServerName };
            if (old != null) foreach (var v in old.Env.Where(v => v.Key != ServerEntry.Mode && v.Key != ServerEntry.Tools)) { add.Add("-e"); add.Add(v.Key + "=" + v.Value); }
            add.Add("-e"); add.Add(ServerEntry.Mode + "=" + ServerEntry.ModeValue(readOnly));
            if (shortList) { add.Add("-e"); add.Add(ServerEntry.Tools + "=" + ServerEntry.Essential); }
            add.Add("--"); add.Add(exe);
            if (old != null && ServerEntry.IsOurs(old.Command)) add.AddRange(old.Args);
            return Do(() =>
            {
                if (old != null) _p.Run(cli, RemoveArgs);
                _p.Run(cli, add.ToArray());
            });
        }

        public override List<Change> PlanOff()
        {
            var cli = Need("claude " + string.Join(" ", RemoveArgs));
            return Look("").Entry == null ? new List<Change>() : Do(() => _p.Run(cli, RemoveArgs));
        }

        public static string CommandLine(string exe, bool readOnly, bool shortList = false)
        { return "claude mcp add --scope user " + Program.ServerName + " -e " + ServerEntry.Mode + "=" + ServerEntry.ModeValue(readOnly) + (shortList ? " -e " + ServerEntry.Tools + "=" + ServerEntry.Essential : "") + " -- \"" + exe + "\""; }

        private static readonly string[] RemoveArgs = { "mcp", "remove", Program.ServerName, "--scope", "user" };
        private List<Change> Do(Action a) { return new List<Change> { new Change { Path = Files[0], Command = a } }; }
        private string Need(string byHand)
        {
            var cli = _p.ClaudeCli();
            if (cli == null) throw new SetupException("Não achei o comando 'claude'. Num terminal em que ele funcione, rode:\n" + byHand);
            return cli;
        }
    }

    internal static class TextFile
    {
        public static string Read(string path, out bool bom)
        {
            bom = false;
            if (!File.Exists(path)) return "";
            byte[] b;
            try { b = File.ReadAllBytes(path); }
            catch (Exception ex) { throw new SetupException("Não consegui ler o arquivo: " + ex.Message); }
            bom = b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF;
            try { return new UTF8Encoding(false, true).GetString(b, bom ? 3 : 0, b.Length - (bom ? 3 : 0)); }
            catch (DecoderFallbackException) { throw new SetupException("O arquivo não está em UTF-8."); }
        }

        /// <summary>A cópia tem nome próprio, para não apagar um .bak que já era do usuário.</summary>
        public static void Write(string path, string text, bool bom)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                if (File.Exists(path)) File.Copy(path, BackupOf(path), true);
                File.WriteAllText(path, text, new UTF8Encoding(bom));
            }
            catch (Exception ex) { throw new SetupException("Não consegui gravar " + path + ": " + ex.Message); }
        }

        public static string BackupOf(string path) { return path + ".solid-edge.bak"; }
    }

    internal static class Cli
    {
        public static string FindClaude(string home)
        {
            foreach (var d in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';').Concat(new[] { Path.Combine(home, @".local\bin") }))
                foreach (var n in new[] { "claude.exe", "claude.cmd" })
                    try { var f = Path.Combine(d.Trim().Trim('"'), n); if (d.Trim().Length > 0 && File.Exists(f)) return f; } catch (ArgumentException) { }
            try
            {
                return Directory.GetDirectories(Path.Combine(home, @".vscode\extensions"), "anthropic.claude-code-*")
                    .OrderByDescending(Directory.GetLastWriteTimeUtc).Select(x => Path.Combine(x, @"resources\native-binary\claude.exe")).FirstOrDefault(File.Exists);
            }
            catch { return null; }
        }

        /// <summary>Sem janela e com a entrada e as saídas redirecionadas. Aceita também o claude.cmd do npm.</summary>
        public static ProcessStartInfo StartInfo(string program, IEnumerable<string> args)
        {
            var line = string.Join(" ", args.Select(Quote));
            var si = program.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase)
                ? new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/d /s /c \"" + Quote(program) + " " + line + "\"")
                : new ProcessStartInfo(program, line);
            si.UseShellExecute = false; si.CreateNoWindow = true; si.RedirectStandardInput = si.RedirectStandardOutput = si.RedirectStandardError = true;
            si.StandardOutputEncoding = si.StandardErrorEncoding = Encoding.UTF8;
            return si;
        }

        public static string Run(string program, string[] args)
        {
            var si = StartInfo(program, args);
            si.WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var text = new StringBuilder();
            using (var p = new Process { StartInfo = si })
            {
                DataReceivedEventHandler take = (s, e) => { if (e.Data != null) lock (text) text.AppendLine(e.Data); };
                p.OutputDataReceived += take; p.ErrorDataReceived += take;
                try { p.Start(); } catch (Exception ex) { throw new SetupException("Não consegui rodar " + program + ": " + ex.Message); }
                p.StandardInput.Close(); p.BeginOutputReadLine(); p.BeginErrorReadLine();
                if (!p.WaitForExit(60000)) { try { p.Kill(); } catch { } throw new SetupException("O comando do Claude Code não terminou em 60 s."); }
                p.WaitForExit();
                string all; lock (text) all = text.ToString().Trim();
                if (p.ExitCode != 0) throw new SetupException("O comando do Claude Code falhou: " + all);
                return all;
            }
        }

        /// <summary>Regra de aspas do CommandLineToArgvW.</summary>
        internal static string Quote(string a)
        {
            if (a.Length > 0 && a.IndexOfAny(new[] { ' ', '\t', '"', '&', '^', '(', ')' }) < 0) return a;
            var b = new StringBuilder("\""); int slashes = 0;
            foreach (var c in a)
            {
                if (c == '\\') { slashes++; continue; }
                b.Append('\\', c == '"' ? slashes * 2 + 1 : slashes).Append(c); slashes = 0;
            }
            return b.Append('\\', slashes * 2).Append('"').ToString();
        }
    }
}
