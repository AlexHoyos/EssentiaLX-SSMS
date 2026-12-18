using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel.Design;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using EnvDTE;
using EssentiaLX.Scripting.Services;
using EssentiaLX.Vsix.UI;
using Microsoft.Data.SqlClient;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;

namespace EssentiaLX.Vsix.Commands
{
    internal sealed class TrackingCommands : IDisposable
    {
        public const int StartTrackingCommandId = 0x0103;
        public const int StopTrackingCommandId = 0x0104;
        public const int ViewSessionsCommandId = 0x0105;

        private readonly EssentiaLxPackage _package;
        private readonly ChangeTrackingService _trackingService;
        private readonly DTE _dte;
        private readonly CommandEvents _globalCommandEvents;
        private readonly Dictionary<string, bool> _executeCmdCache =
            new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        private TrackingCommands(
            EssentiaLxPackage package,
            OleMenuCommandService commandService,
            DTE dte)
        {
            _package = package;
            _trackingService = package.ChangeTrackingService;
            _dte = dte;

            var startCmd = new OleMenuCommand(OnStartTrackingClick, new CommandID(EssentiaLxPackage.CommandSetGuid, StartTrackingCommandId));
            startCmd.BeforeQueryStatus += OnStartBeforeQueryStatus;
            commandService.AddCommand(startCmd);

            var stopCmd = new OleMenuCommand(OnStopTrackingClick, new CommandID(EssentiaLxPackage.CommandSetGuid, StopTrackingCommandId));
            stopCmd.BeforeQueryStatus += OnStopBeforeQueryStatus;
            commandService.AddCommand(stopCmd);

            var viewCmd = new OleMenuCommand(OnViewSessionsClick, new CommandID(EssentiaLxPackage.CommandSetGuid, ViewSessionsCommandId));
            commandService.AddCommand(viewCmd);

            _trackingService.TrackingStateChanged += (_, __) => RefreshToolbarUi();

            if (_dte?.Events != null)
            {
                // Mantener referencia fuerte a CommandEvents para que el GC no libere el sink COM.
                _globalCommandEvents = _dte.Events.get_CommandEvents(null, 0);
                if (_globalCommandEvents != null)
                {
                    _globalCommandEvents.BeforeExecute += OnBeforeDteCommandExecute;
                }
            }

            EnsureTrackingToolbarVisible();
        }

        public static async Task<TrackingCommands> InitializeAsync(EssentiaLxPackage package)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(package.DisposalToken);
            var commandService = await package.GetServiceAsync(typeof(IMenuCommandService)) as OleMenuCommandService;
            var dte = await package.GetServiceAsync(typeof(DTE)) as DTE
                      ?? Package.GetGlobalService(typeof(DTE)) as DTE;

            if (commandService == null) return null;
            return new TrackingCommands(package, commandService, dte);
        }

        private void OnStartBeforeQueryStatus(object sender, EventArgs e)
        {
            if (sender is OleMenuCommand cmd)
            {
                cmd.Visible = !_trackingService.IsTrackingActive;
                cmd.Enabled = !_trackingService.IsTrackingActive;
            }
        }

        private void OnStopBeforeQueryStatus(object sender, EventArgs e)
        {
            if (sender is OleMenuCommand cmd)
            {
                bool active = _trackingService.IsTrackingActive;
                cmd.Visible = active;
                cmd.Enabled = active;
                if (active)
                {
                    int count = _trackingService.ActiveAffectedObjectCount;
                    cmd.Text = count > 0 ? $"Tracking: Stop ({count})" : "Tracking: Stop";
                }
            }
        }

