using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using EssentiaLX.Core.Storage;
using EssentiaLX.Scripting.Services;
using EssentiaLX.Vsix.Commands;
using EssentiaLX.Vsix.Options;
using EssentiaLX.Vsix.UI;
using EssentiaLX.Workspaces.ObjectExplorer;
using EssentiaLX.Workspaces.Services;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;

namespace EssentiaLX.Vsix
{
    [PackageRegistration(UseManagedResourcesOnly = true, AllowsBackgroundLoading = true)]
    [InstalledProductRegistration("EssentiaLX-SSMS", "Herramientas de gestión y desarrollo para SSMS", "1.0")]
    [ProvideMenuResource("Menus.ctmenu", 1)]
    [ProvideOptionPage(typeof(EssentiaLxOptionsPage), "EssentiaLX-SSMS", "General", 0, 0, true)]
    [ProvideAutoLoad(UIContextGuids80.NoSolution, PackageAutoLoadFlags.BackgroundLoad)]
    [Guid(PackageGuidString)]
    public sealed class EssentiaLxPackage : AsyncPackage
    {
        public const string PackageGuidString = "7E41F901-8C44-4A89-9D2B-3F81E2B41001";
        public static readonly Guid CommandSetGuid = new Guid("7E41F901-8C44-4A89-9D2B-3F81E2B41002");

        public AppDataPaths AppPaths { get; private set; }
        public FileLogger Logger { get; private set; }
        public SettingsRepository SettingsRepository { get; private set; }
        public TemplateRepository TemplateRepository { get; private set; }
        public TrackingSessionRepository TrackingSessionRepository { get; private set; }
        public ChangeTrackingService ChangeTrackingService { get; private set; }
        public WorkspaceManager WorkspaceManager { get; private set; }
        private ObjectExplorerBridge _oeBridge;
        private TrackingCommands _trackingCommands;

        protected override async Task InitializeAsync(CancellationToken cancellationToken, IProgress<ServiceProgressData> progress)
        {
            AppPaths = new AppDataPaths();
            Logger = new FileLogger(AppPaths);
            SettingsRepository = new SettingsRepository(AppPaths);
            TemplateRepository = new TemplateRepository(AppPaths);
            TrackingSessionRepository = new TrackingSessionRepository(AppPaths);
            ChangeTrackingService = new ChangeTrackingService(TrackingSessionRepository, Logger);
            WorkspaceManager = new WorkspaceManager(new WorkspaceRepository(AppPaths));

            await JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);

            await GenerateScriptsCommand.InitializeAsync(this);
            await AddActiveScriptToWorkspaceCommand.InitializeAsync(this);
            _trackingCommands = await TrackingCommands.InitializeAsync(this);

