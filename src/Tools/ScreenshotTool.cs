using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using SolidEdgeMcp.Com;

namespace SolidEdgeMcp.Tools
{
    /// <summary>
    /// se_screenshot (docs/PLANO_CAPTURA.md): a vista do Solid Edge, reduzida para a IA, com a original em disco. Só lê: a câmera ou o zoom do
    /// usuário voltam sempre. Nunca usa Fit, que marca o documento como alterado, nem ativa documento.
    /// </summary>
    internal static class ScreenshotTool
    {
        private const int LongSide = 2560, SheetLongSide = 3840, Keep = 50, Draft = 2; // igDraftDocument
        private static readonly double S3 = 1 / Math.Sqrt(3);

        /// <summary>Direção do olhar e o lado de cima. As opostas seguem a rotação em torno do X da frente.</summary>
        private static readonly Dictionary<string, double[]> Named = new Dictionary<string, double[]>
        {
            { "iso", new[] { -S3, S3, -S3, 0, 0, 1 } },
            { "topo", new double[] { 0, 0, -1, 0, 1, 0 } }, { "fundo", new double[] { 0, 0, 1, 0, -1, 0 } },
            { "frente", new double[] { 0, 1, 0, 0, 0, 1 } }, { "tras", new double[] { 0, -1, 0, 0, 0, 1 } },
            { "direita", new double[] { -1, 0, 0, 0, 0, 1 } }, { "esquerda", new double[] { 1, 0, 0, 0, 0, 1 } }
        };

        public static IEnumerable<ToolDef> Defs()
        {
            yield return new ToolDef
            {
                Name = "se_screenshot",
                Title = "Captura da tela do Solid Edge",
                Description = "Devolve uma IMAGEM da vista do Solid Edge em peça, chapa, montagem ou desenho, com o que está selecionado ou oculto, sem mudar a vista do usuário nem o documento. Funciona sem o AutoEDM. "
                    + "Use para conferir o resultado de uma alteração ou entender um modelo; medida se lê pelas outras ferramentas, não pela imagem. Em desenho, para ler texto pequeno aproxime com area_mm. "
                    + "A resposta traz o caminho da imagem original, em tamanho maior, no disco do usuário.",
                InputSchema = Schema.Object("view", Schema.Enum("Peça e montagem: atual (padrão, como o usuário deixou) ou uma vista padrão, enquadrando o modelo", new[] { "atual" }.Concat(Named.Keys).ToArray()),
                                            "fit", Schema.Bool("Enquadrar o modelo sem mudar a direção; em desenho, a folha ativa inteira (padrão false)"),
                                            "area_mm", Schema.Arr("Só desenho: pedaço da folha ativa, [x1, y1, x2, y2] em mm a partir do canto inferior esquerdo"),
                                            "document", Schema.Str("Nome de outro documento aberto em janela; não é ativado. Padrão: a janela ativa"),
                                            "max_px", Schema.Int("Lado maior da imagem devolvida, de 320 a 1568 (padrão 1024). Maior gasta mais tokens")),
                Handler = Run
            };
        }

        private static object Run(Dictionary<string, object> a)
        {
            var name = Json.Str(a, "view", "atual");
            if (name != "atual" && !Named.ContainsKey(name)) throw new SeToolException("view deve ser atual, " + string.Join(", ", Named.Keys) + ".");
            var fit = Json.Bool(a, "fit", false);
            int max = Json.Int(a, "max_px", 1024);
            if (max < 320 || max > 1568) throw new SeToolException("max_px deve estar entre 320 e 1568.");
            var area = Area(Json.Arr(a, "area_mm"));

            object doc, window = Window(Json.Str(a, "document"), out doc);
            var view = Se.TryGet(window, "View");
            if (view == null && Se.ToInt(Se.TryGet(doc, "Type"), -1) != Draft) throw new SeToolException("A janela não tem vista 3D nem é de um desenho.");
            if (view != null && area != null) throw new SeToolException("area_mm só vale em desenho. Em peça e montagem use view ou fit.");
            if (view == null && name != "atual") throw new SeToolException("view só vale em peça e montagem. Em desenho use fit ou area_mm.");

            var folder = Path.Combine(Config.DataDir, "capturas");
            Directory.CreateDirectory(folder);
            var title = Se.SafeStr(Se.TryGet(doc, "Name")) ?? "documento";
            var file = Path.Combine(folder, FileName(DateTime.Now, title));
            var inner = PixelsOf(window);

