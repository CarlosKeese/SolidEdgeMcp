using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using SolidEdgeMcp.Setup;
using Xunit;

namespace SolidEdgeMcp.Tests
{
    /// <summary>Configurar IA: mexe em arquivo de outros programas, então o que não é nosso tem de sair igual, byte a byte.</summary>
    public class SetupTests : IDisposable
    {
        private const string Exe = @"C:\Users\José\App Data\SolidEdgeMcp\bin\SolidEdgeMcp.exe";
        private readonly string _home = Path.Combine(Path.GetTempPath(), "se mcp ação " + Guid.NewGuid().ToString("N").Substring(0, 6));
        private readonly JsonFormat _json = new JsonFormat();
        private readonly CodexFormat _toml = new CodexFormat();

        public SetupTests() { Directory.CreateDirectory(_home); }
        public void Dispose() { Directory.Delete(_home, true); }

        private string Put(string relative, string text)
        { var f = Path.Combine(_home, relative); Directory.CreateDirectory(Path.GetDirectoryName(f)); File.WriteAllText(f, text, new UTF8Encoding(false)); return f; }
        private AiClient Client(string name, SetupPaths p = null) { return AiClient.All(p ?? SetupPaths.Under(_home)).Single(c => c.Name.StartsWith(name)); }

        // ---------------------------------------------------------------- JSON

        [Theory]
        [InlineData("{\n  \"mcpServers\": {\n    \"outro\": { \"command\": \"C:\\\\a\\\\ação.exe\", \"n\": 1.0 }\n  },\n  \"z\": [1,2]\n}\n")]
        [InlineData("{\r\n\t\"a\": \"\\u00e7\",\r\n\t\"mcpServers\": {\r\n\t\t\"outro\": {}\r\n\t}\r\n}")]
        [InlineData("{\"mcpServers\":{\"outro\":{\"command\":\"x\"}}}")]
        public void Json_por_e_tirar_devolve_o_arquivo_igual(string text)
        {
            var with = _json.Set(text, Exe, false);
            Assert.Equal(Exe, _json.Read(with).Command); Assert.False(_json.Read(with).ReadOnly); Assert.Empty(_json.Read(with).Args);
            Assert.Equal(text, _json.Remove(with));
            Assert.Equal(with, _json.Set(with, Exe, false)); // de novo não muda nada
            Assert.True(_json.Read(_json.Set(with, Exe, true)).ReadOnly);
        }

        [Theory]
        [InlineData("")] [InlineData("  \r\n")] [InlineData("{}")] [InlineData("{ \"tema\": \"escuro\" }")] [InlineData("{\"mcpServers\": {}}")]
        public void Json_sem_servidores(string text)
        {
            var d = (Dictionary<string, object>)Json.Parse(_json.Set(text, Exe, false));
            Assert.Equal(Exe, Json.Str(Json.Obj(Json.Obj(d, "mcpServers"), "solid-edge"), "command"));
            if (text.Contains("tema")) Assert.Equal("escuro", Json.Str(d, "tema"));
        }

        [Theory]
        [InlineData("{ // nota\n \"mcpServers\": {} }")] [InlineData("{ \"a\": 1, }")] [InlineData("{ quebrado")] [InlineData("[]")] [InlineData("{\"mcpServers\": []}")]
        [InlineData("{\"mcpServers\": {}, \"mcpServers\": {}}")] [InlineData("{\"mcpServers\": {\"solid-edge\": 3}}")] [InlineData("{} {}")] [InlineData("{\"a\": 01}")]
        public void Json_duvidoso_e_recusado(string text) { Assert.Throws<SetupException>(() => _json.Set(text, Exe, false)); }

        [Fact]
        public void Json_tira_do_comeco_do_meio_e_do_fim()
        {
            Assert.Equal("{\"mcpServers\":{\"b\":1}}", _json.Remove("{\"mcpServers\":{\"solid-edge\":{\"command\":\"x\"},\"b\":1}}"));
            Assert.Equal("{\"mcpServers\":{\"a\":1,\"b\":1}}", _json.Remove("{\"mcpServers\":{\"a\":1,\"solid-edge\":{\"command\":\"x\"},\"b\":1}}"));
            Assert.Equal("{\"mcpServers\":{\"a\":1}}", _json.Remove("{\"mcpServers\":{\"a\":1,\"solid-edge\":{\"command\":\"x\"}}}"));
            Assert.Equal("{\"mcpServers\":{}}", _json.Remove("{\"mcpServers\":{\"solid-edge\":{\"command\":\"x\"}}}"));
        }

