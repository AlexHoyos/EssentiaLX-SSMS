using System;
using EssentiaLX.Core.Scripting;
using Xunit;

namespace EssentiaLX.Core.Tests
{
    public sealed class SqlLiteralFormatterTests
    {
        [Fact]
        public void FormatValue_HandlesCommonSqlServerTypes()
        {
            Assert.Equal("NULL", SqlLiteralFormatter.FormatValue(DBNull.Value, "int"));
            Assert.Equal("N'O''Connor'", SqlLiteralFormatter.FormatValue("O'Connor", "nvarchar"));
            Assert.Equal("CAST(N'2026-12-05' AS DATE)", SqlLiteralFormatter.FormatValue(new DateTime(2026, 12, 5), "date"));
            Assert.Equal("1", SqlLiteralFormatter.FormatValue(true, "bit"));
            Assert.Equal("123.45", SqlLiteralFormatter.FormatValue(123.45m, "decimal"));
            Assert.Equal("0x0A1F", SqlLiteralFormatter.FormatValue(new byte[] { 0x0A, 0x1F }, "varbinary"));
        }
    }
}