            if (view != null) Model(view, inner, name, fit, file); else Sheet(window, inner, fit, area, file);
            Prune(folder, Keep);

            Size original, sent;
            var jpg = Reduce(file, max, out original, out sent);
            var data = new Dictionary<string, object>
            {
                { "documento", title },
                { "vista", view != null ? (name != "atual" ? name + ", enquadrada" : fit ? "atual, enquadrada" : "atual, como o usuário deixou") : area != null ? "pedaço da folha ativa" : fit ? "folha ativa inteira" : "folha ativa, como o usuário deixou" },
                { "imagem_px", sent.Width + " x " + sent.Height },
                { "original", file }, { "original_px", original.Width + " x " + original.Height }
            };
            return new ToolResult { Data = data, ImageBase64 = Convert.ToBase64String(jpg), ImageMime = "image/jpeg" };
        }

        private static double[] Area(object[] v)
        {
            if (v == null || v.Length == 0) return null;
            double[] r = null;
            try { r = v.Select(x => Convert.ToDouble(x, CultureInfo.InvariantCulture)).ToArray(); } catch { }
            if (r == null || r.Length != 4 || !(r[2] - r[0] >= 1) || !(r[3] - r[1] >= 1)) throw new SeToolException("area_mm deve ser [x1, y1, x2, y2] em mm, com x2 > x1 e y2 > y1.");
            return r;
        }

        /// <summary>Sem nome, a janela ativa: com uma peça em edição na montagem, é a da montagem que o usuário vê.</summary>
        private static object Window(string name, out object doc)
        {
            doc = Se.ActiveDocument();
            if (string.IsNullOrWhiteSpace(name))
            {
                var active = Se.Get(Se.App(), "ActiveWindow");
                if (active == null) throw new SeToolException("Não há janela ativa no Solid Edge.");
                return active;
            }
            name = name.Trim();
            doc = Se.Items(Se.Get(Se.App(), "Documents")).FirstOrDefault(d => name.Equals(Se.SafeStr(Se.TryGet(d, "Name")), StringComparison.OrdinalIgnoreCase)
                                                                          || name.Equals(Se.SafeStr(Se.TryGet(d, "FullName")), StringComparison.OrdinalIgnoreCase));
            if (doc == null) throw new SeToolException("O documento '" + name + "' não está aberto. Veja os nomes em se_status.");
            var window = Se.Items(Se.TryGet(doc, "Windows"), 1).FirstOrDefault();
            if (window == null) throw new SeToolException("O documento '" + name + "' está carregado, mas sem janela própria.");
            return window;
        }

        /// <summary>UsableWidth e UsableHeight vêm em pontos (medido). Em tela ampliada os pixels reais são mais, e o modelo só sai menor na imagem, nunca cortado.</summary>
        private static double[] PixelsOf(object window)
        {
            double w = Se.ToInt(Se.TryGet(window, "UsableWidth"), 0) / 0.75, h = Se.ToInt(Se.TryGet(window, "UsableHeight"), 0) / 0.75;
            return w >= 50 && h >= 50 ? new[] { w, h } : new[] { 1280.0, 800.0 };
        }

        // ------------------------------------------------------------------ peça e montagem

