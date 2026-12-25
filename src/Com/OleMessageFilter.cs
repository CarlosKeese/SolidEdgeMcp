using System;
using System.Runtime.InteropServices;

namespace SolidEdgeMcp.Com
{
    /// <summary>
    /// O Solid Edge é um servidor COM ocupado: sem filtro, chamadas durante recompute/diálogo modal
    /// voltam RPC_E_CALL_REJECTED (0x80010001) ou RPC_E_SERVERCALL_RETRYLATER (0x8001010A).
    /// Este filtro tenta de novo nos DOIS casos, com teto de tempo para um diálogo modal esquecido
    /// no SE não travar o cliente para sempre.
    /// </summary>
    internal sealed class OleMessageFilter : IOleMessageFilter
    {
        private const int SERVERCALL_REJECTED = 1;
        private const int SERVERCALL_RETRYLATER = 2;
        private const int PENDINGMSG_WAITDEFPROCESS = 2;

        /// <summary>Tempo máximo (ms) insistindo numa chamada recusada.</summary>
        public static int TimeoutMs = 60000;

        private static IOleMessageFilter _old;
        private static bool _registered;

        public static void Register()
        {
            try
            {
                IOleMessageFilter old;
                int hr = CoRegisterMessageFilter(new OleMessageFilter(), out old);
                _old = old;
                _registered = hr == 0;
                Log.Info("OLE message filter: " + (_registered ? "registrado" : "falhou hr=0x" + hr.ToString("X8")));
            }
            catch (Exception ex)
            {
                Log.Warn("OLE message filter indisponível (" + ex.GetType().Name + "): chamadas podem voltar RPC_E_CALL_REJECTED.");
            }
        }

        public static void Revoke()
        {
            if (!_registered) return;
            try { IOleMessageFilter dummy; CoRegisterMessageFilter(_old, out dummy); } catch { }
            _registered = false;
        }

        int IOleMessageFilter.HandleInComingCall(int dwCallType, IntPtr hTaskCaller, int dwTickCount, IntPtr lpInterfaceInfo)
        {
            return 0; // SERVERCALL_ISHANDLED
        }

        int IOleMessageFilter.RetryRejectedCall(IntPtr hTaskCallee, int dwTickCount, int dwRejectType)
        {
            if (dwRejectType == SERVERCALL_RETRYLATER || dwRejectType == SERVERCALL_REJECTED)
            {
                if (dwTickCount < TimeoutMs) return 150; // tenta de novo em 150 ms
                Log.Warn("Solid Edge recusando chamadas há " + dwTickCount + " ms (diálogo modal aberto?) — desistindo.");
            }
            return -1; // cancela
        }

        int IOleMessageFilter.MessagePending(IntPtr hTaskCallee, int dwTickCount, int dwPendingType)
        {
            return PENDINGMSG_WAITDEFPROCESS;
        }

        [DllImport("ole32.dll")]
        private static extern int CoRegisterMessageFilter(IOleMessageFilter newFilter, out IOleMessageFilter oldFilter);
    }

    [ComImport, Guid("00000016-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IOleMessageFilter
    {
        [PreserveSig] int HandleInComingCall(int dwCallType, IntPtr hTaskCaller, int dwTickCount, IntPtr lpInterfaceInfo);
        [PreserveSig] int RetryRejectedCall(IntPtr hTaskCallee, int dwTickCount, int dwRejectType);
        [PreserveSig] int MessagePending(IntPtr hTaskCallee, int dwTickCount, int dwPendingType);
    }
}
