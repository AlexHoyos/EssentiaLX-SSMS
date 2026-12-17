using System;
using System.Collections.Generic;

namespace EssentiaLX.Core.Models
{
    public enum WorkspaceItemType
    {
        DatabaseObject,
        SqlScript
    }

    public sealed class ServerWorkspaceStore
    {
        public string SchemaVersion { get; set; } = "1.0";
        public string ServerKey { get; set; } = string.Empty;
        public List<WorkspaceFolder> Folders { get; set; } = new List<WorkspaceFolder>();
        public List<WorkspaceDefinition> Workspaces { get; set; } = new List<WorkspaceDefinition>();
    }

    public sealed class WorkspaceFolder
    {
        public string Id { get; set; } = "fld-" + Guid.NewGuid().ToString("N").Substring(0, 8);
        public string Name { get; set; } = string.Empty;
        public string ParentFolderId { get; set; }
    }

    public sealed class WorkspaceDefinition
    {
        public string Id { get; set; } = "ws-" + Guid.NewGuid().ToString("N").Substring(0, 8);
        public string Name { get; set; } = string.Empty;
        public string FolderId { get; set; }
        public List<WorkspaceItem> Items { get; set; } = new List<WorkspaceItem>();
    }

    public sealed class WorkspaceItem
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public WorkspaceItemType ItemType { get; set; }
        public string Database { get; set; } = string.Empty;
        public string Schema { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string ObjectType { get; set; } = string.Empty;
        public string Urn { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public string FilePath { get; set; } = string.Empty;

        public string GetEffectiveLabel()
        {
            if (ItemType == WorkspaceItemType.SqlScript)
            {
                return string.IsNullOrWhiteSpace(DisplayName)
                    ? System.IO.Path.GetFileName(FilePath ?? string.Empty)
                    : DisplayName;
            }

            string objName = string.IsNullOrWhiteSpace(Schema) ? Name : $"{Schema}.{Name}";
            return string.IsNullOrWhiteSpace(Database) ? objName : $"{objName} [{Database}]";
        }
    }
}
