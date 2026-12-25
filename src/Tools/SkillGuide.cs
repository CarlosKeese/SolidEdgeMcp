using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

namespace SolidEdgeMcp.Tools
{
    /// <summary>
    /// As skills do Solid Edge para quem não sabe carregar skill: qualquer cliente que chame ferramenta lê por aqui.
    /// O texto vem embutido no exe (recursos\skills.zip, gerado por tools\atualizar-skills.ps1 a partir de uma revisão do
    /// repositório solid-edge-skills). Nada é corrigido aqui: a fonte é só aquele repositório.
    /// </summary>
    internal sealed class SkillGuide
    {
        /// <summary>Capítulo maior que isto volta como lista de seções, para não encher a conversa.</summary>
        public const int WholeLimit = 12000;
        private const string ResourceName = "skills.zip";
        private const string Note = "(Skill escrita para quem programa em C#. Com as ferramentas daqui: ler um caminho = se_get; ver assinaturas = se_inspect e "
            + "se_api_search; chamar método ou gravar propriedade = se_call, com {\"$out\":...} no lugar de ref/out e {\"$array\":...} no lugar de array tipado.)";

        internal sealed class Section { public string Title, Text; }

        internal sealed class Chapter
        {
            /// <summary>"solid-edge-com" (o SKILL.md) ou "solid-edge-com/errors".</summary>
            public string Id;
            public string Title;
            public string Text;
            public List<Section> Sections;
        }

        public readonly List<Chapter> Chapters = new List<Chapter>();
        /// <summary>Revisão do repositório de onde o texto saiu.</summary>
        public readonly string Source;

        private static readonly Lazy<SkillGuide> Lazy = new Lazy<SkillGuide>(() =>
        {
            using (var s = typeof(SkillGuide).Assembly.GetManifestResourceStream(ResourceName)) return new SkillGuide(s);
        });
        public static SkillGuide Embedded { get { return Lazy.Value; } }

        public SkillGuide(Stream zip)
        {
            using (var z = new ZipArchive(zip, ZipArchiveMode.Read))
                foreach (var e in z.Entries.OrderBy(x => x.FullName, StringComparer.Ordinal))
                {
                    string text;
                    using (var r = new StreamReader(e.Open(), Encoding.UTF8)) text = r.ReadToEnd().Replace("\r\n", "\n");
                    if (e.FullName == "skills.json")
                    {
                        var j = (Dictionary<string, object>)Json.Parse(text);
                        Source = Json.Str(j, "repositorio") + " @ " + Json.Str(j, "commit", "").Substring(0, 7) + " (" + Json.Str(j, "data") + ")";
                    }
                    else if (e.FullName.EndsWith(".md", StringComparison.Ordinal)) Chapters.Add(Parse(e.FullName, text));
                }
        }

        public static IEnumerable<ToolDef> Defs()
        {
            yield return new ToolDef
            {
                Name = "se_guia",
                Title = "Guia do Solid Edge",
                Description = "Consulta as skills do Solid Edge: receitas medidas, armadilhas e erros da API (peça, montagem, furos, superfícies, desenho, molde, malha, animação). "
                    + "Sem argumentos, mostra os assuntos. Use ANTES de se_call quando não tiver certeza de como fazer, ou ao receber um erro COM. "
                    + "Se você já tem a skill solid-edge-com carregada, não precisa desta.",
                InputSchema = Schema.Object(
                    "assunto", Schema.Str("Assunto da lista, ex.: 'solid-edge-com/errors'. Assunto longo devolve a lista de seções."),
                    "secao", Schema.Str("Número ou parte do título de uma seção do assunto"),
                    "busca", Schema.Str("Palavras a procurar em tudo. O texto está em INGLÊS: use termos em inglês, nomes da API ou códigos de erro (ex.: 'AddFiniteExtrudedProtrusion', '0x80020005', 'thread')")),
                NoQueue = true,
                Handler = a => Embedded.Answer(Json.Str(a, "assunto"), Json.Str(a, "secao"), Json.Str(a, "busca"))
            };
        }

        public string Answer(string topic, string section, string search)
        {
            if (!string.IsNullOrWhiteSpace(search)) return Search(search, topic);
            if (string.IsNullOrWhiteSpace(topic)) return Index();
            var c = Find(topic);
            if (string.IsNullOrWhiteSpace(section))
                return c.Text.Length <= WholeLimit ? Note + "\n\n" + c.Text
                     : "'" + c.Id + "' é longo (" + c.Text.Length + " caracteres). Peça uma seção com 'secao':\n" + SectionList(c);
            return Note + "\n\n" + FindSection(c, section.Trim()).Text;
        }

        private string Index()
        {
            var sb = new StringBuilder("Skills do Solid Edge, de " + Source + ". Peça um assunto com 'assunto' ou procure com 'busca' (em inglês).\n");
            foreach (var c in Chapters)
                sb.Append(c.Id.IndexOf('/') < 0 ? "\n" : "  ").Append(c.Id).Append(" — ").Append(c.Title).Append('\n');
            return sb.Append('\n').Append(Note).ToString();
        }

        private Chapter Find(string topic)
        {
            var t = topic.Trim();
            if (t.EndsWith(".md", StringComparison.OrdinalIgnoreCase)) t = t.Substring(0, t.Length - 3);
            t = t.Replace("/references/", "/");
            var c = Chapters.FirstOrDefault(x => string.Equals(x.Id, t, StringComparison.OrdinalIgnoreCase))
                 ?? Chapters.FirstOrDefault(x => x.Id.EndsWith("/" + t, StringComparison.OrdinalIgnoreCase));
            if (c == null) throw new Com.SeToolException("Não há o assunto '" + topic + "'. Assuntos: " + string.Join(", ", Chapters.Select(x => x.Id)) + ".");
            return c;
        }

