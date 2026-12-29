using AssetsTools.NET.Extra;
using AssetsTools.NET.Texture;
using AssetsTools.NET.Texture.TextureDecoders.CrnUnity;
using Avalonia.Media.Imaging;
using TexturePlugin.Helpers;
using UABEANext4.AssetWorkspace;
using UABEANext4.Logic.Mesh;
using UABEANext4.Plugins;

namespace TexturePlugin;
public class TexturePreviewer : IUavPluginPreviewer
{
    public string Name => "预览贴图";
    public string Description => "预览二维贴图";

    public UavPluginPreviewerType SupportsPreview(Workspace workspace, AssetInst selection)
    {
        var previewType = selection.Type == AssetClassID.Texture2D
            ? UavPluginPreviewerType.Image
            : UavPluginPreviewerType.None;

        return previewType;
    }

    public (Bitmap?, int) ExecuteImage(Workspace workspace, IUavPluginFunctions funcs, AssetInst selection, out string? error)
    {
        try
        {
            var image = TextureLoader.GetTexture2DBitmap(workspace, selection, out TextureFormat format);
            if (image != null)
            {
                error = null;
                return (image, (int)format);
            }
            else
            {
                error = $"贴图解码失败，格式不受支持或数据无效。({format})";
                return (null, (int)format);
            }
        }
        catch (Exception ex)
        {
            error = $"贴图解码失败。\n{ex}";
            return (null, -1);
        }
    }

    public MeshObj? ExecuteMesh(Workspace workspace, IUavPluginFunctions funcs, AssetInst selection, out string? error)
        => throw new InvalidOperationException();

    public string? ExecuteText(Workspace workspace, IUavPluginFunctions funcs, AssetInst selection, out string? error)
        => throw new InvalidOperationException();

    public void Cleanup() { }
}
