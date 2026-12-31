using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Parameters;
using Grasshopper.Kernel.Undo;
using HopperWire;

internal static class PluginChecks
{
    // One user save is one write because the plugin neither saves nor reacts to a save. GH_Document
    // cannot load outside Rhino, so check that the built plugin never references those members.
    private static readonly string[] SaveMembers = {
        "Save", "SaveAs", "SaveQuiet", "SaveBackup", "SaveDocument", "SaveDocumentAs",
        "ScriptAccess_SaveDocument", "ScriptAccess_SaveDocumentAs", "AutoSave", "WriteToFile",
        "add_ModifiedChanged", "add_FilePathChanged", "add_Idle", "ScheduleSolution", "InvokeOnUiThread"
    };

    public static void Run(Action<bool, string> check)
    {
        string output = typeof(PluginChecks).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(item => item.Key == "PluginOutput").Value;
        foreach (string framework in new[] { "net48", "net7.0", "net7.0-windows" })
        {
            using var stream = File.OpenRead(Path.Combine(output, framework, "HopperWire.gha"));
            using var plugin = new PEReader(stream);
            var metadata = plugin.GetMetadataReader();
            var members = metadata.MemberReferences
                .Select(handle => metadata.GetString(metadata.GetMemberReference(handle).Name)).ToHashSet();
            check(members.Contains("set_WireDisplay"), $"{framework}: the scan sees the plugin's Grasshopper calls");
            var found = SaveMembers.Where(members.Contains).ToArray();
            check(found.Length == 0, $"{framework}: must not save, watch saves or defer work, but uses {string.Join(", ", found)}");
        }

        var batch = new WireUndoBatch();
        var records = new List<GH_UndoRecord>();
        batch.Push(records.Add);
        check(records.Count == 0, "A pass without changes adds no undo step");
        for (int i = 0; i < 3; i++)
        {
            var param = new Param_Number();
            batch.Capture(param);
            param.WireDisplay = GH_ParamWireDisplay.hidden;
        }
        batch.Push(records.Add);
        batch.Push(records.Add);
        check(records.Count == 1 && records[0].ActionCount == 3, "One pass over several inputs is one undo step");
    }
}
