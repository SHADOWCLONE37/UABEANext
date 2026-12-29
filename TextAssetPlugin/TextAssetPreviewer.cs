using AssetsTools.NET.Extra;
using Avalonia.Media.Imaging;
using System.Text;
using UABEANext4.AssetWorkspace;
using UABEANext4.Logic.Mesh;
using UABEANext4.Plugins;

namespace TextAssetPlugin;
public class TextAssetPreviewer : IUavPluginPreviewer
{
    public string Name => "预览文本";
    public string Description => "预览文本资源";

    const int TEXT_ASSET_MAX_LENGTH = 100000;

    public UavPluginPreviewerType SupportsPreview(Workspace workspace, AssetInst selection)
    {
        var previewType = selection.Type == AssetClassID.TextAsset
            ? UavPluginPreviewerType.Text
            : UavPluginPreviewerType.None;

        return previewType;
    }

    public string? ExecuteText(Workspace workspace, IUavPluginFunctions funcs, AssetInst selection, out string? error)
    {
        try
        {
            var textAssetBf = workspace.GetBaseField(selection);
            if (textAssetBf == null)
            {
                error = "无法预览。";
                return null;
            }

            var text = textAssetBf["m_Script"].AsByteArray;
            string trimmedText;
            if (text.Length <= TEXT_ASSET_MAX_LENGTH)
            {
                trimmedText = Encoding.UTF8.GetString(text);
            }
            else
            {
                trimmedText = Encoding.UTF8.GetString(text[..TEXT_ASSET_MAX_LENGTH]) + $"... (and {text.Length - TEXT_ASSET_MAX_LENGTH} bytes more)";
            }

            error = null;
            return trimmedText;
        }
        catch (Exception ex)
        {
            error = $"文本资源解码失败。\n{ex}";
            return null;
        }
    }

    public (Bitmap?, int) ExecuteImage(Workspace workspace, IUavPluginFunctions funcs, AssetInst selection, out string? error)
        => throw new InvalidOperationException();

    public MeshObj? ExecuteMesh(Workspace workspace, IUavPluginFunctions funcs, AssetInst selection, out string? error)
        => throw new InvalidOperationException();

    public void Cleanup() { }
}
