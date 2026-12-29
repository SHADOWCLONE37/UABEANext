using AssetsTools.NET.Extra;
using Avalonia.Media.Imaging;
using UABEANext4.AssetWorkspace;
using UABEANext4.Logic.Mesh;
using UABEANext4.Plugins;

namespace MeshPlugin;
public class MeshPreviewer : IUavPluginPreviewer
{
    public string Name => "预览网格";
    public string Description => "预览网格资源";

    private static bool IsGameObjectWithMeshFilter(Workspace workspace, AssetInst goAsset)
    {
        if (goAsset.Type != AssetClassID.GameObject)
            return false;

        var goBase = workspace.GetBaseField(goAsset);
        if (goBase is null)
            return false;

        var goComponents = goBase["m_Component.Array"];
        foreach (var componentPair in goComponents)
        {
            var component = componentPair[componentPair.Children.Count - 1];
            // cheaper to use AssetFileInfo rather than AssetInst
            var componentInf = workspace.GetAssetFileInfo(goAsset.FileInstance, component);
            if (componentInf is not null && componentInf.TypeId == (int)AssetClassID.MeshFilter)
            {
                return true;
            }
        }

        return false;
    }

    private static AssetInst? GetMeshFromGameObject(Workspace workspace, AssetInst goAsset)
    {
        var goBase = workspace.GetBaseField(goAsset);
        if (goBase is null)
            return null;

        var goComponents = goBase["m_Component.Array"];
        foreach (var componentPair in goComponents)
        {
            var component = componentPair[componentPair.Children.Count - 1];
            // cheaper to use AssetFileInfo rather than AssetInst
            var componentInf = workspace.GetAssetFileInfo(goAsset.FileInstance, component);
            if (componentInf is not null && componentInf.TypeId == (int)AssetClassID.MeshFilter)
            {
                var mfiltAsset = new AssetInst(goAsset.FileInstance, componentInf);
                var mfiltBase = workspace.GetBaseField(mfiltAsset);
                if (mfiltBase is null)
                    return null;

                var meshAsset = workspace.GetAssetInst(mfiltAsset.FileInstance, mfiltBase["m_Mesh"]);
                if (meshAsset is null)
                    return null;

                return meshAsset;
            }
        }

        return null;
    }

    public UavPluginPreviewerType SupportsPreview(Workspace workspace, AssetInst selection)
    {
        var previewType = selection.Type == AssetClassID.Mesh || IsGameObjectWithMeshFilter(workspace, selection)
            ? UavPluginPreviewerType.Mesh
            : UavPluginPreviewerType.None;

        return previewType;
    }

    public MeshObj? ExecuteMesh(Workspace workspace, IUavPluginFunctions funcs, AssetInst selection, out string? error)
    {
        try
        {
            // if we selected a gameobject, do gameobject -> meshfilter -> mesh
            if (selection.Type == AssetClassID.GameObject)
            {
                // todo: make GetComponent helper function for all plugins
                var maybeMeshAsset = GetMeshFromGameObject(workspace, selection);
                if (maybeMeshAsset is null)
                {
                    error = "无法加载网格，预览不可用。";
                    return null;
                }

                selection = maybeMeshAsset;
            }

            var meshBf = workspace.GetBaseField(selection);
            if (meshBf == null)
            {
                error = "无法读取网格字段，预览不可用。";
                return null;
            }

            var version = workspace.ReaderFor(selection.FileInstance).ClassDatabase?.Header.Version ?? new UnityVersion(selection.FileInstance.file.Metadata.UnityVersion);
            var meshObj = new MeshObj(selection.FileInstance, meshBf, version);

            error = null;
            return meshObj;
        }
        catch (Exception ex)
        {
            error = $"网格解码失败。\n{ex}";
            return null;
        }
    }

    public (Bitmap?, int) ExecuteImage(Workspace workspace, IUavPluginFunctions funcs, AssetInst selection, out string? error)
        => throw new InvalidOperationException();

    public string? ExecuteText(Workspace workspace, IUavPluginFunctions funcs, AssetInst selection, out string? error)
        => throw new InvalidOperationException();

    public void Cleanup() { }
}
