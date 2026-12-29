using AssetsTools.NET.Extra;
using Avalonia.Platform.Storage;
using System.Text;
using UABEANext4.AssetWorkspace;
using UABEANext4.Plugins;
using UABEANext4.ViewModels.Dialogs;

namespace FontPlugin;

public class ImportFontOption : IUavPluginOption
{
    public string Name => "导入字体";
    public string Description => "从 TTF 或 OTF 文件导入字体";
    public UavPluginMode Options => UavPluginMode.Import;

    public bool SupportsSelection(Workspace workspace, UavPluginMode mode, IList<AssetInst> selection)
    {
        if (mode != UavPluginMode.Import)
        {
            return false;
        }

        var typeId = (int)AssetClassID.Font;
        return selection.All(a => a.TypeId == typeId);
    }

    public async Task<bool> Execute(Workspace workspace, IUavPluginFunctions funcs, UavPluginMode mode, IList<AssetInst> selection)
    {
        if (selection.Count > 1)
        {
            return await BatchImport(workspace, funcs, selection);
        }
        else
        {
            return await SingleImport(workspace, funcs, selection);
        }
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

        var extensions = new List<string>() { "ttf", "otf" };
        var batchInfosViewModel = new BatchImportViewModel(workspace, selection.ToList(), dir, extensions);

        if (batchInfosViewModel.DataGridItems.Count == 0)
        {
            await funcs.ShowMessageDialog("错误", "没有匹配的 TTF 或 OTF 文件。请检查文件名和资源名。");
            return false;
        }

        var batchInfosResult = await funcs.ShowDialog(batchInfosViewModel);
        if (batchInfosResult == null)
        {
            return false;
        }

        var errorBuilder = new StringBuilder();
        foreach (ImportBatchInfo info in batchInfosResult)
        {
            var asset = info.Asset;
            var errorAssetName = $"{Path.GetFileName(asset.FileInstance.path)}/{asset.PathId}";

            var baseField = FontHelper.GetByteArrayFont(workspace, asset);
            if (baseField == null)
            {
                errorBuilder.AppendLine($"[{errorAssetName}]: 读取字体模板失败");
                continue;
            }

            var filePath = info.ImportFile;
            if (filePath == null || !File.Exists(filePath))
            {
                errorBuilder.AppendLine($"[{errorAssetName}]: file {info.ImportFile ?? "[null]"} does not exist.");
                continue;
            }

            try
            {
                byte[] byteData = File.ReadAllBytes(filePath);
                baseField["m_FontData.Array"].AsByteArray = byteData;
                asset.UpdateAssetDataAndRow(workspace, baseField);
            }
            catch (Exception ex)
            {
                errorBuilder.AppendLine($"[{errorAssetName}]: {ex.Message}");
            }
        }

        if (errorBuilder.Length > 0)
        {
            string[] firstLines = errorBuilder.ToString().Split('\n').Take(20).ToArray();
            string firstLinesStr = string.Join('\n', firstLines);
            await funcs.ShowMessageDialog("错误", "导入时发生错误。\n" + firstLinesStr);
        }

        return true;
    }

    public async Task<bool> SingleImport(Workspace workspace, IUavPluginFunctions funcs, IList<AssetInst> selection)
    {
        var filePaths = await funcs.ShowOpenFileDialog(new FilePickerOpenOptions()
        {
            Title = "加载字体文件",
            FileTypeFilter = new List<FilePickerFileType>()
            {
                new("字体文件 (*.ttf, *.otf)") { Patterns = ["*.ttf", "*.otf"] },
                new("所有类型 (*.*)") { Patterns = ["*"] },
            },
            AllowMultiple = false
        });

        if (filePaths == null || filePaths.Length == 0)
        {
            return false;
        }

        var filePath = filePaths[0];
        if (!File.Exists(filePath))
        {
            await funcs.ShowMessageDialog("错误", $"文件 {filePath} 不存在。");
            return false;
        }

        var asset = selection[0];
        var baseField = FontHelper.GetByteArrayFont(workspace, asset);
        if (baseField == null)
        {
            await funcs.ShowMessageDialog("错误", "读取字体资源结构失败。");
            return false;
        }

        try
        {
            byte[] byteData = File.ReadAllBytes(filePath);
            baseField["m_FontData.Array"].AsByteArray = byteData;
            asset.UpdateAssetDataAndRow(workspace, baseField);
        }
        catch (Exception ex)
        {
            await funcs.ShowMessageDialog("错误", $"导入失败。{ex.Message}");
            return false;
        }

        return true;
    }
}