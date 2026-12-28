using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using SolidEdgeMcp.AutoEdm;
using SolidEdgeMcp.Com;
using SolidEdgeMcp.Tools;
using Xunit;

namespace SolidEdgeMcp.Tests
{
    /// <summary>
    /// A skill solid-edge-mcp vem de outro repositório e fala deste código: o que ela e as instruções citam tem de existir aqui.
    /// A CI do solid-edge-skills roda estes testes com o texto novo.
    /// </summary>
    public class OperatingSkillTests
    {
        private static readonly SkillGuide G = SkillGuide.Embedded;
        private static readonly string Skill = G.Chapters.Single(c => c.Id == SkillGuide.Operate).Text;
        private static readonly Dictionary<string, ToolDef> Tools = Registry.All()
            .Concat(new AutoEdmTools(new AutoEdmBridge("pipe-que-nao-existe"), Registry.All().Select(t => t.Name)).Fixed()).ToDictionary(t => t.Name);
        private static readonly string Source = string.Join("\n", Directory.GetFiles(Path.Combine(Repo(), "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => Path.GetFileName(f) != "Instructions.cs").Select(File.ReadAllText));

        private static string Repo()
        {
            var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            while (!File.Exists(Path.Combine(dir!.FullName, "SolidEdgeMcp.csproj"))) dir = dir.Parent;
            return dir.FullName;
        }

        private static Dictionary<string, object> Properties(Dictionary<string, object> schema) => Json.Obj(schema, "properties") ?? new Dictionary<string, object>();
        private static IEnumerable<string> Found(string text, string pattern) => Regex.Matches(text, pattern).Cast<Match>().Select(m => m.Groups[1].Value).Distinct();
        private static string NoCode(string text) => Regex.Replace(text, "```.*?```", "", RegexOptions.Singleline);

        // ---------------------------------------------------------------- o que o texto cita e não existe

        /// <summary>Ferramenta que não é nativa. Pega também nome do AutoEDM: a lista dele não se mantém na skill.</summary>
        private static List<string> UnknownTools(string text) => Found(text, @"\b((?:se|autoedm)_[a-z_]*[a-z])\b").Where(n => !Tools.ContainsKey(n)).ToList();

        /// <summary>Argumento escrito como se_x(arg, arg).</summary>
        private static List<string> UnknownArguments(string text) =>
            Regex.Matches(text, @"\b((?:se|autoedm)_[a-z_]+)\(([^)]*)\)").Cast<Match>().Where(m => Tools.ContainsKey(m.Groups[1].Value))
                .SelectMany(m => m.Groups[2].Value.Split(',').Select(a => a.Trim()).Where(a => !Properties(Tools[m.Groups[1].Value].InputSchema).ContainsKey(a)).Select(a => m.Groups[1].Value + "(" + a + ")")).ToList();

        /// <summary>Campo ou valor entre crases: argumento de alguma ferramenta, ou texto que o servidor escreve.</summary>
        private static List<string> UnknownFields(string text) =>
            Found(NoCode(text), @"`(\$?[a-z][A-Za-z_]*)`").Where(n => !Regex.IsMatch(n, "^(ig|se)[A-Z]") && !Tools.ContainsKey(n))
                .Where(n => !Tools.Values.Any(t => Properties(t.InputSchema).ContainsKey(n)) && !Source.Contains("\"" + n + "\"")).ToList();

        /// <summary>Primeira coluna da tabela de erros: pedaços das mensagens do servidor.</summary>
        private static List<string> UnknownMessages(string text)
        {
            var part = Regex.Match(text, @"\n## Errors\n(.*?)(\n## |$)", RegexOptions.Singleline).Groups[1].Value;
            var cited = part.Split('\n').Where(l => l.StartsWith("| `")).SelectMany(l => Found(l.Split('|')[1], "`([^`]+)`")).ToList();
            Assert.True(cited.Count > 10, "a tabela de erros mudou de forma");
            return cited.Where(m => !Source.Contains(m)).ToList();
        }

        private static List<string> UnknownSubjects(string text) =>
            Found(text, @"`(solid-edge-[a-z]+(?:/[a-z-]+)?)`").Where(id => G.Chapters.All(c => c.Id != id)).ToList();

        [Fact] public void Ferramentas_citadas_existem() { Assert.Empty(UnknownTools(Skill)); }
        [Fact] public void Argumentos_citados_existem() { Assert.Empty(UnknownArguments(Skill)); }
        [Fact] public void Campos_citados_existem() { Assert.Empty(UnknownFields(Skill)); }
        [Fact] public void Mensagens_de_erro_citadas_sao_as_do_servidor() { Assert.Empty(UnknownMessages(Skill)); }
        [Fact] public void Assuntos_citados_abrem_na_se_guia() { Assert.Empty(UnknownSubjects(Skill)); }

        /// <summary>O exemplo de lote passa pela conferência do próprio se_batch e só para na trava, antes de executar.</summary>
        [Fact]
        public void Exemplo_de_lote_e_valido()
        {
            var args = (Dictionary<string, object>)Json.Parse(Regex.Match(Skill, "```json\n(.*?)```", RegexOptions.Singleline).Groups[1].Value);
            Assert.False(Config.AllowWrite);
            Assert.StartsWith("Lote recusado, nada foi executado. Operação 1: o método 'AddParallelByDistance'", Assert.Throws<SeToolException>(() => Tools["se_batch"].StepHandler(args, null, null)).Message);
        }

        /// <summary>Os testes acima não valem nada se deixarem passar o errado.</summary>
        [Fact]
        public void O_errado_e_pego()
        {
            Assert.Equal(new[] { "se_modelar", "se_medir" }, UnknownTools("`se_modelar`, se_status, se_medir(x)"));
            Assert.Equal(new[] { "se_get(caminho)" }, UnknownArguments("se_get(caminho), se_relate(kind, face1)"));
            Assert.Equal(new[] { "conferido", "$lista" }, UnknownFields("`conferido` `conferencia` `$lista` `$array` `igFeatureOK`"));
            Assert.Equal(new[] { "solid-edge-com/erros" }, UnknownSubjects("`solid-edge-com/erros` `solid-edge-com/errors`"));
        }

        // ---------------------------------------------------------------- como a se_guia a entrega

        [Fact]
        public void A_se_guia_entrega_a_skill_inteira_e_sem_a_nota_de_CSharp()
        {
            Assert.Equal(Skill, G.Answer("solid-edge-mcp", null, null));
            Assert.StartsWith("(Skill escrita para quem programa em C#", G.Answer("solid-edge-mold", null, null));
        }

        [Fact]
        public void E_a_primeira_do_indice()
        {
            var t = G.Answer(null, null, null);
            Assert.InRange(t.IndexOf("\nsolid-edge-mcp — ", StringComparison.Ordinal), 0, t.IndexOf("\nsolid-edge-addin — ", StringComparison.Ordinal));
        }

        [Fact]
        public void A_busca_manda_ler_a_skill_ate_ela_ser_lida()
        {
            using (var s = typeof(SkillGuide).Assembly.GetManifestResourceStream("skills.zip"))
            {
                var g = new SkillGuide(s);
                Assert.StartsWith("Ainda não leu como operar", g.Answer(null, null, "thread"));
                g.Answer("solid-edge-com/errors", null, null);
                Assert.StartsWith("Ainda não leu como operar", g.Answer(null, null, "xyzzyqwerty"));
                g.Answer(SkillGuide.Operate, null, null);
                Assert.DoesNotContain("Ainda não leu", g.Answer(null, null, "thread"));
            }
        }

        /// <summary>Tudo o que ela cita como membro da API, perguntado do jeito que o se_api_search pergunta.</summary>
        [Fact]
        public void Nao_entra_nas_notas_da_busca()
        {
            var types = new[] { "Face", "Occurrence", "HoleData", "View", "PartDocument", "ProfileSets", "Profiles", "Holes", "Body" };
            var members = Found(Skill, @"`(?:[A-Za-z]+\.)*([A-Z][A-Za-z]+)`").SelectMany(m => types.Select(t => t + "." + m)).ToList();
            Assert.Contains("HoleData.BottomAngle", members);
            foreach (var m in members) Assert.DoesNotContain(G.Notes(new[] { m }), n => n.Contains("assunto='solid-edge-mcp"));
        }

        // ---------------------------------------------------------------- instruções do servidor

        [Fact]
        public void Instrucoes_cabem_em_todo_cliente()
        {
            Assert.True(Instructions.Text.Length <= 2000, Instructions.Text.Length + " caracteres"); // o Claude Code antigo cortava em 2048
            Assert.InRange(Instructions.Text.Replace("\r\n", "\n").IndexOf("\n3. ", StringComparison.Ordinal), 1, 512); // Codex: o começo tem de bastar
        }

        [Fact]
        public void Instrucoes_apontam_para_a_skill_e_so_citam_o_que_ela_explica()
        {
            Assert.Contains("se_guia com assunto='" + SkillGuide.Operate + "'", Instructions.Text);
            Assert.Empty(UnknownTools(Instructions.Text));
            foreach (var tool in Found(Instructions.Text, @"\b((?:se|autoedm)_[a-z_]*[a-z])\b")) Assert.Contains("`" + tool, Skill);
            foreach (var field in Found(Instructions.Text, "'([A-Za-z]+)'").Concat(new[] { "writeAllowed" })) Assert.Contains("`" + field + "`", Skill);
        }
    }
}
