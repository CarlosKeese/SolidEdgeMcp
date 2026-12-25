using System;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace SolidEdgeMcp.Guide
{
    /// <summary>
    /// Registro de cada Solid Edge no Windows (ROT) com um nome que leva o PID, compilado nos dois lados (servidor e add-in).
    /// O Solid Edge registra a Application sempre com o mesmo nome, e os documentos com o deles: com uma "Peça1" em cada um, o
    /// Windows entrega sempre a do primeiro (medido no SE 2026 em 2026-12-25). O add-in roda dentro de cada um e desfaz o empate.
    /// Só informa onde o Solid Edge está: não libera nada, a trava continua sendo a do pipe de estado.
    /// </summary>
    internal static class InstanceRot
    {
        public static string NameFor(int pid) { return "SolidEdgeMcp.SolidEdge." + pid; }

        /// <summary>
        /// Chamar e desfazer (Dispose) na mesma thread, a do Solid Edge. O registro é fraco (0): não segura o Solid Edge aberto,
        /// e o Windows o apaga se o processo morrer.
        /// </summary>
        public static IDisposable Register(int pid, object app)
        {
            var rot = Table();
            return new Entry(rot, rot.Register(0, app, MonikerFor(pid)));
        }

        /// <summary>null = não registrado (guia não carregada ou de versão anterior). Quem chama confere o PID do que recebeu.</summary>
        public static object Get(int pid)
        {
            object o;
            return Table().GetObject(MonikerFor(pid), out o) == 0 ? o : null;
        }

        private sealed class Entry : IDisposable
        {
            private IRunningObjectTable _rot;
            private readonly int _cookie;
            public Entry(IRunningObjectTable rot, int cookie) { _rot = rot; _cookie = cookie; }
            public void Dispose() { var r = _rot; _rot = null; if (r != null) r.Revoke(_cookie); }
        }

        private static IRunningObjectTable Table()
        {
            IRunningObjectTable rot;
            Marshal.ThrowExceptionForHR(GetRunningObjectTable(0, out rot));
            return rot;
        }

        private static IMoniker MonikerFor(int pid)
        {
            IMoniker m;
            Marshal.ThrowExceptionForHR(CreateItemMoniker("!", NameFor(pid), out m));
            return m;
        }

        [DllImport("ole32.dll")] private static extern int GetRunningObjectTable(int reserved, out IRunningObjectTable rot);
        [DllImport("ole32.dll", CharSet = CharSet.Unicode)] private static extern int CreateItemMoniker(string delimiter, string item, out IMoniker moniker);
    }
}