        [Fact]
        public void Json_mantem_o_que_o_usuario_acrescentou_na_entrada()
        {
            var t = _json.Set("{\"mcpServers\":{\"solid-edge\":{\"command\":\"D:/velho/SolidEdgeMcp.exe\",\"args\":[\"--se-pid\",\"8\"],\"timeout\":5,\"disabled\":true,\"env\":{\"SE_MCP_DATA\":\"D:\\\\x\",\"SE_MCP_MODE\":\"read\"}}}}", Exe, false);
            var e = _json.Read(t);
            Assert.Equal(new[] { "--se-pid", "8" }, e.Args); Assert.Equal(@"D:\x", e.Env["SE_MCP_DATA"]); Assert.False(e.ReadOnly);
            Assert.Contains("\"timeout\": 5", t); Assert.Contains("\"disabled\": false", t);
            Assert.Empty(_json.Read(_json.Set("{\"mcpServers\":{\"solid-edge\":{\"command\":\"node\",\"args\":[\"velho.js\"]}}}", Exe, false)).Args); // era outro programa
        }

        // ---------------------------------------------------------------- TOML do Codex

        private const string Toml = "model = \"gpt\" # nota\n\n[mcp_servers.outro]\ncommand = \"npx\"\nargs = [\n  \"a\",\n  \"[b]\"\n]\n\n[projects.'c:\\a[1]']\ntrust_level = \"trusted\"\n";

        [Theory]
        [InlineData(Toml)] [InlineData("instr = \"\"\"\n[mcp_servers.solid-edge]\ncommand = 'falso'\n\"\"\"\n")] [InlineData("a = 1\r\n[b]\r\nc = '''x\"'''\r\n")]
        public void Toml_por_e_tirar_devolve_o_resto_igual(string text)
        {
            Assert.Null(_toml.Read(text));
            var with = _toml.Set(text, Exe, false);
            Assert.StartsWith(text, with);
            Assert.Equal(Exe, _toml.Read(with).Command); Assert.False(_toml.Read(with).ReadOnly);
            Assert.Equal(with, _toml.Set(with, Exe, false));
            Assert.Equal(text, _toml.Remove(with).TrimEnd('\r', '\n') + (text.EndsWith("\r\n") ? "\r\n" : "\n"));
            Assert.Contains("tool_timeout_sec = 600", with);
        }

        [Fact]
        public void Toml_atualiza_no_lugar_e_mantem_o_que_e_do_usuario()
        {
            var t = _toml.Set("[mcp_servers.\"solid-edge\"]\ncommand = \"D:\\\\velho\\\\SolidEdgeMcp.exe\"\nargs = [\"--se-pid\", \"8\"]\ntool_timeout_sec = 90\nenabled = false\n\n[mcp_servers.solid-edge.env]\nSE_MCP_MODE = \"read\"\nX = 'y'\n\n[mcp_servers.solid-edge.tools.se_call]\napproval_mode = \"prompt\"\n\n# do outro\n[outro]\nz = 1\n", Exe, false);
            var e = _toml.Read(t);
            Assert.Equal(new[] { "--se-pid", "8" }, e.Args); Assert.Equal("y", e.Env["X"]); Assert.False(e.ReadOnly);
            Assert.Contains("tool_timeout_sec = 90", t); Assert.DoesNotContain("600", t); Assert.DoesNotContain("enabled", t);
            Assert.Contains("[mcp_servers.solid-edge.tools.se_call]\napproval_mode = \"prompt\"", t);
            Assert.EndsWith("# do outro\n[outro]\nz = 1\n", t);
            Assert.Equal("# do outro\n[outro]\nz = 1\n", _toml.Remove(t).TrimStart('\n'));
        }

