using System;
using System.IO;
using EssentiaLX.Core.Models;
using EssentiaLX.Core.Storage;
using Xunit;

namespace EssentiaLX.Core.Tests
{
    public sealed class RepositoryTests
    {
        [Fact]
        public void TemplateAndWorkspaceRepositories_RoundTripJson()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "EssentiaLX_Test_" + Guid.NewGuid().ToString("N"));
            try
            {
                var paths = new AppDataPaths(tempDir);
                var tplRepo = new TemplateRepository(paths);
                var tpl = new ScriptingTemplate { Id = "tpl-1", Name = "Empleados 2026" };
                tplRepo.Save(tpl);

                var loadedTpl = tplRepo.GetById("tpl-1");
                Assert.NotNull(loadedTpl);
                Assert.Equal("Empleados 2026", loadedTpl.Name);

                var wsRepo = new WorkspaceRepository(paths);
                var store = wsRepo.Load("LOCAL\\SQLEXPRESS");
                store.Workspaces.Add(new WorkspaceDefinition { Name = "Cierre" });
                wsRepo.Save(store);

                var loadedStore = wsRepo.Load("LOCAL\\SQLEXPRESS");
                Assert.Single(loadedStore.Workspaces);
                Assert.Equal("Cierre", loadedStore.Workspaces[0].Name);
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }
    }
}
