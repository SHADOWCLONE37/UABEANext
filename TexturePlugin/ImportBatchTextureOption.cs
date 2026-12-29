using AssetsTools.NET.Extra;
using AssetsTools.NET.Texture;
using Avalonia.Platform.Storage;
using System.Text;
using TexturePlugin.Helpers;
using UABEANext4.AssetWorkspace;
using UABEANext4.Plugins;
using UABEANext4.ViewModels.Dialogs;

namespace TexturePlugin;

public class ImportBatchTextureOption : IUavPluginOption
{
    public string Name => "导入贴图";

    public string Description => "从文件夹批量导入 PNG、TGA、BMP 或 JPG 贴图";

    public UavPluginMode Options => UavPluginMode.Import;

    public bool SupportsSelection(Workspace workspace, UavPluginMode mode, IList<AssetInst> selection)
    {
        if (mode != UavPluginMode.Import)
        {
            return false;
        }

        var typeId = (int)AssetClassID.Texture2D;
        return selection.All(a => a.TypeId == typeId);
    }

    public async Task<bool> Execute(Workspace workspace, IUavPluginFunctions funcs, UavPluginMode mode, IList<AssetInst> selection)
    {
        return await BatchImport(workspace, funcs, selection);
    }

    public async Task<bool> BatchImport(Workspace workspace, IUavPluginFunctions funcs, IList<AssetInst> selection)
    {
        var dir = await funcs.ShowOpenFolderDialog(new FolderPickerOpenOptions()
        {
            Title = "选择导入目录"
        });

        if (dir == null)
        {
            return false;
        }

        var extensions = new List<string>() { "bmp", "png", "jpg", "jpeg", "tga" };
        var batchInfosViewModel = new BatchImportViewModel(workspace, selection.ToList(), dir, extensions);
        if (batchInfosViewModel.DataGridItems.Count == 0)
        {
            await funcs.ShowMessageDialog("错误", "目录中没有匹配文件。请检查文件名是否符合 UABEA 的命名规则。");
            return false;
        }

        var batchInfosResult = await funcs.ShowDialog(batchInfosViewModel);
        if (batchInfosResult == null)
        {
            return false;
        }

        var success = await ImportTextures(workspace, funcs, batchInfosResult);
        return success;
    }

    private async Task<bool> ImportTextures(Workspace workspace, IUavPluginFunctions funcs, List<ImportBatchInfo> infos)
    {
        var errorBuilder = new StringBuilder();
        foreach (var info in infos)
        {
            var asset = info.Asset;
            var errorAssetName = $"{Path.GetFileName(asset.FileInstance.path)}/{asset.PathId}";

            var baseField = TextureHelper.GetByteArrayTexture(workspace, asset);
            if (baseField == null)
            {
                errorBuilder.AppendLine($"[{errorAssetName}]: 读取失败");
                continue;
            }

            var tex = TextureFile.ReadTextureFile(baseField);
            if (tex.m_PlatformBlob.Length != 0)
            {
                TextureHelper.SwizzleOptIn(tex, asset.FileInstance.file);
            }

            if (info.ImportFile == null || !File.Exists(info.ImportFile))
            {
                errorBuilder.AppendLine($"[{errorAssetName}]: 导入失败，找不到文件 {info.ImportFile ?? "[null]"} does not exist.");
                continue;
            }

            int mipCount = Math.Max(1, tex.m_MipCount);

            try
            {
                TextureImport.Load(tex, info.ImportFile, mipCount);
                tex.WriteTo(baseField);
                asset.UpdateAssetDataAndRow(workspace, baseField);
            }
            catch (Exception e)
            {
                errorBuilder.AppendLine($"[{errorAssetName}]: 导入失败。 {e}");
            }
        }

        if (errorBuilder.Length > 0)
        {
            string[] firstLines = errorBuilder.ToString().Split('\n').Take(20).ToArray();
            string firstLinesStr = string.Join('\n', firstLines);
            await funcs.ShowMessageDialog("错误", firstLinesStr);
        }

        return true;
    }
}
