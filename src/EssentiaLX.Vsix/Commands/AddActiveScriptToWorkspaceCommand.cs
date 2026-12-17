using System;
using System.ComponentModel.Design;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using EnvDTE;
using EssentiaLX.Core.Storage;
using EssentiaLX.Vsix.UI;
using Microsoft.VisualStudio.Shell;

namespace EssentiaLX.Vsix.Commands
{
    internal sealed class AddActiveScriptToWorkspaceCommand
    {
        public const int EditorCommandId = 0x0101;
        public const int TabCommandId = 0x0102;
        private readonly EssentiaLxPackage _package;

        private AddActiveScriptToWorkspaceCommand(EssentiaLxPackage package, OleMenuCommandService commandService)
        {
            _package = package;
            commandService.AddCommand(new MenuCommand(Execute, new CommandID(EssentiaLxPackage.CommandSetGuid, EditorCommandId)));
            commandService.AddCommand(new MenuCommand(Execute, new CommandID(EssentiaLxPackage.CommandSetGuid, TabCommandId)));
        }

        public static async Task InitializeAsync(EssentiaLxPackage package)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(package.DisposalToken);
            var commandService = await package.GetServiceAsync(typeof(IMenuCommandService)) as OleMenuCommandService;
            if (commandService != null)
            {
                new AddActiveScriptToWorkspaceCommand(package, commandService);
            }
        }

        private void Execute(object sender, EventArgs e)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            try
            {
                var dte = Package.GetGlobalService(typeof(DTE)) as DTE;
                var doc = dte?.ActiveDocument;
                if (doc == null)
                {
                    MessageBox.Show("No hay un archivo .sql activo.", "EssentiaLX-SSMS", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                string defaultName = !string.IsNullOrWhiteSpace(doc.FullName)
                    ? Path.GetFileName(doc.FullName)
                    : doc.Name;
                if (string.IsNullOrWhiteSpace(defaultName))
                {
                    defaultName = "Consulta.sql";
                }

                string serverKey = _package.GetActiveServerKey();
                var picker = new WorkspacePickerDialog(_package.WorkspaceManager, serverKey, defaultName);
                if (picker.ShowDialog() != true || string.IsNullOrWhiteSpace(picker.SelectedWorkspaceId))
                {
                    return;
                }

                string targetName = AppDataPaths.NormalizeSqlScriptFileName(picker.SelectedScriptName);
                if (_package.WorkspaceManager.ScriptExistsInWorkspace(picker.SelectedWorkspaceId, targetName))
                {
                    var confirm = MessageBox.Show(
                        $"Ya existe un script llamado '{targetName}' en esta zona de trabajo. ¿Deseas reemplazarlo?",
                        "EssentiaLX-SSMS",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Question);
                    if (confirm != MessageBoxResult.Yes) return;
                }

                string content = ReadDocumentContent(doc);
                var savedItem = _package.WorkspaceManager.SaveScriptToWorkspace(
                    serverKey,
                    picker.SelectedWorkspaceId,
                    targetName,
                    content,
                    overwrite: true);

                // Abre la nueva consulta directamente desde el archivo persistente de la zona de trabajo,
                // para que al guardar (Ctrl+S) se guarde siempre dentro de la zona.
                if (File.Exists(savedItem.FilePath))
                {
                    VsShellUtilities.OpenDocument(_package, savedItem.FilePath);
                }
            }
            catch (Exception ex)
            {
                _package.Logger?.Error("Error al guardar script activo en la zona de trabajo.", ex);
                MessageBox.Show(ex.Message, "EssentiaLX-SSMS", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private static string ReadDocumentContent(Document doc)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            try
            {
                if (doc.Object("TextDocument") is TextDocument textDoc)
                {
                    EditPoint start = textDoc.StartPoint.CreateEditPoint();
                    return start.GetText(textDoc.EndPoint);
                }
            }
            catch
            {
                // Respaldo: leer directamente desde disco si el documento ya existe en disco.
            }

            if (!string.IsNullOrWhiteSpace(doc.FullName) && File.Exists(doc.FullName))
            {
                return File.ReadAllText(doc.FullName);
            }

            return string.Empty;
        }
    }
}