        private static void Model(object view, double[] inner, string name, bool fit, string file)
        {
            if (name == "atual" && !fit) { Save(view, file, Framing.Fill(inner[0] / inner[1], LongSide), 6); return; }

            var before = Out(view, "GetCamera", 11);
            var r = Out(view, "GetModelRange", 6).Select(Number).ToArray();
            var c = before.Take(9).Select(Number).ToArray();
            double[] look = name == "atual" ? new[] { c[3] - c[0], c[4] - c[1], c[5] - c[2], c[6], c[7], c[8] } : Named[name];
            double length = Math.Sqrt(look[0] * look[0] + look[1] * look[1] + look[2] * look[2]);
            var mid = Enumerable.Range(0, 3).Select(i => (r[i] + r[i + 3]) / 2).ToArray();
            double away = 2 * Math.Sqrt(Enumerable.Range(0, 3).Sum(i => (r[i + 3] - r[i]) * (r[i + 3] - r[i])));
            if (!(away > 1e-6 && away < 1e5) || !(length > 0)) throw new SeToolException("Não há modelo para enquadrar. Use view=atual, sem fit.");
            Func<double, object[]> camera = scale => Enumerable.Range(0, 3).Select(i => mid[i] - look[i] / length * away).Concat(mid).Concat(look.Skip(3)).Cast<object>().Concat(new object[] { false, scale }).ToArray();

            try
            {
                Se.Call(view, "SetCamera", camera(Framing.Probe));
                var px = new List<double[]>();
                for (int i = 0; i < 8; i++)
                {
                    var p = new object[] { r[(i & 1) * 3], r[(i >> 1 & 1) * 3 + 1], r[(i >> 2 & 1) * 3 + 2], 0, 0 };
                    Se.Invoke(view, "TransformModelToDC", BindingFlags.InvokeMethod, p, new[] { false, false, false, true, true });
                    px.Add(new[] { Number(p[3]), Number(p[4]) });
                }
                double w = Math.Max(1, px.Max(p => p[0]) - px.Min(p => p[0])), h = Math.Max(1, px.Max(p => p[1]) - px.Min(p => p[1]));
                var size = Framing.Fill(Math.Max(0.5, Math.Min(2, w / h)), LongSide);
                Se.Call(view, "SetCamera", camera(Framing.Scale(size, inner, w, h)));
                Save(view, file, size, 6);
            }
            finally { Se.Call(view, "SetCamera", before); }
        }

        // ------------------------------------------------------------------ desenho

        private static void Sheet(object window, double[] inner, bool fit, double[] area, string file)
        {
            var size = Framing.Fill(inner[0] / inner[1], fit || area != null ? SheetLongSide : LongSide);
            if (!fit && area == null) { Save(window, file, size, 5); return; }

            if (area == null)
            {
                var setup = Se.Get(Se.Get(window, "ActiveSheet"), "SheetSetup");
                area = new[] { 0, 0, Number(Se.Get(setup, "SheetWidth")) * Se.M, Number(Se.Get(setup, "SheetHeight")) * Se.M };
            }
            var zoom = Se.Get(window, "Zoom");
            var origin = Out(window, "GetOrigin", 2);
            RectangleF part;
            try
            {
                Se.Call(window, "ZoomAreaEx", area.Select(v => (object)(v / Se.M)).ToArray());
                var at = Out(window, "GetOrigin", 2);
                part = Framing.Part(area, Number(Se.Get(window, "Zoom")), Number(at[0]) * Se.M, Number(at[1]) * Se.M, inner);
                Save(window, file, size, 5);
            }
            finally { Se.Set(window, "Zoom", zoom); Se.Call(window, "SetOrigin", origin); }
            Crop(file, part);
        }

        // ------------------------------------------------------------------ COM

        private static object[] Out(object o, string method, int count)
        {
            // GetCamera: o décimo é o único booleano (perspectiva).
            var args = Enumerable.Range(0, count).Select(i => method == "GetCamera" && i == 9 ? (object)false : 0.0).ToArray();
            Se.Invoke(o, method, BindingFlags.InvokeMethod, args, Enumerable.Repeat(true, count).ToArray());
            return args;
        }

        private static double Number(object v) { return Convert.ToDouble(v, CultureInfo.InvariantCulture); }

        /// <param name="quality">Posição do ImageQuality: o da vista tem um parâmetro a mais que o da folha.</param>
        private static void Save(object target, string file, Size size, int quality)
        {
            var args = Enumerable.Repeat((object)Type.Missing, quality + 1).ToArray();
            args[0] = file; args[1] = size.Width; args[2] = size.Height; args[quality] = 3; // seImageQualityHigh
            Se.Call(target, "SaveAsImage", args);
            // O Solid Edge aceita a chamada e às vezes não grava, sem erro.
            if (!File.Exists(file) || new FileInfo(file).Length == 0) throw new SeToolException("O Solid Edge aceitou a captura, mas não gravou a imagem em " + file + ".");
        }

        // ------------------------------------------------------------------ arquivos

        internal static string FileName(DateTime now, string document)
        {
            var clean = new string(document.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c).ToArray());
            return now.ToString("yyyyMMdd_HHmmss_fff", CultureInfo.InvariantCulture) + "_" + (clean.Length > 60 ? clean.Substring(0, 60) : clean) + ".jpg";
        }

