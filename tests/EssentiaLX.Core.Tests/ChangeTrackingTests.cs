using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using EssentiaLX.Core.Analysis;
using EssentiaLX.Core.Models;
using EssentiaLX.Core.Storage;
using EssentiaLX.Scripting.Services;
using Xunit;

namespace EssentiaLX.Core.Tests
{
    public sealed class ChangeTrackingTests
    {
        [Fact]
        public void Analyzer_DetectsProceduresFunctionsTypesAndTableDml_IgnoringTempTablesAndInternalProcBody()
        {
            const string sql = @"
USE [ERP_Nomina];
GO
CREATE OR ALTER PROCEDURE dbo.sp_CalcularBono
AS
BEGIN
    -- Este INSERT interno a la definición del SP NO debe registrarse como ejecución DML directa
    INSERT INTO dbo.BitacoraInterna (Mensaje) VALUES ('Test');
END
GO
ALTER FUNCTION ventas.fn_TotalAnual (@Anio INT)
RETURNS DECIMAL(18,2)
AS
BEGIN
    RETURN 100.00;
END
GO
CREATE TYPE dbo.TipoClaveEmpleado FROM VARCHAR(20) NOT NULL;
GO
INSERT INTO #TablaTemporal (Id) VALUES (1);
INSERT INTO dbo.Empleados (Nombre, Activo) VALUES (N'Ana', 1);
UPDATE e SET e.Activo = 0 FROM dbo.Empleados e WHERE e.Nombre = N'Luis';
WITH CteBajas AS (SELECT * FROM dbo.Empleados WHERE Activo = 0)
DELETE FROM CteBajas;
";

            var analyzer = new TSqlChangeTrackingAnalyzer();
            var changes = analyzer.Analyze(sql, "master");

            // 1 SP + 1 Function + 1 DataType + 3 DML en dbo.Empleados = 6 cambios detectados
            Assert.Equal(6, changes.Count);

            Assert.Contains(changes, c => c.ObjectType == TrackedObjectType.StoredProcedure && c.Schema == "dbo" && c.Name == "sp_CalcularBono" && c.Database == "ERP_Nomina");
            Assert.Contains(changes, c => c.ObjectType == TrackedObjectType.Function && c.Schema == "ventas" && c.Name == "fn_TotalAnual" && c.Database == "ERP_Nomina");
            Assert.Contains(changes, c => c.ObjectType == TrackedObjectType.DataType && c.Schema == "dbo" && c.Name == "TipoClaveEmpleado");

            var empChanges = changes.Where(c => c.ObjectType == TrackedObjectType.Table && c.Name == "Empleados").ToList();
            Assert.Equal(3, empChanges.Count);
            Assert.Contains(empChanges, c => c.Operation == TrackedChangeOperation.Insert);
            Assert.Contains(empChanges, c => c.Operation == TrackedChangeOperation.Update);
            Assert.Contains(empChanges, c => c.Operation == TrackedChangeOperation.Delete);

            Assert.DoesNotContain(changes, c => c.Name.Contains("TablaTemporal"));
            Assert.DoesNotContain(changes, c => c.Name == "BitacoraInterna");
        }