        private static Section FindSection(Chapter c, string wanted)
        {
            int n;
            var s = int.TryParse(wanted, out n) ? c.Sections.ElementAtOrDefault(n - 1)
                  : c.Sections.FirstOrDefault(x => Plain(x.Title).Contains(Plain(wanted)));
            if (s == null) throw new Com.SeToolException("'" + c.Id + "' não tem a seção '" + wanted + "'. Seções:\n" + SectionList(c));
            return s;
        }

        private static string SectionList(Chapter c)
        {
            return string.Join("\n", c.Sections.Select((s, i) => "  " + (i + 1) + ". " + s.Title + " (" + s.Text.Length + ")"));
        }

        private string Search(string search, string topic)
        {
            var words = Plain(search).Split(new[] { ' ', '\t', '\n' }, StringSplitOptions.RemoveEmptyEntries).Distinct().ToArray();
            var where = string.IsNullOrWhiteSpace(topic) ? Chapters : new List<Chapter> { Find(topic) };
            var hits = new List<Hit>();
            foreach (var c in where)
                for (int i = 0; i < c.Sections.Count; i++)
                {
                    var text = Plain(c.Sections[i].Text); var title = Plain(c.Sections[i].Title);
                    var h = new Hit { Chapter = c, Number = i + 1 };
                    foreach (var w in words)
                    {
                        int n = Count(text, w);
                        if (n == 0) continue;
                        h.Words++; h.Score += Math.Min(n, 5) + (title.Contains(w) ? 5 : 0);
                    }
                    if (h.Words > 0) hits.Add(h);
                }
            if (hits.Count == 0) return "Nada com '" + search + "'. O texto está em inglês: tente termos em inglês, o nome da API ou o código do erro.";
            int best = hits.Max(h => h.Words);
            var top = hits.Where(h => h.Words == best).OrderByDescending(h => h.Score).Take(8).ToList();
            var sb = new StringBuilder(best < words.Length ? "Nenhuma seção tem todas as palavras; estas têm " + best + " de " + words.Length + ":\n" : "");
            foreach (var h in top)
            {
                var s = h.Chapter.Sections[h.Number - 1];
                sb.Append("\nassunto='").Append(h.Chapter.Id).Append("' secao='").Append(h.Number).Append("' — ").Append(s.Title).Append("\n  ").Append(Snippet(s.Text, words)).Append('\n');
            }
            return sb.ToString().TrimStart('\n');
        }

        private sealed class Hit { public Chapter Chapter; public int Number, Words, Score; }

        private static int Count(string text, string w)
        {
            int n = 0;
            for (int i = text.IndexOf(w, StringComparison.Ordinal); i >= 0; i = text.IndexOf(w, i + w.Length, StringComparison.Ordinal)) n++;
            return n;
        }

        private static string Snippet(string text, string[] words)
        {
            // Plain não muda o comprimento, então o índice vale nos dois textos.
            var plain = Plain(text);
            int at = words.Select(w => plain.IndexOf(w, StringComparison.Ordinal)).Where(i => i >= 0).DefaultIfEmpty(0).Min();
            int from = Math.Max(0, at - 80), len = Math.Min(240, text.Length - from);
            return (from > 0 ? "…" : "") + text.Substring(from, len).Replace('\n', ' ') + (from + len < text.Length ? "…" : "");
        }

        /// <summary>Minúsculas e sem acento, caractere a caractere: o comprimento não muda.</summary>
        internal static string Plain(string s)
        {
            var a = s.ToCharArray();
            for (int i = 0; i < a.Length; i++)
            {
                if (a[i] > 127 && !char.IsSurrogate(a[i])) a[i] = a[i].ToString().Normalize(NormalizationForm.FormD)[0];
                a[i] = char.ToLowerInvariant(a[i]);
            }
            return new string(a);
        }

        /// <summary>"solid-edge-com/references/errors.md" → capítulo, com uma seção por "## ".</summary>
        private static Chapter Parse(string path, string text)
        {
            var c = new Chapter { Id = path.Substring(0, path.Length - 3).Replace("/references/", "/").Replace("/SKILL", "") };
            if (text.StartsWith("---\n", StringComparison.Ordinal)) // cabeçalho YAML: serve a quem carrega skill
            {
                int end = text.IndexOf("\n---\n", 3, StringComparison.Ordinal);
                if (end > 0) text = text.Substring(end + 5);
            }
            c.Text = text.Trim();
            c.Sections = new List<Section>();
            var cur = new StringBuilder(); string title = "Abertura"; bool code = false;
            Action close = () => { if (cur.ToString().Trim().Length > 0) c.Sections.Add(new Section { Title = title, Text = cur.ToString().Trim() }); cur.Clear(); };
            foreach (var line in c.Text.Split('\n'))
            {
                if (line.TrimStart().StartsWith("```", StringComparison.Ordinal)) code = !code;
                else if (!code && c.Title == null && line.StartsWith("# ", StringComparison.Ordinal)) c.Title = line.Substring(2).Trim();
                else if (!code && line.StartsWith("## ", StringComparison.Ordinal)) { close(); title = line.Substring(3).Trim(); }
                cur.Append(line).Append('\n');
            }
            close();
            if (c.Title == null) c.Title = c.Id;
            return c;
        }
    }
}
