using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using SolidEdgeMcp.Com;
using Xunit;

namespace SolidEdgeMcp.Tests
{
    [ComVisible(true)]
    public class ComThing { public int N { get { return 1; } } }

    /// <summary>Listas do se_call, conferidas pelo VARIANT que o Solid Edge receberia.</summary>
    public class ArgBuilderTests : IDisposable
    {
        private const int VtDispatchArray = 0x2009, VtVariantArray = 0x200C;
        private readonly string _a = "@" + Handles.Register(new ComThing()), _b = "@" + Handles.Register(new ComThing());

        public void Dispose() { Handles.Clear(); }

        private static object One(string json, out bool byRef)
        {
            bool[] refs;
            var args = ArgBuilder.Build(new[] { Json.Parse(json) }, out refs, new List<string>());
            byRef = refs[0];
            return args[0];
        }
        private static object One(string json) { bool r; return One(json, out r); }
        private static string Refused(string json) { return Assert.Throws<SeToolException>(() => One(json)).Message; }

        private static int VarType(object v)
        {
            var p = Marshal.AllocCoTaskMem(24);
            try { Marshal.GetNativeVariantForObject(v, p); int vt = (ushort)Marshal.ReadInt16(p); VariantClear(p); return vt; }
            finally { Marshal.FreeCoTaskMem(p); }
        }
        [DllImport("oleaut32.dll")] private static extern int VariantClear(IntPtr p);

        [Fact]
        public void Dispatch_leva_objetos_e_nulos_numa_lista_de_IDispatch()
        {
            var v = (DispatchWrapper[])One("{\"$dispatch\":[\"" + _a + "\",null,{\"$nullDispatch\":true},{\"$handle\":\"" + _b.Substring(1) + "\"}]}");
            Assert.Equal(4, v.Length);
            Assert.Same(Handles.Resolve(_a), v[0].WrappedObject); Assert.Null(v[1].WrappedObject); Assert.Null(v[2].WrappedObject); Assert.Same(Handles.Resolve(_b), v[3].WrappedObject);
            Assert.Equal(VtDispatchArray, VarType(v));
            Assert.Equal(VtDispatchArray, VarType(One("{\"$dispatch\":[null,null]}")));
        }

        [Fact]
        public void List_mistura_numeros_vetores_e_objetos_numa_lista_de_VARIANT()
        {
            var v = (object[])One("{\"$list\":[0,{\"$doubleArray\":[0.01,0]},\"" + _a + "\",{\"$double\":1}]}");
            Assert.Equal(0, v[0]); Assert.Equal(new[] { 0.01, 0.0 }, (double[])v[1]); Assert.Same(Handles.Resolve(_a), v[2]); Assert.IsType<double>(v[3]);
            Assert.Equal(VtVariantArray, VarType(v));
        }

        [Fact]
        public void Ref_passa_a_lista_inteira_por_referencia()
        {
            bool byRef;
            Assert.IsType<DispatchWrapper[]>(One("{\"$ref\":{\"$dispatch\":[\"" + _a + "\"]}}", out byRef)); Assert.True(byRef);
            One("{\"$list\":[1]}", out byRef); Assert.False(byRef);
        }

        [Fact]
        public void Saida_de_objeto_e_de_textos_chega_no_tipo_que_o_Solid_Edge_exige()
        {
            bool byRef;
            Assert.Equal(9, VarType(One("{\"$out\":\"dispatch\"}", out byRef))); Assert.True(byRef);                 // VT_DISPATCH, e não VT_EMPTY
            Assert.Equal(0x2008, VarType(One("{\"$out\":\"string[]\"}", out byRef))); Assert.True(byRef);              // VT_ARRAY | VT_BSTR
            Assert.Equal(3, ((string[])One("{\"$out\":\"string[]\",\"size\":3}")).Length);
            Assert.Null(One("{\"$out\":\"object\"}"));
            Assert.Contains("dispatch (objeto COM)", Refused("{\"$out\":\"idispatch\"}"));
        }

        [Fact]
        public void Engano_na_lista_e_recusado_antes_de_chegar_ao_Solid_Edge()
        {
            Assert.Contains("item 1: $dispatch só aceita handles", Refused("{\"$dispatch\":[\"" + _a + "\",0]}"));
            Assert.Contains("Handle 'h999999' não existe", Refused("{\"$dispatch\":[\"@h999999\"]}"));
            Assert.Contains("não existe", Refused("{\"$dispatch\":[\"texto\"]}"));
            Assert.Contains("item 0: $out e $ref não valem dentro de $list", Refused("{\"$list\":[{\"$out\":\"int\"}]}"));
            Assert.Contains("formato não suportado", Refused("[0,1]"));
        }
    }
}
