using System;
using System.IO;
using System.Linq;
using SolidEdgeMcp.Com;
using SolidEdgeMcp.Tools;
using Xunit;

namespace SolidEdgeMcp.Tests
{
    /// <summary>
    /// se_api_search e o arquivo da API. Sem Solid Edge: as bibliotecas são duas que todo Windows tem, uma .tlb e uma embutida
    /// numa .dll, que é como parte das do Solid Edge vem.
    /// </summary>
    public class ApiLibraryTests : IDisposable
    {
        private static readonly string Sys = Environment.GetFolderPath(Environment.SpecialFolder.System);
        private static readonly string Tlb = Path.Combine(Sys, "stdole2.tlb"), Dll = Path.Combine(Sys, "scrrun.dll");
        private readonly string _dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "se-api-" + Guid.NewGuid().ToString("N"))).FullName;
        private string File1 { get { return Path.Combine(_dir, "api.txt"); } }
        public void Dispose() { Directory.Delete(_dir, true); }

        private string Written(params string[] lines)
        {
            File.WriteAllLines(File1, new[] { ApiLibrary.Complete }.Concat(lines));
            return File1;
        }

        [Fact]
        public void Le_tlb_solto_e_embutido_e_diz_o_que_nao_leu()
        {
            var junk = Path.Combine(_dir, "vazio.tlb"); File.WriteAllText(junk, "nada");
            var failed = ApiLibrary.Build(File1, new[] { Dll, junk, Tlb, Dll });
            Assert.Equal(new[] { "vazio.tlb" }, failed);
            Assert.True(ApiLibrary.IsComplete(File1));
            var libs = File.ReadLines(File1).Select(l => TypeInfoReader.LibHeader.Match(l)).Where(m => m.Success).Select(m => m.Groups[1].Value).ToArray();
            Assert.Equal(new[] { "Scripting", "stdole" }, libs); // a repetida entra uma vez, na ordem pedida
            Assert.Empty(Directory.GetFiles(_dir, "*.tmp"));
        }

        [Fact]
        public void Acha_Tipo_ponto_Membro_com_descricao_e_biblioteca()
        {
            ApiLibrary.Build(File1, new[] { Dll });
            bool byHelp;
            var h = ApiLibrary.Search(File1, @"^IFileSystem\.CreateFolder", out byHelp).Single();
            Assert.False(byHelp);
            Assert.Equal("IFileSystem.CreateFolder", h.Member);
            Assert.EndsWith("(method)", h.Text);
            Assert.False(string.IsNullOrEmpty(h.Help));
            Assert.Contains("[Scripting]", h.ToString());
        }

        [Fact]
        public void Nada_legivel_e_erro_e_nao_apaga_o_que_havia()
        {
            Written("antes");
            Assert.Throws<SeToolException>(() => ApiLibrary.Build(File1, new[] { Path.Combine(_dir, "nao-existe.tlb") }));
            Assert.Contains("antes", File.ReadAllText(File1));
            Assert.Empty(Directory.GetFiles(_dir, "*.tmp"));
        }

        [Fact]
        public void Arquivo_das_versoes_antigas_nao_vale_como_completo()
        {
            File.WriteAllText(File1, "##### LIB SolidEdgePart {8a7efa42-f000-11d1-bdfc-080036b4d502} — dump 2026-12-21 21:59\r\n");
            Assert.False(ApiLibrary.IsComplete(File1)); Assert.False(ApiLibrary.IsCurrentFormat(File1));
            Assert.False(ApiLibrary.IsComplete(Path.Combine(_dir, "nao-existe.txt")));
        }

        [Fact]
        public void Sem_Solid_Edge_vale_o_completo_mais_novo_da_versao_instalada()
        {
            Func<string, string, int, string> make = (v, first, day) =>
            { var p = Path.Combine(_dir, "SE_API_dump_" + v + ".txt"); File.WriteAllText(p, first + "\r\n"); File.SetLastWriteTimeUtc(p, new DateTime(2026, 12, day)); return p; };
            Assert.Null(ApiLibrary.Newest(Path.Combine(_dir, "nao-existe"), 226)); Assert.Null(ApiLibrary.Newest(_dir, 226));
            make("226.00.01.04", ApiLibrary.Complete, 1); var good = make("226.00.11.04", ApiLibrary.Complete, 2);
            make("226.00.12.00", ApiLibrary.Partial, 3); var other = make("227.00.00.10", ApiLibrary.Complete, 4);
            Assert.Equal(good, ApiLibrary.Newest(_dir, 226)); Assert.Equal(other, ApiLibrary.Newest(_dir, 0)); Assert.Null(ApiLibrary.Newest(_dir, 22));
        }

        [Fact]
        public void Erro_descrito_nao_volta_no_lugar_do_proximo_erro_COM()
        {
            var old = new SeToolException("ANTIGA");
            Assert.Equal("ANTIGA", ComErrors.Describe(old)); ComErrors.HResult(old);
            var next = Record.Exception(() => System.Runtime.InteropServices.Marshal.ThrowExceptionForHR(unchecked((int)0x800401E3)));
            Assert.IsNotType<SeToolException>(next); Assert.StartsWith("MK_E_UNAVAILABLE", ComErrors.Describe(next));
        }

        [Fact]
        public void Sem_a_pasta_do_SE_o_objeto_vivo_troca_o_arquivo_antigo_por_um_parcial()
        {
            File.WriteAllText(File1, "##### LIB SolidEdgePart {8a7efa42-f000-11d1-bdfc-080036b4d502} — dump 2026-12-21 21:59\r\n  X.method Y() -> void\r\n");
            var live = Activator.CreateInstance(Type.GetTypeFromProgID("Scripting.Dictionary"));
            Assert.Contains("Scripting", TypeInfoReader.HarvestTypeLibs(new[] { live }, File1));
            Assert.True(ApiLibrary.IsCurrentFormat(File1)); Assert.False(ApiLibrary.IsComplete(File1));
            bool byHelp;
            Assert.NotEmpty(ApiLibrary.Search(File1, @"^IDictionary\.Exists\(", out byHelp));
            Assert.Empty(ApiLibrary.Search(File1, "method Y", out byHelp));
        }

        [Fact]
        public void Mesma_linha_em_duas_bibliotecas_e_um_resultado_e_valor_diferente_aparece_separado()
        {
            Written("##### LIB A {00000000-0000-0000-0000-000000000001} — x", "  E.igUm = 25", "  E.igDois = 2",
                    "##### LIB B {00000000-0000-0000-0000-000000000002} — x", "  E.igUm = 5", "  E.igDois = 2");
            bool byHelp;
            Assert.Equal(new[] { "E.igUm = 25  [A]", "E.igUm = 5  [B]" }, ApiLibrary.Search(File1, "igUm", out byHelp).Select(h => h.ToString()));
            Assert.Equal("E.igDois = 2  [A, B]", ApiLibrary.Search(File1, "igDois", out byHelp).Single().ToString());
        }

        [Fact]
        public void Descricao_so_entra_quando_nenhuma_assinatura_serve()
        {
            Written("##### LIB A {00000000-0000-0000-0000-000000000001} — x", "  T.Um() -> void (method)\tCreates a chamfer.", "  T.Chanfro() -> void (method)\tUm.");
            bool byHelp;
            Assert.Equal("T.Um", ApiLibrary.Search(File1, "chamfer", out byHelp).Single().Member); Assert.True(byHelp);
            Assert.Equal("T.Um", ApiLibrary.Search(File1, @"\.Um\b", out byHelp).Single().Member); Assert.False(byHelp);
        }

        [Fact]
        public void Resposta_diz_o_total_o_corte_e_o_vazio()
        {
            Written(new[] { "##### LIB A {00000000-0000-0000-0000-000000000001} — x" }.Concat(Enumerable.Range(1, 5).Select(i => "  T.M" + i + "() -> void (method)")).ToArray());
            var r = ExploreTools.SearchResult(File1, @"^T\.", 2, null);
            Assert.Equal(5, r["total"]); Assert.Contains("2 de 5", (string)r["limit"]);
            Assert.Contains("não existe aqui", (string)ExploreTools.SearchResult(File1, "xyzzy", 2, null)["tip"]);
            File.WriteAllText(File1, ApiLibrary.Partial + "\r\n");
            Assert.Contains("incompleto", (string)ExploreTools.SearchResult(File1, "xyzzy", 2, null)["tip"]);
            Assert.Contains("'pattern'", Assert.Throws<SeToolException>(() => ExploreTools.SearchResult(File1, "(", 2, null)).Message);
        }

        [Theory]
        [InlineData("HoleData.BottomAngle", "degrees")] [InlineData("Occurrence.GetTransform", "radians")] [InlineData("FeatureStatusConstants.igFeatureOK", "1216476310")]
        public void Notas_da_skill_acompanham_o_membro(string member, string expected)
        {
            var notes = SkillGuide.Embedded.Notes(new[] { member });
            Assert.InRange(notes.Count, 1, 2);
            Assert.All(notes, n => { Assert.StartsWith(member + ": ", n); Assert.Contains("se_guia assunto='solid-edge-", n); });
            Assert.Contains(notes, n => n.IndexOf(expected, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        [Fact]
        public void Linha_de_tabela_nao_empresta_o_tipo_de_outra_linha()
        { Assert.DoesNotContain(SkillGuide.Embedded.Notes(new[] { "FaceOffsets.AddEx" }), n => n.Contains("HoleDataCollection.Add")); }

        [Fact]
        public void Membro_que_a_skill_nao_cita_nao_ganha_nota()
        { Assert.Empty(SkillGuide.Embedded.Notes(new[] { "TipoQueNaoHa.Name", "TipoQueNaoHa.Add" })); }
    }
}
