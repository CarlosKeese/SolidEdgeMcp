using System;
using System.Diagnostics;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Text;
using System.Threading;

namespace SolidEdgeMcp
{
    /// <summary>
    /// Fila única por Solid Edge. Cada programa de IA abre o seu SolidEdgeMcp.exe, e a fila do Dispatcher só vale dentro
    /// dele; aqui um mutex nomeado pelo PID do Solid Edge faz os processos se revezarem, uma ferramenta por vez.
    /// O mutex é do Windows: se o dono morre no meio, a vez passa adiante.
    /// </summary>
    internal sealed class SeQueue : IDisposable
    {
        /// <summary>Espera máxima pela vez; depois disso a ferramenta responde que está ocupado, sem ter tocado no SE.</summary>
        public static TimeSpan MaxWait = TimeSpan.FromSeconds(120);
        /// <summary>Nome do programa de IA ligado a este servidor, para o outro saber por quem espera.</summary>
        public static string Client = "outro programa de IA";
        private const int NoteSize = 512;

        private readonly Mutex _mutex;
        private readonly MemoryMappedFile _note;

        private SeQueue(Mutex mutex, MemoryMappedFile note) { _mutex = mutex; _note = note; }

        private static string NameOf(int sePid) { return @"Local\SolidEdgeMcp.Fila." + sePid; }

        /// <summary>Espera a vez. Tem de ser liberada (Dispose) na mesma thread.</summary>
        /// <param name="waiting">Avisado enquanto espera, com quem está usando.</param>
        /// <param name="giveUp">Pedido cancelado ou cliente fechado: desiste.</param>
        /// <exception cref="Com.SeToolException">A vez não chegou; nada foi executado.</exception>
        public static SeQueue Enter(int sePid, string tool, Action<string> waiting, Func<bool> giveUp)
        {
            var mutex = new Mutex(false, NameOf(sePid));
            MemoryMappedFile note = null;
            bool mine = false;
            try
            {
                note = MemoryMappedFile.CreateOrOpen(NameOf(sePid) + ".quem", NoteSize);
                var clock = Stopwatch.StartNew();
                string told = null;
                while (!(mine = Take(mutex, 250)))
                {
                    if (giveUp != null && giveUp()) throw new Com.SeToolException("Pedido cancelado antes de chegar ao Solid Edge.");
                    if (clock.Elapsed >= MaxWait)
                        throw new Com.SeToolException("O Solid Edge está ocupado com " + (Read(note, true) ?? "outro programa de IA") + ". Esperei " + (int)clock.Elapsed.TotalSeconds
                            + " s e nada foi executado por este pedido. Tente de novo quando a outra operação terminar.");
                    var who = Read(note, false) ?? "outro programa de IA"; // sem a idade: o progresso repete o último aviso
                    if (waiting != null && who != told) waiting("esperando a vez: o Solid Edge está com " + who);
                    told = who;
                }
                if (told != null && waiting != null) waiting("chegou a vez; executando no Solid Edge");
                // Cancelado no instante em que a vez chegou.
                if (told != null && giveUp != null && giveUp()) throw new Com.SeToolException("Pedido cancelado antes de chegar ao Solid Edge.");
                Write(note, tool);
                var q = new SeQueue(mutex, note);
                mine = false; mutex = null; note = null; // agora são do Dispose
                return q;
            }
            finally
            {
                if (mine) mutex.ReleaseMutex();
                if (note != null) note.Dispose();
                if (mutex != null) mutex.Dispose();
            }
        }

        /// <summary>Quem está usando este Solid Edge agora, ou null. Não espera.</summary>
        public static string Holder(int sePid)
        {
            try
            {
                using (var mutex = new Mutex(false, NameOf(sePid)))
                {
                    if (Take(mutex, 0)) { mutex.ReleaseMutex(); return null; }
                    using (var note = MemoryMappedFile.OpenExisting(NameOf(sePid) + ".quem", MemoryMappedFileRights.Read)) return Read(note, true) ?? "outro programa de IA";
                }
            }
            catch (Exception ex) { Log.Warn("fila: " + ex.Message); return null; }
        }

        private static bool Take(Mutex m, int ms)
        {
            try { return m.WaitOne(ms); }
            catch (AbandonedMutexException) { Log.Warn("fila: o dono anterior encerrou sem liberar a vez"); return true; }
        }

        private static void Write(MemoryMappedFile note, string tool)
        {
            var bytes = Encoding.UTF8.GetBytes(DateTime.UtcNow.Ticks + "|" + Client + "|" + tool);
            var page = new byte[NoteSize];
            Array.Copy(bytes, page, Math.Min(bytes.Length, NoteSize - 1));
            using (var v = note.CreateViewAccessor()) v.WriteArray(0, page, 0, NoteSize);
        }

        private static string Read(MemoryMappedFile note, bool age)
        {
            var page = new byte[NoteSize];
            using (var v = note.CreateViewAccessor(0, NoteSize, MemoryMappedFileAccess.Read)) v.ReadArray(0, page, 0, NoteSize);
            var p = Encoding.UTF8.GetString(page).TrimEnd('\0').Split('|');
            long ticks;
            if (p.Length != 3 || !long.TryParse(p[0], out ticks)) return null;
            return "'" + p[1] + "' (" + p[2] + (age ? ", há " + Math.Max(0, (int)TimeSpan.FromTicks(DateTime.UtcNow.Ticks - ticks).TotalSeconds) + " s" : "") + ")";
        }

        /// <summary>O nome vem do cliente e aparece no chat de OUTRO: fica só o que um nome precisa.</summary>
        public static string CleanName(string name)
        {
            var sb = new StringBuilder();
            foreach (var c in name ?? "") if (sb.Length < 40 && (char.IsLetterOrDigit(c) || c == '-' || c == '_' || c == '.' || c == ' ')) sb.Append(c);
            var s = sb.ToString().Trim();
            return s.Length == 0 ? "outro programa de IA" : s;
        }

        public void Dispose()
        {
            _mutex.ReleaseMutex(); _mutex.Dispose(); _note.Dispose();
        }
    }
}
