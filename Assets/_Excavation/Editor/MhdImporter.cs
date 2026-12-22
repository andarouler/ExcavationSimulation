using System.IO;
using UnityEditor.AssetImporters;

// Imports .mhd headers as volume datasets in physical size
[ScriptedImporter(1, "mhd")]
public class MhdImporter : ScriptedImporter
{
    public override void OnImportAsset(AssetImportContext ctx)
    {
        try
        {
            var header = MhdHeader.Read(ctx.assetPath);
            ctx.DependsOnSourceAsset(header.DataPath);
            var dataset = header.LoadDataset();
            ctx.AddObjectToAsset("main obj", dataset);
            ctx.SetMainObject(dataset);
        }
        catch (InvalidDataException e)
        {
            ctx.LogImportError(e.Message);
        }
    }
}
