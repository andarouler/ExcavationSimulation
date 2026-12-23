using System.IO;
using UnityEditor.AssetImporters;

// Imports .mhd headers as volume datasets in physical size, *_labels and *_distance as textures (see make_block.py)
[ScriptedImporter(2, "mhd")]
public class MhdImporter : ScriptedImporter
{
    public override void OnImportAsset(AssetImportContext ctx)
    {
        try
        {
            var header = MhdHeader.Read(ctx.assetPath);
            ctx.DependsOnSourceAsset(header.DataPath);
            string name = Path.GetFileNameWithoutExtension(ctx.assetPath);
            bool perVoxelBytes = name.EndsWith("_labels") || name.EndsWith("_distance");
            UnityEngine.Object asset = perVoxelBytes ? header.LoadTexture() : header.LoadDataset();
            ctx.AddObjectToAsset("main obj", asset);
            ctx.SetMainObject(asset);
        }
        catch (InvalidDataException e)
        {
            ctx.LogImportError(e.Message);
        }
    }
}