            _oeBridge = new ObjectExplorerBridge(
                WorkspaceManager,
                Logger,
                onRequestAddObjectDialog: (serverKey, wsId) =>
                {
                    string connStr = GetActiveConnectionString(serverKey);
                    var dlg = new AddObjectToWorkspaceDialog(WorkspaceManager, serverKey, wsId, connStr, Logger);
                    dlg.ShowDialog();
                },
                onRequestAddScriptDialog: (serverKey, wsId) =>
                {
                    ThreadHelper.ThrowIfNotOnUIThread();
                    var ofd = new Microsoft.Win32.OpenFileDialog
                    {
                        Filter = "Scripts SQL (*.sql)|*.sql|Todos los archivos (*.*)|*.*",
                        Multiselect = true,
                        Title = "Agregar script(s) a la zona de trabajo"
                    };
                    if (ofd.ShowDialog() == true)
                    {
                        foreach (string file in ofd.FileNames)
                        {
                            try
                            {
                                string defaultName = System.IO.Path.GetFileName(file);
                                var prompt = new PromptTextDialog(
                                    "Guardar Script en Zona de Trabajo",
                                    "Nombre con el que se guardará el script en la zona de trabajo:",
                                    defaultName);

                                if (prompt.ShowDialog() != true) continue;

                                string targetName = AppDataPaths.NormalizeSqlScriptFileName(prompt.InputText);
                                if (WorkspaceManager.ScriptExistsInWorkspace(wsId, targetName))
                                {
                                    var confirm = System.Windows.MessageBox.Show(
                                        $"Ya existe un script llamado '{targetName}' en esta zona de trabajo. ¿Deseas reemplazarlo?",
                                        "EssentiaLX-SSMS",
                                        System.Windows.MessageBoxButton.YesNo,
                                        System.Windows.MessageBoxImage.Question);
                                    if (confirm != System.Windows.MessageBoxResult.Yes) continue;
                                }

                                string content = System.IO.File.Exists(file)
                                    ? System.IO.File.ReadAllText(file)
                                    : string.Empty;

                                var savedItem = WorkspaceManager.SaveScriptToWorkspace(
                                    serverKey,
                                    wsId,
                                    targetName,
                                    content,
                                    overwrite: true);

                                if (System.IO.File.Exists(savedItem.FilePath))
                                {
                                    VsShellUtilities.OpenDocument(this, savedItem.FilePath);
                                }
                            }
                            catch (Exception ex)
                            {
                                Logger.Error($"Error al agregar script '{file}' a la zona de trabajo.", ex);
                                System.Windows.MessageBox.Show(ex.Message, "EssentiaLX-SSMS", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
                            }
                        }
                    }
                },
                onOpenSqlScript: filePath =>
                {
                    ThreadHelper.ThrowIfNotOnUIThread();
                    if (System.IO.File.Exists(filePath))
                    {
                        VsShellUtilities.OpenDocument(this, filePath);
                    }
                },
                onRequestRenameWorkspace: (serverKey, wsId, currentName) =>
                {
                    var prompt = new PromptTextDialog(
                        "Cambiar nombre de Zona de Trabajo",
                        "Nuevo nombre para la zona de trabajo:",
                        currentName);
                    if (prompt.ShowDialog() == true)
                    {
                        WorkspaceManager.RenameWorkspace(serverKey, wsId, prompt.InputText);
                    }
                },
                onRequestRenameScript: (serverKey, wsId, itemId, currentName) =>
                {
                    ThreadHelper.ThrowIfNotOnUIThread();
                    var prompt = new PromptTextDialog(
                        "Cambiar nombre de Script",
                        "Nuevo nombre para el script en la zona de trabajo:",
                        currentName);
                    if (prompt.ShowDialog() == true)
                    {
                        try
                        {
                            var renamed = WorkspaceManager.RenameSqlScript(serverKey, wsId, itemId, prompt.InputText);
                            if (renamed != null && System.IO.File.Exists(renamed.FilePath))
                            {
                                // Si estaba abierto con el nombre anterior o el usuario quiere continuar editando, se mantiene accesible.
                                Logger.Info($"Script renombrado a '{renamed.DisplayName}' en '{renamed.FilePath}'.");
                            }
                        }
                        catch (Exception ex)
                        {
                            Logger.Error("Error al renombrar script en la zona de trabajo.", ex);
                            System.Windows.MessageBox.Show(ex.Message, "EssentiaLX-SSMS", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
                        }
                    }
                },
                onRequestIncludeObjectAsScript: (objInfo, mode) =>
                {
                    _ = JoinableTaskFactory.RunAsync(async () =>
                    {
                        await JoinableTaskFactory.SwitchToMainThreadAsync(DisposalToken);
                        await HandleIncludeObjectAsScriptAsync(objInfo, mode);
                    });
                },
                onRequestAddNativeObjectReference: objInfo =>
                {
                    ThreadHelper.ThrowIfNotOnUIThread();
                    var picker = new WorkspacePickerDialog(WorkspaceManager, objInfo.ServerKey, $"{objInfo.Schema}.{objInfo.Name}");
                    if (picker.ShowDialog() == true && !string.IsNullOrWhiteSpace(picker.SelectedWorkspaceId))
                    {
                        WorkspaceManager.AddDatabaseObject(
                            objInfo.ServerKey,
                            picker.SelectedWorkspaceId,
                            objInfo.Database,
                            objInfo.Schema,
                            objInfo.Name,
                            objInfo.ObjectType,
                            objInfo.Urn);
                    }
                },
                onSearchServerObjects: async (serverKey, searchTerm, ct) =>
                {
                    string connStr = GetActiveConnectionString(serverKey);
                    var metadata = new DatabaseMetadataService();
                    var found = await metadata.SearchObjectsAsync(connStr, searchTerm, databaseFilter: null, maxResults: 200, ct: ct);
                    return (IReadOnlyList<NativeDatabaseObjectInfo>)found.Select(o => new NativeDatabaseObjectInfo
                    {
                        ServerKey = serverKey,
                        Database = o.Database,
                        Schema = o.Schema,
                        Name = o.Name,
                        ObjectType = o.ObjectType,
                        Urn = $"Server[@Name='{serverKey}']/Database[@Name='{o.Database}']/{o.ObjectType}[@Name='{o.Name}' and @Schema='{o.Schema}']"
                    }).ToList();
                },
                onRequestGenerateScripts: (serverKey, databaseName) =>
                {
                    ThreadHelper.ThrowIfNotOnUIThread();
                    string connStr = GetActiveConnectionString(serverKey);
                    var window = new GenerateScriptsWindow(
                        TemplateRepository,
                        SettingsRepository,
                        Logger,
                        connStr,
                        databaseName);
                    window.ShowDialog();
                },
                onRequestGenerateObjectScriptOnly: (objInfo, mode) =>
                {
                    _ = JoinableTaskFactory.RunAsync(async () =>
                    {
                        await JoinableTaskFactory.SwitchToMainThreadAsync(DisposalToken);
                        await HandleGenerateObjectScriptOnlyAsync(objInfo, mode);
                    });
                });

            TryAttachObjectExplorer();
            Logger.Info("EssentiaLX-SSMS inicializado correctamente.");
        }

        private static (ObjectScriptActionKind Kind, string Suffix) MapScriptMode(NativeScriptMode mode)
        {
            switch (mode)
            {
                case NativeScriptMode.Insert: return (ObjectScriptActionKind.Insert, "INSERT");
                case NativeScriptMode.Update: return (ObjectScriptActionKind.Update, "UPDATE");
                case NativeScriptMode.Create: return (ObjectScriptActionKind.Create, "CREATE");
                case NativeScriptMode.AlterOrCreate: return (ObjectScriptActionKind.AlterOrCreate, "ALTER_OR_CREATE");
                case NativeScriptMode.Drop: return (ObjectScriptActionKind.Drop, "DROP");
                case NativeScriptMode.DropAndCreate: return (ObjectScriptActionKind.DropAndCreate, "DROP_AND_CREATE");
                default: return (ObjectScriptActionKind.Create, "CREATE");
            }
        }

        private async Task HandleGenerateObjectScriptOnlyAsync(NativeDatabaseObjectInfo objInfo, NativeScriptMode mode)
        {
            await JoinableTaskFactory.SwitchToMainThreadAsync(DisposalToken);
            try
            {
                var (actionKind, suffix) = MapScriptMode(mode);
                string connStr = GetActiveConnectionString(objInfo.ServerKey);

                var generator = new QuickObjectScriptGenerator();
                string generatedSql = await Task.Run(() =>
                    generator.GenerateAsync(connStr, objInfo.Database, objInfo.Schema, objInfo.Name, objInfo.ObjectType, actionKind, DisposalToken));

                await JoinableTaskFactory.SwitchToMainThreadAsync(DisposalToken);

                string tempDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "EssentiaLX_Scripts");
                System.IO.Directory.CreateDirectory(tempDir);
                string fileName = AppDataPaths.NormalizeSqlScriptFileName($"{objInfo.Schema}.{objInfo.Name}_{suffix}.sql");
                string tempPath = System.IO.Path.Combine(tempDir, fileName);
                System.IO.File.WriteAllText(tempPath, generatedSql, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

                VsShellUtilities.OpenDocument(this, tempPath);
            }
            catch (Exception ex)
            {
                Logger.Error($"Error al generar script {mode} de '{objInfo?.Schema}.{objInfo?.Name}'.", ex);
                System.Windows.MessageBox.Show(ex.Message, "EssentiaLX-SSMS", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
            }
        }

        private async Task HandleIncludeObjectAsScriptAsync(NativeDatabaseObjectInfo objInfo, NativeScriptMode mode)
        {
            await JoinableTaskFactory.SwitchToMainThreadAsync(DisposalToken);
            try
            {
                var (actionKind, suffix) = MapScriptMode(mode);
                string defaultName = $"{objInfo.Schema}.{objInfo.Name}_{suffix}.sql";

                var picker = new WorkspacePickerDialog(WorkspaceManager, objInfo.ServerKey, defaultName);
                if (picker.ShowDialog() != true || string.IsNullOrWhiteSpace(picker.SelectedWorkspaceId))
                {
                    return;
                }

                string targetName = AppDataPaths.NormalizeSqlScriptFileName(picker.SelectedScriptName);
                if (WorkspaceManager.ScriptExistsInWorkspace(picker.SelectedWorkspaceId, targetName))
                {
                    var confirm = System.Windows.MessageBox.Show(
                        $"Ya existe un script llamado '{targetName}' en esta zona de trabajo. ¿Deseas reemplazarlo?",
                        "EssentiaLX-SSMS",
                        System.Windows.MessageBoxButton.YesNo,
                        System.Windows.MessageBoxImage.Question);
                    if (confirm != System.Windows.MessageBoxResult.Yes) return;
                }

                string connStr = GetActiveConnectionString(objInfo.ServerKey);

                var generator = new QuickObjectScriptGenerator();
                string generatedSql = await Task.Run(() =>
                    generator.GenerateAsync(connStr, objInfo.Database, objInfo.Schema, objInfo.Name, objInfo.ObjectType, actionKind, DisposalToken));

                await JoinableTaskFactory.SwitchToMainThreadAsync(DisposalToken);

                var savedItem = WorkspaceManager.SaveScriptToWorkspace(
                    objInfo.ServerKey,
                    picker.SelectedWorkspaceId,
                    targetName,
                    generatedSql,
                    overwrite: true);

                if (System.IO.File.Exists(savedItem.FilePath))
                {
                    VsShellUtilities.OpenDocument(this, savedItem.FilePath);
                }
            }
            catch (Exception ex)
            {
                Logger.Error($"Error al incluir {objInfo?.ObjectType} '{objInfo?.Schema}.{objInfo?.Name}' como {mode}.", ex);
                System.Windows.MessageBox.Show(ex.Message, "EssentiaLX-SSMS", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
            }
        }

        public string GetActiveServerKey()
        {
            return _oeBridge?.GetSelectedOrFirstServerKey() ?? "default";
        }

        public string GetActiveConnectionString(string serverKey = null)
        {
            return _oeBridge?.TryGetServerConnectionString(serverKey)
                ?? "Server=localhost;Database=master;Integrated Security=True;TrustServerCertificate=True;";
        }

        private void TryAttachObjectExplorer()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (TryAttachObjectExplorerOnce()) return;

            // Si Object Explorer aún no terminó de inicializar su TreeView al arranque de SSMS, reintentamos unos segundos en segundo plano.
            _ = JoinableTaskFactory.RunAsync(async () =>
            {
                for (int attempt = 0; attempt < 15 && !_oeBridge.IsAttached && !DisposalToken.IsCancellationRequested; attempt++)
                {
                    await Task.Delay(1500, DisposalToken);
                    await JoinableTaskFactory.SwitchToMainThreadAsync(DisposalToken);
                    if (TryAttachObjectExplorerOnce()) break;
                }
            });
        }

        private bool TryAttachObjectExplorerOnce()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            try
            {
                if (_oeBridge.IsAttached) return true;

                var oeType = Type.GetType(
                    "Microsoft.SqlServer.Management.UI.VSIntegration.ObjectExplorer.IObjectExplorerService, SqlWorkbench.Interfaces",
                    throwOnError: false);
                if (oeType != null)
                {
                    object oeService = GetService(oeType);
                    _oeBridge.AttachToObjectExplorerService(oeService);
                    return _oeBridge.IsAttached;
                }
            }
            catch (Exception ex)
            {
                Logger.Error("No se pudo adjuntar al servicio de Object Explorer.", ex);
            }
            return false;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _trackingCommands?.Dispose();
                _oeBridge?.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
