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

        [Fact]
        public void SettingsAndTemplateRepositories_PersistScriptingOptionsAndFilters()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "EssentiaLX_Test_" + Guid.NewGuid().ToString("N"));
            try
            {
                var paths = new AppDataPaths(tempDir);
                var settingsRepo = new SettingsRepository(paths);
                var settings = new EssentiaLxSettings
                {
                    LastDatabaseName = "ERP_Nomina",
                    LastTemplateId = "tpl-filtros",
                    LastScriptingOptions = new ScriptingOptions
                    {
                        ScriptDrop = true,
                        ScriptCreate = true,
                        IncludeIfNotExists = true,
                        IncludeUseDatabase = false,
                        ScriptDataMode = ScriptDataMode.DeleteAndInsert,
                        DeleteStyle = DeleteGenerationStyle.RowByRowPrimaryKey,
                        IncludeIdentityInsert = true,
                        ScriptIndexes = false,
                        ScriptForeignKeys = true,
                        ScriptTriggers = true,
                        RowsPerBatch = 500
                    }
                };
                settingsRepo.Save(settings);

                var loadedSettings = settingsRepo.Load();
                Assert.Equal("ERP_Nomina", loadedSettings.LastDatabaseName);
                Assert.Equal("tpl-filtros", loadedSettings.LastTemplateId);
                Assert.True(loadedSettings.LastScriptingOptions.ScriptDrop);
                Assert.Equal(ScriptDataMode.DeleteAndInsert, loadedSettings.LastScriptingOptions.ScriptDataMode);
                Assert.Equal(DeleteGenerationStyle.RowByRowPrimaryKey, loadedSettings.LastScriptingOptions.DeleteStyle);
                Assert.Equal(500, loadedSettings.LastScriptingOptions.RowsPerBatch);
                Assert.True(loadedSettings.LastScriptingOptions.ScriptTriggers);

                var tplRepo = new TemplateRepository(paths);
                var tpl = new ScriptingTemplate
                {
                    Id = "tpl-filtros",
                    Name = "Empleados Filtrados",
                    TargetDatabaseHint = "ERP_Nomina",
                    ScriptingOptions = loadedSettings.LastScriptingOptions
                };
                tpl.Objects.Add(new ScriptObjectSelection
                {
                    Schema = "dbo",
                    Name = "Empleados",
                    ObjectType = "Table",
                    DataFilter = new DataFilterConfig
                    {
                        Enabled = true,
                        Mode = FilterMode.Builder,
                        Conditions =
                        {
                            new FilterCondition
                            {
                                Column = "FechaAlta",
                                ColumnSqlType = "date",
                                Operator = ">",
                                Value = "2026-12-01",
                                LogicalConnector = "AND"
                            }
                        }
                    }
                });
                tplRepo.Save(tpl);

                var loadedTpl = tplRepo.GetById("tpl-filtros");
                Assert.NotNull(loadedTpl);
                Assert.Single(loadedTpl.Objects);
                Assert.True(loadedTpl.Objects[0].DataFilter.Enabled);
                Assert.Equal(FilterMode.Builder, loadedTpl.Objects[0].DataFilter.Mode);
                Assert.Single(loadedTpl.Objects[0].DataFilter.Conditions);
                Assert.Equal("FechaAlta", loadedTpl.Objects[0].DataFilter.Conditions[0].Column);
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        [Fact]
        public void AppDataPaths_WorkspaceScripts_NormalizesAndPersistsPath()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "EssentiaLX_Test_" + Guid.NewGuid().ToString("N"));
            try
            {
                var paths = new AppDataPaths(tempDir);
                string scriptPath = paths.GetWorkspaceScriptFilePath("ws-1234", "ConsultaMensual");

                Assert.EndsWith(".sql", scriptPath, StringComparison.OrdinalIgnoreCase);
                Assert.Contains(Path.Combine("workspaces", "scripts", "ws-1234"), scriptPath);
                Assert.True(Directory.Exists(Path.GetDirectoryName(scriptPath)));

                File.WriteAllText(scriptPath, "SELECT 1;");
                Assert.Equal("SELECT 1;", File.ReadAllText(scriptPath));
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        [Fact]
        public void QuickObjectScriptGenerator_TransformsCreateToCreateOrAlter()
        {
            string proc = "SET ANSI_NULLS ON\r\nGO\r\nCREATE PROCEDURE [dbo].[sp_Demo] AS SELECT 1;";
            string transformed = EssentiaLX.Scripting.Services.QuickObjectScriptGenerator.TransformCreateToCreateOrAlter(proc);

            Assert.Contains("CREATE OR ALTER PROCEDURE [dbo].[sp_Demo]", transformed);
            // Idempotente si ya tiene CREATE OR ALTER
            Assert.Equal(transformed, EssentiaLX.Scripting.Services.QuickObjectScriptGenerator.TransformCreateToCreateOrAlter(transformed));
        }
    }
}