        [Theory]
        [InlineData("mcp_servers = { a = 1 }")] [InlineData("[mcp_servers]\nsolid-edge = { command = 'x' }")] [InlineData("[mcp_servers]\nsolid-edge.command = 'x'")]
        [InlineData("mcp_servers.solid-edge.command = 'x'")] [InlineData("[mcp_servers.solid-edge]\ncommand = 'a'\n[mcp_servers.'solid-edge']\ncommand = 'b'")]
        [InlineData("a = \"\"\"sem fim")] [InlineData("a = [1")] [InlineData("[mcp_servers.solid-edge]\nenv = { A = 1 }")]
        public void Toml_duvidoso_e_recusado(string text) { Assert.Throws<SetupException>(() => _toml.Set(text, Exe, false)); }

        [Fact]
        public void Toml_nao_mistura_quebras_de_linha()
        {
            var t = _toml.Set("[mcp_servers.solid-edge]\r\ncommand = 'D:\\SolidEdgeMcp.exe'\r\nargs = [\r\n  '--se-pid',\r\n  '8',\r\n]\r\n", Exe, false);
            Assert.DoesNotContain("\n", t.Replace("\r\n", "")); Assert.Equal(new[] { "--se-pid", "8" }, _toml.Read(t).Args);
        }

        [Fact]
        public void Toml_caminho_com_apostrofo()
        { const string odd = @"C:\D'Ávila\SolidEdgeMcp.exe"; Assert.Equal(odd, _toml.Read(_toml.Set("", odd, true)).Command); }

        // ---------------------------------------------------------------- os programas

        [Fact]
        public void So_aparece_o_que_existe()
        {
            Assert.DoesNotContain(AiClient.All(SetupPaths.Under(_home)), c => c.Present);
            Put(@".gemini\antigravity\x", "");
            Assert.Equal(new[] { "Google Antigravity" }, AiClient.All(SetupPaths.Under(_home)).Where(c => c.Present).Select(c => c.Name)); // a pasta .gemini é dos dois
            Put(@".gemini\settings.json", "{}"); Put(@".codex\config.toml", ""); Put(@".cursor\x", ""); Put(@".copilot\x", "");
            Assert.Equal(5, AiClient.All(SetupPaths.Under(_home)).Count(c => c.Present));
        }

        [Theory]
        [InlineData("Codex", @".codex\config.toml", "model = 'x'\n")] [InlineData("Gemini", @".gemini\settings.json", "{\"a\":1}")] [InlineData("Google", @".gemini\config\mcp_config.json", "{}")]
        [InlineData("Cursor", @".cursor\mcp.json", "{\"mcpServers\":{\"b\":{}}}")] [InlineData("GitHub", @".copilot\mcp-config.json", "{}")]
        public void Liga_testa_o_estado_e_desliga(string name, string file, string text)
        {
            var f = Put(file, text);
            Assert.Equal(LinkState.Off, Client(name).Look(Exe).State);
            AiClient.Apply(Client(name).PlanOn(Exe, false));
            Assert.Equal(LinkState.On, Client(name).Look(Exe.ToUpperInvariant()).State);
            Assert.Equal(LinkState.OtherPath, Client(name).Look(@"C:\novo\SolidEdgeMcp.exe").State);
            Assert.Equal(text, File.ReadAllText(TextFile.BackupOf(f)));
            Assert.Empty(Client(name).PlanOn(Exe, false));
            AiClient.Apply(Client(name).PlanOff());
            Assert.Equal(LinkState.Off, Client(name).Look(Exe).State);
        }

        [Fact]
        public void Campos_que_cada_programa_pede()
        {
            Func<string, string> s = n => Client(n).Format.Snippet(Exe, false);
            Assert.Contains("\"timeoutSeconds\": 600", s("Google")); Assert.Contains("\"type\": \"stdio\"", s("Cursor"));
            Assert.Contains("\"tools\": [\"*\"]", s("GitHub")); Assert.DoesNotContain("type", s("Gemini"));
        }

        [Fact]
        public void Arquivo_mudado_com_a_janela_aberta_nao_e_sobrescrito()
        {
            var f = Put(@".cursor\mcp.json", "{}");
            var plan = Client("Cursor").PlanOn(Exe, false);
            File.WriteAllText(f, "{\"novo\":1}");
            Assert.Contains("mudou", Assert.Throws<SetupException>(() => AiClient.Apply(plan)).Message);
            Assert.Equal("{\"novo\":1}", File.ReadAllText(f));
        }