        [Fact]
        public async Task ChangeTrackingService_DeduplicatesObjects_RecordsTableQueries_AndPersistsSessionFiles()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "EssentiaLX_TrackTest_" + Guid.NewGuid().ToString("N"));
            try
            {
                var paths = new AppDataPaths(tempDir);
                var repo = new TrackingSessionRepository(paths);
                var service = new ChangeTrackingService(repo);

                Assert.False(service.IsTrackingActive);
                service.StartSession("LOCAL\\SQLEXPRESS");
                Assert.True(service.IsTrackingActive);

                // Ejecutar múltiples cambios sobre la misma tabla y el mismo SP -> no debe duplicar objetos en la lista general
                service.RecordBeforeExecution("INSERT INTO dbo.Pedidos (Folio) VALUES ('A-1');", null, "DB_Ventas");
                service.RecordBeforeExecution("UPDATE dbo.Pedidos SET Folio = 'A-2' WHERE Folio = 'A-1';", null, "DB_Ventas");
                service.RecordBeforeExecution("DELETE FROM dbo.Pedidos WHERE Folio = 'A-2';", null, "DB_Ventas");

                service.RecordBeforeExecution("ALTER PROCEDURE dbo.sp_CerrarPedido AS SELECT 1;", null, "DB_Ventas");
                service.RecordBeforeExecution("ALTER PROCEDURE dbo.sp_CerrarPedido AS SELECT 2;", null, "DB_Ventas");

                Assert.Equal(2, service.ActiveAffectedObjectCount);

                var pending = await service.StopAndCaptureAfterStateAsync(fallbackConnectionString: null);
                Assert.False(service.IsTrackingActive);
                Assert.NotNull(pending);
                Assert.Equal(2, pending.AffectedObjects.Count);

                var tableEntry = pending.AffectedObjects.Single(o => o.ObjectType == TrackedObjectType.Table);
                Assert.Equal("Pedidos", tableEntry.Name);
                Assert.Equal(3, tableEntry.ExecutedQueries.Count);

                var spEntry = pending.AffectedObjects.Single(o => o.ObjectType == TrackedObjectType.StoredProcedure);
                Assert.Equal("sp_CerrarPedido", spEntry.Name);
                Assert.True(spEntry.OriginalCaptured);

                string savedFolder = service.PersistPendingSession(pending, "Release Diciembre");
                Assert.True(Directory.Exists(savedFolder));
                Assert.True(File.Exists(Path.Combine(savedFolder, "session.json")));

                var loadedSessions = repo.GetAllSessions();
                Assert.Single(loadedSessions);
                Assert.Equal("Release Diciembre", loadedSessions[0].Name);
                Assert.Equal(2, loadedSessions[0].AffectedObjects.Count);

                string tableQueriesText = repo.ReadTableQueriesFile(loadedSessions[0], loadedSessions[0].AffectedObjects.Single(o => o.ObjectType == TrackedObjectType.Table));
                Assert.Contains("INSERT INTO dbo.Pedidos", tableQueriesText);
                Assert.Contains("UPDATE dbo.Pedidos", tableQueriesText);
                Assert.Contains("DELETE FROM dbo.Pedidos", tableQueriesText);
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        [Fact]
        public void TextDiffBuilder_ComputesAddedRemovedAndUnchangedLines()
        {
            const string before = "CREATE PROC dbo.sp_Test\r\nAS\r\nBEGIN\r\n    SELECT 1;\r\nEND";
            const string after = "CREATE PROC dbo.sp_Test\r\nAS\r\nBEGIN\r\n    SELECT 2;\r\n    SELECT 3;\r\nEND";

            var diff = TextDiffBuilder.BuildLineDiff(before, after);

            Assert.Contains(diff, l => l.Kind == DiffLineKind.Removed && l.Text.Contains("SELECT 1;"));
            Assert.Contains(diff, l => l.Kind == DiffLineKind.Added && l.Text.Contains("SELECT 2;"));
            Assert.Contains(diff, l => l.Kind == DiffLineKind.Added && l.Text.Contains("SELECT 3;"));
            Assert.Contains(diff, l => l.Kind == DiffLineKind.Unchanged && l.Text == "BEGIN");
        }

        [Fact]
        public async Task AnalyzerAndService_TrackTableDdlAndIndexes_DeduplicatingProperly()
        {
            const string sql = @"
USE [DB_Inventario];
GO
CREATE TABLE dbo.Almacenes (AlmacenId INT PRIMARY KEY, Nombre NVARCHAR(100));
ALTER TABLE dbo.Almacenes ADD Activo BIT NOT NULL DEFAULT(1);
INSERT INTO dbo.Almacenes (AlmacenId, Nombre) VALUES (1, N'Central');
CREATE NONCLUSTERED INDEX IX_Almacenes_Nombre ON dbo.Almacenes (Nombre) INCLUDE (Activo);
ALTER INDEX IX_Almacenes_Nombre ON dbo.Almacenes REBUILD;
DROP INDEX IX_Almacenes_Nombre ON dbo.Almacenes;
DROP TABLE IF EXISTS dbo.AlmacenesObsoletos;
CREATE TABLE #TempIgnorada (Id INT);
";

            string tempDir = Path.Combine(Path.GetTempPath(), "EssentiaLX_TrackDdlIdx_" + Guid.NewGuid().ToString("N"));
            try
            {
                var paths = new AppDataPaths(tempDir);
                var repo = new TrackingSessionRepository(paths);
                var service = new ChangeTrackingService(repo);

                service.StartSession("LOCAL\\SQLEXPRESS");
                service.RecordBeforeExecution(sql, null, "master");

                // Objetos únicos esperados:
                // 1) Tabla dbo.Almacenes (CREATE, ALTER, INSERT)
                // 2) Tabla dbo.AlmacenesObsoletos (DROP)
                // 3) Índice dbo.Almacenes.IX_Almacenes_Nombre (CREATE, ALTER, DROP)
                Assert.Equal(3, service.ActiveAffectedObjectCount);

                var pending = await service.StopAndCaptureAfterStateAsync(null);
                Assert.NotNull(pending);
                Assert.Equal(3, pending.AffectedObjects.Count);

                var almacenes = pending.AffectedObjects.Single(o => o.ObjectType == TrackedObjectType.Table && o.Name == "Almacenes");
                Assert.True(almacenes.HasDdlChanges);
                Assert.True(almacenes.OriginalCaptured);
                Assert.Equal(3, almacenes.ExecutedQueries.Count);
                Assert.Contains(TrackedChangeOperation.Create, almacenes.Operations);
                Assert.Contains(TrackedChangeOperation.Alter, almacenes.Operations);
                Assert.Contains(TrackedChangeOperation.Insert, almacenes.Operations);

                var idx = pending.AffectedObjects.Single(o => o.ObjectType == TrackedObjectType.Index);
                Assert.Equal("IX_Almacenes_Nombre", idx.Name);
                Assert.Equal("Almacenes", idx.ParentObjectName);
                Assert.Contains("dbo.Almacenes.IX_Almacenes_Nombre", idx.DisplayName);
                Assert.Contains(TrackedChangeOperation.Create, idx.Operations);
                Assert.Contains(TrackedChangeOperation.Alter, idx.Operations);
                Assert.Contains(TrackedChangeOperation.Drop, idx.Operations);

                string savedFolder = service.PersistPendingSession(pending, "DDL Tablas e Indices");
                Assert.True(Directory.Exists(Path.Combine(savedFolder, "before")));
                Assert.True(Directory.Exists(Path.Combine(savedFolder, "after")));
                Assert.True(Directory.Exists(Path.Combine(savedFolder, "queries")));
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }
    }
}
