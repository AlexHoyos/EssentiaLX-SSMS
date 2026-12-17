using System.Linq;
using EssentiaLX.Core.Analysis;
using EssentiaLX.Core.Models;
using Xunit;

namespace EssentiaLX.Core.Tests
{
    public sealed class TSqlVariableAnalyzerTests
    {
        private readonly TSqlVariableAnalyzer _analyzer = new TSqlVariableAnalyzer();

        [Fact]
        public void Analyze_ProcedureParametersAndLocalVariables_TracksReferencesAndUsage()
        {
            const string sql = @"
CREATE PROCEDURE dbo.sp_GetEmpleados
    @FechaInicio DATE,
    @SoloActivos BIT = 1
AS
BEGIN
    DECLARE @Total INT = 0;
    -- Comentario con @FechaInicio que debe ignorarse
    SELECT @Total = COUNT(1)
    FROM dbo.Empleados
    WHERE FechaAlta > @FechaInicio
      AND Activo = @SoloActivos
      AND Nombre <> '@Total';

    SELECT @Total AS TotalEmpleados, @@ROWCOUNT AS Filas;
END";
            var res = _analyzer.Analyze(sql);

            Assert.False(res.UsedFallbackLexer);
            Assert.Equal(3, res.Declarations.Count);

            var fechaParam = res.Declarations.Single(d => d.Name == "@FechaInicio");
            Assert.Equal(VariableKind.ProcedureParameter, fechaParam.Kind);
            Assert.Single(fechaParam.References);
            Assert.Equal(VariableUsageKind.Read, fechaParam.References[0].UsageKind);

            var totalVar = res.Declarations.Single(d => d.Name == "@Total");
            Assert.Equal(2, totalVar.References.Count);
            Assert.Equal(VariableUsageKind.Write, totalVar.References[0].UsageKind);
            Assert.Equal(VariableUsageKind.Read, totalVar.References[1].UsageKind);
        }

        [Fact]
        public void Analyze_SeparateGoBatches_IsolatesVariableScopes()
        {
            const string sql = @"
DECLARE @Id INT = 1;
SELECT @Id;
GO
DECLARE @Id INT = 2;
SELECT @Id, @Id + 1;";

            var res = _analyzer.Analyze(sql);
            Assert.Equal(2, res.Declarations.Count);
            Assert.Single(res.Declarations[0].References);
            Assert.Equal(2, res.Declarations[1].References.Count);
        }
    }
}
