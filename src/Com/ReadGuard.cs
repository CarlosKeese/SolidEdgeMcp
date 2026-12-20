using System;
using System.Collections.Generic;
using System.Linq;
using SolidEdgeMcp.AutoEdm;

namespace SolidEdgeMcp.Com
{
    /// <summary>
    /// Impede que uma LEITURA execute um método que altera: se_get com "doc.Save()" no caminho invocava o
    /// método, porque Se.Member aceita propriedade e método. Passa sem perguntar à trava só o que é de leitura
    /// pelo nome (Get*, Item...) ou propriedade segundo o typelib; o resto exige a escrita liberada.
    /// </summary>
    internal static class ReadGuard
    {
        private static readonly string[] ReadPrefixes = { "Get", "Is", "Has", "Convert", "Find", "Item" };
        private static readonly Dictionary<string, List<MemberSig>> Cache = new Dictionary<string, List<MemberSig>>();

        /// <summary>"Is" vale para IsValid, não para Isolate.</summary>
        public static bool ReadsByName(string member)
        {
            return ReadPrefixes.Any(p => member.StartsWith(p, StringComparison.OrdinalIgnoreCase)
                && (member.Length == p.Length || !char.IsLower(member[p.Length])));
        }

        /// <summary>Propriedade de leitura, e nenhum método com o mesmo nome. Membro desconhecido = não.</summary>
        public static bool IsPlainProperty(IEnumerable<MemberSig> members, string member)
        {
            var same = members.Where(m => string.Equals(m.Name, member, StringComparison.OrdinalIgnoreCase)).ToList();
            return same.Any(m => m.Kind == "get") && same.All(m => m.Kind != "method");
        }

        public static void Check(object target, string member)
        {
            if (ReadsByName(member) || IsPlainProperty(MembersOf(target), member)) return;
            WriteGate.Demand("'" + member + "' não é uma propriedade de leitura conhecida; chamá-lo");
        }

        private static List<MemberSig> MembersOf(object target)
        {
            var type = TypeInfoReader.TypeName(target);
            if (type == null) return TypeInfoReader.Members(target);
            var key = TypeInfoReader.LibName(target) + "." + type;
            List<MemberSig> r;
            if (!Cache.TryGetValue(key, out r)) Cache[key] = r = TypeInfoReader.Members(target);
            return r;
        }
    }
}
