using EssentiaLX.Scripting.Models;
using EssentiaLX.Scripting.Services;
using Xunit;

namespace EssentiaLX.Core.Tests
{
    public sealed class DependencySorterTests
    {
        [Fact]
        public void SortParentsFirst_OrdersReferencedTablesBeforeDependents()
        {
            var tables = new[] { "[dbo].[DetallePedido]", "[dbo].[Pedido]", "[dbo].[Cliente]" };
            var edges = new[]
            {
                new ForeignKeyEdge { ParentTable = "[dbo].[Cliente]", ChildTable = "[dbo].[Pedido]" },
                new ForeignKeyEdge { ParentTable = "[dbo].[Pedido]", ChildTable = "[dbo].[DetallePedido]" }
            };

            var ordered = DependencySorter.SortParentsFirst(tables, edges);
            Assert.Equal(new[] { "[dbo].[Cliente]", "[dbo].[Pedido]", "[dbo].[DetallePedido]" }, ordered);
        }
    }
}