        [Fact]
        public void Arquivo_com_comentario_fica_como_esta_e_explica()
        {
            Put(@".gemini\settings.json", "{ // meu\n}");
            var i = Client("Gemini").Look(Exe);
            Assert.Equal(LinkState.Unreadable, i.State); Assert.Contains("comentário", i.Problem);
        }

        [Fact]
        public void BOM_continua_e_arquivo_fora_de_UTF8_e_recusado()
        {
            var f = Put(@".cursor\mcp.json", ""); File.WriteAllText(f, "{}", new UTF8Encoding(true));
            AiClient.Apply(Client("Cursor").PlanOn(Exe, false));
            Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, File.ReadAllBytes(f).Take(3));
            File.WriteAllBytes(f, new byte[] { (byte)'{', 0xE7, (byte)'}' });
            Assert.Equal(LinkState.Unreadable, Client("Cursor").Look(Exe).State);
        }

        [Fact]
        public void Claude_com_extensao_nao_e_duplicado_e_as_duas_instalacoes_recebem()
        {
            Put(@"AppData\Roaming\Claude\claude_desktop_config.json", "{}"); Put(@"AppData\Local\Claude-Data\claude_x\y", "");
            Assert.Equal(2, Client("Claude (").PlanOn(Exe, false).Count);
            Put(@"AppData\Local\Claude-Data\claude_x\Claude Extensions\local.mcpb.carlos.solid-edge\server\SolidEdgeMcp.exe", "");
            Assert.Equal(LinkState.Extension, Client("Claude (").Look(Exe).State);
        }

        [Fact]
        public void Claude_com_extensao_numa_pasta_e_arquivo_na_outra_nao_ganha_segunda_entrada()
        {
            var old = Put(@"AppData\Roaming\Claude\claude_desktop_config.json", _json.Set("{}", Exe, false));
            Put(@"AppData\Local\Claude-Data\claude_x\claude_desktop_config.json", "{}");
            Put(@"AppData\Local\Claude-Data\claude_x\Claude Extensions\local.mcpb.carlos.solid-edge\server\SolidEdgeMcp.exe", "");
            Assert.Equal(LinkState.On, Client("Claude (").Look(Exe).State);
            Assert.Equal(new[] { old }, Client("Claude (").PlanOn(Exe, true).Select(c => c.Path));
        }

        [Fact]
        public void Claude_Code_e_alterado_so_pelo_comando_dele()
        {
            var ran = new List<string>();
            var p = SetupPaths.Under(_home); p.ClaudeCli = () => "claude.exe"; p.Run = (exe, a) => { ran.Add(string.Join("|", a)); return ""; };
            var f = Put(".claude.json", "{\"mcpServers\":{}}");
            AiClient.Apply(Client("Claude Code", p).PlanOn(Exe, true));
            Assert.Equal(new[] { "mcp|add|--scope|user|solid-edge|-e|SE_MCP_MODE=read|--|" + Exe }, ran);
            Assert.Equal("{\"mcpServers\":{}}", File.ReadAllText(f));
            Put(".claude.json", _json.Set("{}", Exe, false)); ran.Clear();
            AiClient.Apply(Client("Claude Code", p).PlanOn(Exe, true)); AiClient.Apply(Client("Claude Code", p).PlanOff());
            Assert.Equal(3, ran.Count); Assert.Equal("mcp|remove|solid-edge|--scope|user", ran[0]); Assert.Equal(ran[0], ran[2]);
            p.ClaudeCli = () => null;
            Assert.Contains("claude mcp add", Assert.Throws<SetupException>(() => Client("Claude Code", p).PlanOn(Exe, false)).Message);
        }

        [Theory]
        [InlineData("simples", "simples")] [InlineData(@"C:\a b\", "\"C:\\a b\\\\\"")] [InlineData("a\"b", "\"a\\\"b\"")] [InlineData("", "\"\"")]
        public void Aspas_da_linha_de_comando(string raw, string quoted) { Assert.Equal(quoted, Cli.Quote(raw)); }