        /// <summary>Só os arquivos com o nome que esta ferramenta dá; a data na frente faz a ordem.</summary>
        internal static void Prune(string folder, int keep)
        {
            foreach (var f in Directory.GetFiles(folder, "????????_??????_???_*.jpg").OrderByDescending(f => Path.GetFileName(f), StringComparer.Ordinal).Skip(keep))
                try { File.Delete(f); } catch (Exception ex) { Log.Warn("captura antiga não apagada: " + ex.Message); }
        }

        internal static byte[] Reduce(string file, int max, out Size original, out Size sent)
        {
            using (var image = Image.FromStream(new MemoryStream(File.ReadAllBytes(file))))
            {
                original = image.Size;
                double k = Math.Min(1, (double)max / Math.Max(image.Width, image.Height));
                sent = new Size(Math.Max(1, (int)Math.Round(image.Width * k)), Math.Max(1, (int)Math.Round(image.Height * k)));
                return Draw(image, new RectangleF(0, 0, image.Width, image.Height), sent, 80);
            }
        }

        private static void Crop(string file, RectangleF part)
        {
            byte[] jpg;
            using (var image = Image.FromStream(new MemoryStream(File.ReadAllBytes(file))))
            {
                var r = new RectangleF(part.X * image.Width, part.Y * image.Height, part.Width * image.Width, part.Height * image.Height);
                jpg = Draw(image, r, new Size(Math.Max(1, (int)r.Width), Math.Max(1, (int)r.Height)), 92);
            }
            File.WriteAllBytes(file, jpg);
        }

        private static byte[] Draw(Image image, RectangleF from, Size size, long quality)
        {
            using (var to = new Bitmap(size.Width, size.Height, PixelFormat.Format24bppRgb))
            using (var g = Graphics.FromImage(to))
            using (var edge = new ImageAttributes())
            using (var options = new EncoderParameters(1))
            using (var output = new MemoryStream())
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                edge.SetWrapMode(WrapMode.TileFlipXY); // sem isto a borda sai escurecida
                g.DrawImage(image, new Rectangle(0, 0, size.Width, size.Height), from.X, from.Y, from.Width, from.Height, GraphicsUnit.Pixel, edge);
                options.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, quality);
                to.Save(output, ImageCodecInfo.GetImageEncoders().First(c => c.MimeType == "image/jpeg"), options);
                return output.ToArray();
            }
        }
    }

    /// <summary>
    /// As contas do enquadramento, sem COM. A imagem mostra a janela centrada, na escala do lado que aperta: min(largura/janela, altura/janela) (medido).
    /// </summary>
    internal static class Framing
    {
        /// <summary>Escala da câmera em que se mede o tamanho do modelo na janela.</summary>
        internal const double Probe = 1000;
        private const double Margin = 0.92;

        internal static Size Fill(double aspect, int longSide)
        {
            return aspect >= 1 ? new Size(longSide, Math.Max(1, (int)Math.Round(longSide / aspect))) : new Size(Math.Max(1, (int)Math.Round(longSide * aspect)), longSide);
        }

        /// <param name="w">Largura do modelo na janela, em pixels, na escala Probe.</param>
        /// <param name="h">Altura, idem.</param>
        internal static double Scale(Size image, double[] window, double w, double h)
        {
            double shown = Math.Min(image.Width / window[0], image.Height / window[1]);
            return Probe * Margin * Math.Min(image.Width / (shown * w), image.Height / (shown * h));
        }

        /// <summary>
        /// Onde a área (mm) ficou na janela, em fração dela. A origem é o canto superior esquerdo da janela, em mm da folha; 100% de zoom são 96 pixels
        /// por polegada. O dpi da tela entra dos dois lados e se cancela.
        /// </summary>
        internal static RectangleF Part(double[] area, double zoom, double left, double top, double[] window)
        {
            double k = zoom / 100 * 96 / 25.4;
            double x1 = Clamp((area[0] - left) * k / window[0]), x2 = Clamp((area[2] - left) * k / window[0]);
            double y1 = Clamp((top - area[3]) * k / window[1]), y2 = Clamp((top - area[1]) * k / window[1]);
            return x2 - x1 < 0.01 || y2 - y1 < 0.01 ? new RectangleF(0, 0, 1, 1) : new RectangleF((float)x1, (float)y1, (float)(x2 - x1), (float)(y2 - y1));
        }

        private static double Clamp(double v) { return Math.Max(0, Math.Min(1, v)); }
    }
}
