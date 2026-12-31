using System;
using SolidEdgeMcp.Tools;
using Xunit;

namespace SolidEdgeMcp.Tests
{
    /// <summary>Relação axial como medida no SE 226.00.11.04: Orientation 1 iguala os vetores dos eixos, 2 os deixa opostos.</summary>
    public class FakeAxial
    {
        public double Z1 = -1, Z2 = -1; public bool Stuck; private int _orientation;
        public int Orientation
        {
            get { return _orientation; }
            set { _orientation = value; if (!Stuck) Z1 = value == 1 ? Z2 : -Z2; }
        }
        public void GetGeometry1(out int type, out double px, out double py, out double pz, out double vx, out double vy, out double vz)
        { type = 2; px = py = pz = vx = vy = 0; vz = Z1; }
        public void GetGeometry2(out int type, out double px, out double py, out double pz, out double vx, out double vy, out double vz)
        { type = 2; px = py = pz = vx = vy = 0; vz = Z2; }
    }

    /// <summary>O argumento NormalsAligned do AddAxial não tem efeito: o flipAxial do se_relate depende do Orientation.</summary>
    public class AxialFlipTests
    {
        [Theory]
        [InlineData(-1, -1, 2)] [InlineData(1, 1, 2)] [InlineData(1, -1, 1)] [InlineData(-1, 1, 1)]
        public void Inverte_a_partir_do_sentido_em_que_a_peca_ficou(double z1, double z2, int expected)
        {
            var rel = new FakeAxial { Z1 = z1, Z2 = z2 };
            Assert.Equal(expected, AssemblyTools.FlipAxial(rel));
            Assert.Equal(expected, rel.Orientation);
            Assert.Equal(-z1, rel.Z1);
        }

        [Fact]
        public void Acusa_quando_o_eixo_nao_inverte()
        {
            var ex = Assert.ThrowsAny<Exception>(() => AssemblyTools.FlipAxial(new FakeAxial { Stuck = true }));
            Assert.Contains("não inverteu", ex.Message);
        }

        [Fact]
        public void Nao_grava_nada_com_eixos_que_nao_sao_paralelos()
        {
            var rel = new FakeAxial { Z1 = 0 };
            var ex = Assert.ThrowsAny<Exception>(() => AssemblyTools.FlipAxial(rel));
            Assert.Contains("paralelos", ex.Message);
            Assert.Equal(0, rel.Orientation);
        }
    }
}