        [Fact]
        public void Lista_curta_entra_sai_e_nao_mexe_no_resto()
        {
            foreach (var f in new ConfigFormat[] { _json, _toml })
            {
                var plain = f.Set("", Exe, true); Assert.DoesNotContain("SE_MCP_TOOLS", plain); Assert.False(f.Read(plain).ShortList);
                var few = f.Set(plain, Exe, true, true); Assert.True(f.Read(few).ShortList); Assert.True(f.Read(few).ReadOnly);
                Assert.Equal(few, f.Set(few, Exe, true, true)); Assert.Equal(plain, f.Set(few, Exe, true));
                Assert.Contains("SE_MCP_TOOLS", f.Snippet(Exe, false, true));
            }
            var ran = new List<string>();
            var p = SetupPaths.Under(_home); p.ClaudeCli = () => "claude.exe"; p.Run = (exe, a) => { ran.Add(string.Join("|", a)); return ""; };
            Put(".claude.json", _json.Set("{}", Exe, false, true));
            AiClient.Apply(Client("Claude Code", p).PlanOn(Exe, false, true)); AiClient.Apply(Client("Claude Code", p).PlanOn(Exe, false));
            Assert.Equal("mcp|add|--scope|user|solid-edge|-e|SE_MCP_MODE=write|-e|SE_MCP_TOOLS=essencial|--|" + Exe, ran[1]);
            Assert.Equal("mcp|add|--scope|user|solid-edge|-e|SE_MCP_MODE=write|--|" + Exe, ran[3]);
        }

        [Fact]
        public void O_pacote_anuncia_todas_as_nativas()
        {
            var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "mcpb", "manifest.json"))) dir = dir.Parent;
            var m = (Dictionary<string, object>)Json.Parse(File.ReadAllText(Path.Combine(dir.FullName, "mcpb", "manifest.json")));
            var listed = Json.Arr(m, "tools").Cast<Dictionary<string, object>>().Select(t => Json.Str(t, "name")).OrderBy(n => n);
            Assert.Equal(Tools.Registry.All().Select(t => t.Name).Concat(new[] { "autoedm_chamar", "autoedm_ferramentas" }).Distinct().OrderBy(n => n), listed);
            Assert.Equal(Program.ServerVersion, Json.Str(m, "version"));
        }

        // ---------------------------------------------------------------- testar e desinstalar

        [Fact]
        public void Testar_sobe_o_servidor_com_o_que_esta_gravado()
        {
            var e = new ServerEntry { Command = typeof(Program).Assembly.Location };
            e.Env["SE_MCP_SE_PID"] = "x"; e.Env["SE_MCP_DATA"] = _home; // PID ilegível: nunca chega ao Solid Edge de verdade
            Assert.Contains("O servidor " + Program.ServerVersion + " funciona. O Solid Edge não", ServerProbe.Run(e));
            Assert.StartsWith("NÃO FUNCIONA", ServerProbe.Run(new ServerEntry { Command = Path.Combine(_home, "nada.exe") }));
        }

        [Fact]
        public void Testar_diz_se_a_IA_pode_alterar()
        {
            Func<string, string> say = json => ServerProbe.Describe("1", new Dictionary<string, object> { { "content", new object[] { new Dictionary<string, object> { { "text", json } } } } });
            Assert.Contains("só lê", say("{\"connected\":true,\"seVersion\":\"226\",\"writeAllowed\":false,\"activeDocument\":{\"name\":\"Placa\"}}"));
            Assert.Contains("pode alterar", say("{\"connected\":true,\"writeAllowed\":true}"));
        }

        [Fact]
        public void Desinstalar_tira_so_o_que_aponta_para_este_programa()
        {
            var mine = typeof(Program).Assembly.Location;
            var a = Put(@".cursor\mcp.json", _json.Set("{\"mcpServers\":{\"b\":{}}}", mine, false)); var b = Put(@".gemini\settings.json", _json.Set("{}", Exe, false));
            Assert.Equal(0, SetupMain.RemoveAll(_home));
            Assert.Equal("{\"mcpServers\":{\"b\":{}}}", File.ReadAllText(a)); Assert.Contains("solid-edge", File.ReadAllText(b));
        }
    }
}
