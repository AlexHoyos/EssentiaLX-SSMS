using EssentiaLX.Core.Filtering;
using EssentiaLX.Core.Models;
using Xunit;

namespace EssentiaLX.Core.Tests
{
    public sealed class WhereClauseBuilderTests
    {
        [Fact]
        public void Build_VisualConditions_GeneratesExpectedWhereClause()
        {
            var filter = new DataFilterConfig
            {
                Enabled = true,
                Mode = FilterMode.Builder,
                Conditions =
                {
                    new FilterCondition { Column = "FechaAlta", ColumnSqlType = "date", Operator = ">", Value = "2026-12-01" },
                    new FilterCondition { Column = "Activo", ColumnSqlType = "bit", Operator = "=", Value = "1", LogicalConnector = "AND" }
                }
            };

            string where = WhereClauseBuilder.Build(filter);
            Assert.Equal("[FechaAlta] > '2026-12-01' AND [Activo] = 1", where);
        }

        [Fact]
        public void Build_RawSqlMode_ReturnsTrimmedClause()
        {
            var filter = new DataFilterConfig
            {
                Enabled = true,
                Mode = FilterMode.RawSql,
                RawWhereClause = "  FechaAlta > '2026-12-01'  "
            };

            Assert.Equal("FechaAlta > '2026-12-01'", WhereClauseBuilder.Build(filter));
        }
    }
}