        private void OnStartTrackingClick(object sender, EventArgs e)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            string serverKey = _package.GetActiveServerKey();
            _trackingService.StartSession(serverKey);
            RefreshToolbarUi();
        }

        private void OnStopTrackingClick(object sender, EventArgs e)
        {
            _ = _package.JoinableTaskFactory.RunAsync(async () =>
            {
                await _package.JoinableTaskFactory.SwitchToMainThreadAsync(_package.DisposalToken);
                await StopAndPromptSaveSessionAsync();
            });
        }

        private async Task StopAndPromptSaveSessionAsync()
        {
            await _package.JoinableTaskFactory.SwitchToMainThreadAsync(_package.DisposalToken);

            TryGetActiveQueryWindowConnection(out string activeConn, out _);
            string fallbackConn = !string.IsNullOrWhiteSpace(activeConn)
                ? activeConn
                : _package.GetActiveConnectionString();

            var pending = await _trackingService.StopAndCaptureAfterStateAsync(fallbackConn, _package.DisposalToken);
            await _package.JoinableTaskFactory.SwitchToMainThreadAsync(_package.DisposalToken);
            RefreshToolbarUi();

            if (pending == null) return;

            string defaultName = $"Sesion_{DateTime.Now:yyyyMMdd_HHmm}";
            while (true)
            {
                var prompt = new PromptTextDialog(
                    "Guardar Sesión de Tracking",
                    $"Sesión detenida ({pending.AffectedObjects.Count} objeto(s) afectado(s)). Ingresa el nombre para guardar la sesión:",
                    defaultName);

                if (prompt.ShowDialog() == true)
                {
                    try
                    {
                        string savedPath = _trackingService.PersistPendingSession(pending, prompt.InputText);
                        string folderName = Path.GetFileName(savedPath);

                        var openNow = MessageBox.Show(
                            $"Sesión '{prompt.InputText}' guardada correctamente en:\n{savedPath}\n\n¿Deseas consultar el resumen y diferencias ahora?",
                            "EssentiaLX — Tracking",
                            MessageBoxButton.YesNo,
                            MessageBoxImage.Information);

                        if (openNow == MessageBoxResult.Yes)
                        {
                            var viewer = new TrackingSessionsWindow(_trackingService.Repository, _package.Logger, folderName);
                            viewer.ShowDialog();
                        }
                    }
                    catch (Exception ex)
                    {
                        _package.Logger?.Error("Error guardando sesión de Tracking.", ex);
                        MessageBox.Show(ex.Message, "Error al guardar sesión", MessageBoxButton.OK, MessageBoxImage.Error);
                    }
                    break;
                }

                var discard = MessageBox.Show(
                    "¿Deseas descartar esta sesión de seguimiento sin guardar los cambios capturados?",
                    "Descartar sesión de Tracking",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning);

                if (discard == MessageBoxResult.Yes)
                {
                    _trackingService.DiscardPendingSession();
                    break;
                }
            }
        }

        private void OnViewSessionsClick(object sender, EventArgs e)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var window = new TrackingSessionsWindow(_trackingService.Repository, _package.Logger);
            window.ShowDialog();
        }

        private void OnBeforeDteCommandExecute(string guid, int id, object customIn, object customOut, ref bool cancelDefault)
        {
            if (!_trackingService.IsTrackingActive) return;

            ThreadHelper.ThrowIfNotOnUIThread();
            try
            {
                if (!IsSqlExecuteCommand(guid, id)) return;

                string sqlToExecute = ReadSqlAboutToExecute();
                if (string.IsNullOrWhiteSpace(sqlToExecute)) return;

                if (!TryGetActiveQueryWindowConnection(out string connStr, out string activeDb))
                {
                    connStr = _package.GetActiveConnectionString();
                    activeDb = "master";
                }

                _trackingService.RecordBeforeExecution(sqlToExecute, connStr, activeDb);
                RefreshToolbarUi();
            }
            catch (Exception ex)
            {
                _package.Logger?.Error("Error interceptando ejecución SQL para Tracking.", ex);
            }
        }

        private bool IsSqlExecuteCommand(string guid, int id)
        {
            if (string.IsNullOrWhiteSpace(guid)) return false;

            string key = $"{guid.Trim('{', '}').ToUpperInvariant()}:{id}";
            if (_executeCmdCache.TryGetValue(key, out bool cached))
            {
                return cached;
            }

            bool isExecute = false;
            try
            {
                // GUID clásico de Query.Execute en SSMS
                string cleanGuid = guid.Trim('{', '}');
                if (string.Equals(cleanGuid, "52692960-56BC-4989-B5D3-94C47A513E8D", StringComparison.OrdinalIgnoreCase) && id == 1)
                {
                    isExecute = true;
                }
                else if (_dte?.Commands != null)
                {
                    Command cmd = _dte.Commands.Item(guid, id);
                    string name = cmd?.Name ?? string.Empty;
                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        bool hasExecuteWord = name.IndexOf("Execute", StringComparison.OrdinalIgnoreCase) >= 0;
                        bool isExcluded = name.IndexOf("Plan", StringComparison.OrdinalIgnoreCase) >= 0
                                          || name.IndexOf("Parse", StringComparison.OrdinalIgnoreCase) >= 0
                                          || name.IndexOf("Debug", StringComparison.OrdinalIgnoreCase) >= 0
                                          || name.IndexOf("Sqlcmd", StringComparison.OrdinalIgnoreCase) >= 0;

                        if (string.Equals(name, "Query.Execute", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(name, "SQL.TSqlEditorExecuteQuery", StringComparison.OrdinalIgnoreCase) ||
                            (hasExecuteWord && !isExcluded &&
                             (name.StartsWith("Query.", StringComparison.OrdinalIgnoreCase) ||
                              name.StartsWith("SQL.", StringComparison.OrdinalIgnoreCase))))
                        {
                            isExecute = true;
                        }
                    }
                }
            }
            catch
            {
                isExecute = false;
            }

            _executeCmdCache[key] = isExecute;
            return isExecute;
        }

        private string ReadSqlAboutToExecute()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var doc = _dte?.ActiveDocument;
            if (doc == null) return string.Empty;

            try
            {
                if (doc.Object("TextDocument") is TextDocument textDoc)
                {
                    string selected = textDoc.Selection?.Text;
                    if (!string.IsNullOrWhiteSpace(selected))
                    {
                        return selected;
                    }

                    EditPoint start = textDoc.StartPoint.CreateEditPoint();
                    return start.GetText(textDoc.EndPoint);
                }
            }
            catch
            {
                // Ignorar si la ventana activa no es un editor de texto SQL.
            }

            return string.Empty;
        }

        private bool TryGetActiveQueryWindowConnection(out string connectionString, out string databaseName)
        {
            connectionString = null;
            databaseName = null;

            try
            {
                var serviceCacheType = Type.GetType(
                    "Microsoft.SqlServer.Management.UI.VSIntegration.ServiceCache, SqlPackageBase",
                    throwOnError: false);
                object scriptFactory = serviceCacheType?
                    .GetProperty("ScriptFactory", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)?
                    .GetValue(null);

                object wndConnWrapper = scriptFactory?.GetType()
                    .GetProperty("CurrentlyActiveWndConnectionInfo", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?
                    .GetValue(scriptFactory);

                object uiConn = wndConnWrapper?.GetType()
                    .GetProperty("UIConnectionInfo", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?
                    .GetValue(wndConnWrapper);

                if (uiConn == null) return false;

                var uiType = uiConn.GetType();
                string serverName = uiType.GetProperty("ServerName")?.GetValue(uiConn) as string;
                if (string.IsNullOrWhiteSpace(serverName)) return false;

                if (uiType.GetProperty("AdvancedOptions")?.GetValue(uiConn) is NameValueCollection adv)
                {
                    databaseName = adv["DATABASE"];
                }

                int authType = 0;
                object rawAuth = uiType.GetProperty("AuthenticationType")?.GetValue(uiConn);
                if (rawAuth is int a) authType = a;

                string userName = uiType.GetProperty("UserName")?.GetValue(uiConn) as string;
                string password = uiType.GetProperty("Password")?.GetValue(uiConn) as string;
                if (string.IsNullOrEmpty(password))
                {
                    password = uiType.GetProperty("InMemoryPassword")?.GetValue(uiConn) as string;
                }

                var csb = new SqlConnectionStringBuilder
                {
                    DataSource = serverName,
                    InitialCatalog = string.IsNullOrWhiteSpace(databaseName) ? "master" : databaseName,
                    TrustServerCertificate = true
                };

                if (authType == 0 || string.IsNullOrWhiteSpace(userName))
                {
                    csb.IntegratedSecurity = true;
                }
                else
                {
                    csb.IntegratedSecurity = false;
                    csb.UserID = userName;
                    csb.Password = password ?? string.Empty;
                }

                connectionString = csb.ConnectionString;
                return true;
            }
            catch (Exception ex)
            {
                _package.Logger?.Error("No se pudo obtener UIConnectionInfo de la consulta activa.", ex);
                return false;
            }
        }

        private void EnsureTrackingToolbarVisible()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            try
            {
                object commandBars = _dte?.CommandBars;
                if (commandBars == null) return;

                var itemProp = commandBars.GetType().GetProperty("Item", new[] { typeof(object) });
                foreach (string barName in new[] { "Tracking", "EssentiaLX Tracking" })
                {
                    try
                    {
                        object bar = itemProp?.GetValue(commandBars, new object[] { barName });
                        if (bar != null)
                        {
                            bar.GetType().GetProperty("Visible")?.SetValue(bar, true);
                            break;
                        }
                    }
                    catch
                    {
                        // Intentar siguiente nombre.
                    }
                }
            }
            catch
            {
                // Si el host aún no cargó CommandBars, el usuario también puede verla en Ver > Barras de herramientas > Tracking.
            }
        }

        private void RefreshToolbarUi()
        {
            try
            {
                ThreadHelper.JoinableTaskFactory.RunAsync(async () =>
                {
                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(_package.DisposalToken);
                    if (await _package.GetServiceAsync(typeof(SVsUIShell)) is IVsUIShell uiShell)
                    {
                        uiShell.UpdateCommandUI(0);
                    }
                });
            }
            catch
            {
                // Ignorar errores no críticos de refresco de UI.
            }
        }

        public void Dispose()
        {
            if (_globalCommandEvents != null)
            {
                _globalCommandEvents.BeforeExecute -= OnBeforeDteCommandExecute;
            }
        }
    }
}
