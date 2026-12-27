using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using SolidEdgeMcp.Tools;
using Xunit;

namespace SolidEdgeMcp.Tests
{
    /// <summary>As partes da captura que não dependem do Solid Edge. As medidas usadas aqui são as de docs/PLANO_CAPTURA.md.</summary>
    public class ScreenshotTests : IDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "semcp-cap-" + Guid.NewGuid().ToString("N"));
        public ScreenshotTests() { Directory.CreateDirectory(_dir); }
        public void Dispose() { Directory.Delete(_dir, true); }

        [Theory]
        [InlineData(2.0, 2560, 1280)] [InlineData(0.5, 1280, 2560)] [InlineData(1.0, 2560, 2560)]
        public void O_lado_maior_e_sempre_o_pedido(double aspect, int w, int h)
        {
            Assert.Equal(new Size(w, h), Framing.Fill(aspect, 2560));
        }

        [Theory]
        [InlineData(601, 372, 2531, 1150)] [InlineData(139, 30, 2531, 1150)] [InlineData(100, 400, 1184, 894)]
        public void O_modelo_enquadrado_cabe_e_encosta_na_margem(double w, double h, double winW, double winH)
        {
            var window = new[] { winW, winH };
            var image = Framing.Fill(Math.Max(0.5, Math.Min(2, w / h)), 2560);
            double zoom = Framing.Scale(image, window, w, h) / Framing.Probe, shown = Math.Min(image.Width / winW, image.Height / winH);
            double fw = w * zoom * shown / image.Width, fh = h * zoom * shown / image.Height;
            Assert.Equal(0.92, Math.Max(fw, fh), 3);
            Assert.True(fw <= 0.93 && fh <= 0.93);
        }

        [Fact]
        public void A_folha_inteira_e_achada_na_janela()
        {
            // A2, zoom e origem lidos do Solid Edge; na imagem a moldura foi de 524 a 2009 em 2532, e de 50 a 1085 em 1135.
            var r = Framing.Part(new double[] { 0, 0, 594, 420 }, 68.34606, -193.0977, 429.4987, new[] { 2532.0, 1134.67 });
            Assert.InRange(r.Left * 2532, 480, 524); Assert.InRange(r.Right * 2532, 2009, 2050);
            Assert.InRange(r.Top * 1135, 0, 50); Assert.InRange(r.Bottom * 1135, 1085, 1135);
        }

        [Fact]
        public void Area_fora_da_janela_devolve_a_janela_inteira()
        {
            Assert.Equal(new RectangleF(0, 0, 1, 1), Framing.Part(new double[] { 5000, 5000, 5100, 5100 }, 100, 0, 400, new[] { 1000.0, 800.0 }));
        }

        [Fact]
        public void Nome_do_arquivo_nao_leva_caractere_proibido()
        {
            var n = ScreenshotTool.FileName(new DateTime(2026, 12, 27, 9, 5, 3, 7), "a:b/c.par");
            Assert.Equal("20261227_090503_007_a_b_c.par.jpg", n);
            Assert.True(ScreenshotTool.FileName(DateTime.Now, new string('x', 300)).Length < 100);
        }

        [Fact]
        public void Limpeza_tira_so_as_capturas_mais_antigas()
        {
            for (int i = 0; i < 6; i++) File.WriteAllText(Path.Combine(_dir, ScreenshotTool.FileName(new DateTime(2026, 1, 1 + i), "p.par")), "x");
            File.WriteAllText(Path.Combine(_dir, "foto do usuario.jpg"), "x");
            ScreenshotTool.Prune(_dir, 4);
            var left = Directory.GetFiles(_dir).Select(Path.GetFileName).OrderBy(x => x, StringComparer.Ordinal).ToArray();
            Assert.Equal(5, left.Length);
            Assert.StartsWith("20260103", left[0]);
            Assert.Contains("foto do usuario.jpg", left);
        }

        [Theory]
        [InlineData(2560, 1280, 1024, 512)] [InlineData(400, 200, 400, 200)]
        public void Reduz_mas_nunca_amplia_e_nao_mexe_na_original(int w, int h, int sentW, int sentH)
        {
            var file = Path.Combine(_dir, "o.jpg");
            using (var b = new Bitmap(w, h)) { using (var g = Graphics.FromImage(b)) g.Clear(Color.White); b.Save(file, ImageFormat.Jpeg); }
            var before = File.ReadAllBytes(file);
            Size original, sent;
            var jpg = ScreenshotTool.Reduce(file, 1024, out original, out sent);
            Assert.Equal(new Size(w, h), original); Assert.Equal(new Size(sentW, sentH), sent);
            using (var i = Image.FromStream(new MemoryStream(jpg))) { Assert.Equal(sent, i.Size); Assert.Equal(ImageFormat.Jpeg, i.RawFormat); }
            using (var i = new Bitmap(new MemoryStream(jpg))) Assert.True(i.GetPixel(0, 0).R > 250); // sem borda escura
            Assert.Equal(before, File.ReadAllBytes(file));
        }
    }
}
