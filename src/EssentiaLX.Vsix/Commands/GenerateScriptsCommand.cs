using System;
using System.ComponentModel.Design;
using System.Threading.Tasks;
using EssentiaLX.Vsix.UI;
using Microsoft.VisualStudio.Shell;

namespace EssentiaLX.Vsix.Commands
{
    internal sealed class GenerateScriptsCommand
    {
        public const int CommandId = 0x0100;
        private readonly EssentiaLxPackage _package;

        private GenerateScriptsCommand(EssentiaLxPackage package, OleMenuCommandService commandService)
        {
            _package = package;
            var menuCommandId = new CommandID(EssentiaLxPackage.CommandSetGuid, CommandId);
            var menuItem = new MenuCommand(Execute, menuCommandId);
            commandService.AddCommand(menuItem);
        }

        public static async Task InitializeAsync(EssentiaLxPackage package)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(package.DisposalToken);
            var commandService = await package.GetServiceAsync(typeof(IMenuCommandService)) as OleMenuCommandService;
            if (commandService != null)
            {
                new GenerateScriptsCommand(package, commandService);
            }
        }

        private void Execute(object sender, EventArgs e)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            string defaultConn = _package.GetActiveConnectionString();
            var window = new GenerateScriptsWindow(
                _package.TemplateRepository,
                _package.SettingsRepository,
                _package.Logger,
                defaultConn);
            window.ShowDialog();
        }
    }
}
