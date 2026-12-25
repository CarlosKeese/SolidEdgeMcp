using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using SolidEdgeMcp.Chat.ViewModels;

namespace SolidEdgeMcp.Chat.SolidEdge
{
    /// <summary>
    /// Uma conversa por documento salvo, em %LOCALAPPDATA%\SolidEdgeMcp\chat. O que a IA lembra fica com o motor;
    /// aqui vão o número da conversa e o que a janela mostra.
    /// </summary>
    internal sealed class ConversationStore(string dir)
    {
        public sealed record Saved(string? Session, List<ChatItem> Items);

        private string FileOf(string document)
        {
            using var sha = SHA256.Create();
            return Path.Combine(dir, "conversas", BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(document.ToUpperInvariant()))).Replace("-", "").Substring(0, 24) + ".json");
        }

        /// <summary>Documento nunca salvo não tem caminho: "Peça1" de hoje não é a de amanhã.</summary>
        public static bool Persistent(string document) { try { return Path.IsPathRooted(document); } catch (ArgumentException) { return false; } }

        public bool Has(string document) => Persistent(document) && File.Exists(FileOf(document));

        public Saved Load(string document)
        {
            var items = new List<ChatItem>(); string? session = null;
            try
            {
                if (Persistent(document) && File.Exists(FileOf(document)) && Json.Parse(File.ReadAllText(FileOf(document))) is Dictionary<string, object> d)
                {
                    session = Json.Str(d, "session");
                    foreach (var i in (Json.Arr(d, "items") ?? []).OfType<Dictionary<string, object>>())
                        switch (Json.Str(i, "k"))
                        {
                            case "user": items.Add(new UserItem(Json.Str(i, "t", ""))); break;
                            case "ai": items.Add(new AiItem { Text = Json.Str(i, "t", "") }); break;
                            case "notice": items.Add(new NoticeItem(Json.Str(i, "t", ""))); break;
                            case "tool":
                                items.Add(new ToolItem("", Json.Str(i, "n", ""), Json.Str(i, "t", ""), Json.Str(i, "i", ""))
                                { Output = Json.Str(i, "o", ""), State = Enum.TryParse<ToolState>(Json.Str(i, "s"), out var s) && s is not (ToolState.Asking or ToolState.Running) ? s : ToolState.Stopped });
                                break;
                        }
                }
            }
            catch (Exception ex) { Log.Warn("chat: conversa ilegível, começo outra: " + ex.Message); return new Saved(null, []); }
            return new Saved(session, items);
        }

        public void Save(string document, string? session, IEnumerable<ChatItem> items)
        {
            if (!Persistent(document)) return;
            try
            {
                var file = FileOf(document); Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                var list = items.Select(i => i switch
                {
                    UserItem u => Row("user", u.Text), AiItem a => Row("ai", a.Text), NoticeItem n => Row("notice", n.Text),
                    ToolItem t => new Dictionary<string, object> { ["k"] = "tool", ["n"] = t.Name, ["t"] = t.Title, ["i"] = t.Input, ["o"] = t.Output, ["s"] = t.State.ToString() },
                    _ => Row("notice", "")
                }).ToArray();
                var tmp = file + ".novo";
                File.WriteAllText(tmp, Json.Serialize(new Dictionary<string, object?> { ["documento"] = document, ["session"] = session, ["items"] = list }), new UTF8Encoding(false));
                if (File.Exists(file)) File.Replace(tmp, file, null); else File.Move(tmp, file);
            }
            catch (Exception ex) { Log.Warn("chat: não gravei a conversa: " + ex.Message); }
        }

        private static Dictionary<string, object> Row(string kind, string text) => new() { ["k"] = kind, ["t"] = text };

        private string PrivacyFile => Path.Combine(dir, "aviso-lido.txt");
        public bool PrivacyAccepted
        {
            get => File.Exists(PrivacyFile);
            set { try { Directory.CreateDirectory(dir); if (value) File.WriteAllText(PrivacyFile, DateTime.Now.ToString("s")); } catch (Exception ex) { Log.Warn("chat: " + ex.Message); } }
        }
    }
}
