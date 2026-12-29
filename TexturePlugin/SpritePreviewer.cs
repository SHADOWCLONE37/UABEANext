using AssetsTools.NET.Extra;
using AssetsTools.NET.Texture;
using Avalonia.Media.Imaging;
using TexturePlugin.Helpers;
using UABEANext4.AssetWorkspace;
using UABEANext4.Logic.Mesh;
using UABEANext4.Plugins;

namespace TexturePlugin;

public class SpritePreviewer : IUavPluginPreviewer
{
    public string Name => "预览精灵";
    public string Description => "预览精灵资源";

    private readonly TextureLoader _textureLoader = new();

    public UavPluginPreviewerType SupportsPreview(Workspace workspace, AssetInst selection)
    {
        var previewType = selection.Type == AssetClassID.Sprite
            ? UavPluginPreviewerType.Image
            : UavPluginPreviewerType.None;

        return previewType;
    }

    public (Bitmap?, int) ExecuteImage(Workspace workspace, IUavPluginFunctions funcs, AssetInst selection, out string? error)
    {
        var image = _textureLoader.GetSpriteAvaloniaBitmap(
            workspace, selection, workspace.ConfigSettings.FullCropSprites, out TextureFormat format
        );
        if (image != null)
        {
            error = null;
            return (image, (int)format);
        }
        else
        {
            error = $"精灵贴图解码失败，格式不受支持或数据无效。({format})";
            return (null, -1);
        }
    }

    public MeshObj? ExecuteMesh(Workspace workspace, IUavPluginFunctions funcs, AssetInst selection, out string? error)
        => throw new InvalidOperationException();

    public string? ExecuteText(Workspace workspace, IUavPluginFunctions funcs, AssetInst selection, out string? error)
        => throw new InvalidOperationException();

    public void Cleanup() => _textureLoader.Cleanup();
}
