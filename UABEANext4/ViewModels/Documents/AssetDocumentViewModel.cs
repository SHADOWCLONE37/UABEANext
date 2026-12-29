using AssetsTools.NET;
using AssetsTools.NET.Extra;
using Avalonia;
using Avalonia.Collections;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Dock.Model.Mvvm.Controls;
using DynamicData;
using DynamicData.Binding;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Reactive.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using UABEANext4.AssetWorkspace;
using UABEANext4.Logic;
using UABEANext4.Logic.Configuration;
using UABEANext4.Logic.Dialogs;
using UABEANext4.Logic.ImportExport;
using UABEANext4.Plugins;
using UABEANext4.Util;
using UABEANext4.ViewModels.Dialogs;
using UABEANext4.ViewModels.Menu;

namespace UABEANext4.ViewModels.Documents;

public partial class AssetDocumentViewModel : Document
{
    const string TOOL_TITLE = "Asset Document";

    public Workspace Workspace { get; }
    public bool LoadContainers { get; }

    public List<AssetInst> SelectedItems { get; set; } = [];
    public List<AssetsFileInstance> FileInsts { get; set; } = [];

    public ReadOnlyObservableCollection<AssetInst> Items { get; set; } = new([]);

    public Dictionary<AssetClassID, string> ClassIdToString { get; }

    [ObservableProperty]
    private DataGridCollectionView _collectionView = new(new List<object>());
    [ObservableProperty]
    private string _searchText = "";
    [ObservableProperty]
    private ObservableCollection<PluginItemInfo> _pluginsItems = [];

    [ObservableProperty]
    private bool _isSearchCaseSensitive = false;
    [ObservableProperty]
    private AssetTextSearchKind _searchKind = 0;

    [ObservableProperty]
    private ObservableCollection<MenuOptionViewModel> _contextMenuItems = [];

    [ObservableProperty]
    private bool _isBusy;

    public event Action? ShowPluginsContextMenuAction;
    public event Action<List<AssetInst>>? SetSelectedItemsAction;

    private List<TypeFilterTypeEntry>? _filterTypes = null;
    private HashSet<TypeFilterTypeEntry> _filterTypesFiltered = [];
    private Dictionary<AssetsFileInstance, AssetTypeReference?[]> _typeRefLookup = [];
    private readonly Action<string> _setDataGridFilterDb;

    private IDisposable? _disposableLastList;
    private CancellationTokenSource? _loadCtSrc;

    private readonly ViewModelFactory _vmFac;
    private readonly IDialogService _dialogSvc;
    private readonly IUavPluginFunctions _pluginFuncs;

    [Obsolete("This constructor is for the designer only and should not be used directly.", true)]
    public AssetDocumentViewModel()
    {
        _vmFac = null!;
        _dialogSvc = null!;
        _pluginFuncs = null!;

        Workspace = new Workspace(new DummyDialogService(), new ConfigurationValues());
        LoadContainers = false;

        ClassIdToString = Enum
            .GetValues<AssetClassID>()
            .ToDictionary(enm => enm, enm => enm.ToString());

        Id = TOOL_TITLE.Replace(" ", "");
        Title = "资源列表";

        _setDataGridFilterDb = DebounceUtils.Debounce<string>((searchText) =>
        {
            CollectionView.Filter = SetDataGridFilter(searchText);
        }, 300);
    }

    public AssetDocumentViewModel(Workspace workspace, bool loadContainers,
        ViewModelFactory vmFac, IDialogService dialogSvc, IUavPluginFunctions pluginFuncs)
    {
        _vmFac = vmFac;
        _dialogSvc = dialogSvc;
        _pluginFuncs = pluginFuncs;

        Workspace = workspace;
        LoadContainers = loadContainers;
        ClassIdToString = Enum
            .GetValues<AssetClassID>()
            .ToDictionary(enm => enm, enm => enm.ToString());

        Id = TOOL_TITLE.Replace(" ", "");
        Title = "资源列表";

        _setDataGridFilterDb = DebounceUtils.Debounce<string>((searchText) =>
        {
            CollectionView.Filter = SetDataGridFilter(searchText);
        }, 300);

        WeakReferenceMessenger.Default.Register<WorkspaceClosingMessage>(this, (r, h) => _ = OnWorkspaceClosing(r, h));
    }

    partial void OnSearchTextChanged(string value) => _setDataGridFilterDb(value);

    private Func<object, bool> SetDataGridFilter(string searchText)
    {
        var strCmp = IsSearchCaseSensitive
            ? StringComparison.Ordinal
            : StringComparison.OrdinalIgnoreCase;

        Regex? searchRegex;
        try
        {
            searchRegex = SearchKind == AssetTextSearchKind.RegexSearch
                ? new Regex(searchText, IsSearchCaseSensitive
                    ? RegexOptions.None
                    : RegexOptions.IgnoreCase)
                : null;
        }
        catch
        {
            // skip invalid regex
            searchRegex = null;
        }

        if (_filterTypesFiltered is null || _filterTypesFiltered.Count == 0)
        {
            // don't need to filter on types, use simpler branch

            if (string.IsNullOrEmpty(searchText))
                return a => true;

            if (searchRegex is not null)
            {
                // simple + regex
                return o =>
                {
                    if (o is not AssetInst a)
                        return false;

                    if (searchRegex.IsMatch(a.DisplayName))
                        return true;

                    if (ClassIdToString.TryGetValue(a.Type, out string? classIdName) && searchRegex.IsMatch(classIdName))
                        return true;

                    if (searchRegex.IsMatch(a.PathId.ToString()))
                        return true;

                    return false;
                };
            }
            else
            {
                // simple + no regex
                return o =>
                {
                    if (o is not AssetInst a)
                        return false;

                    if (a.DisplayName.Contains(searchText, strCmp))
                        return true;

                    if (ClassIdToString.TryGetValue(a.Type, out string? classIdName) && classIdName == searchText)
                        return true;

                    if (a.PathId.ToString().Contains(searchText, strCmp))
                        return true;

                    return false;
                };
            }
        }
        else
        {
            // need to filter on types

            // allocate one object and overwrite its fields
            var baseTypeEntry = new TypeFilterTypeEntry
            {
                DisplayText = string.Empty,
                TypeId = 0,
                ScriptRef = null
            };

            if (searchRegex is not null)
            {
                // type + regex
                return o =>
                {
                    if (o is not AssetInst a)
                        return false;

                    // require a match on name / class id / path id first
                    if (!searchRegex.IsMatch(a.DisplayName))
                    {
                        if (!(ClassIdToString.TryGetValue(a.Type, out string? classIdName) && searchRegex.IsMatch(classIdName))
                            && !searchRegex.IsMatch(a.PathId.ToString()))
                        {
                            return false;
                        }
                    }

                    return DoesTypeFilterPass(a, baseTypeEntry);
                };
            }
            else
            {
                // type + no regex
                return o =>
                {
                    if (o is not AssetInst a)
                        return false;

                    // require a match on name / class id / path id first
                    if (!a.DisplayName.Contains(searchText, strCmp))
                    {
                        if (!(ClassIdToString.TryGetValue(a.Type, out string? classIdName) && classIdName == searchText)
                            && !a.PathId.ToString().Contains(searchText, strCmp))
                        {
                            return false;
                        }
                    }

                    return DoesTypeFilterPass(a, baseTypeEntry);
                };
            }
        }
    }

    private bool DoesTypeFilterPass(AssetInst assetInst, TypeFilterTypeEntry baseTypeEntry)
    {
        var scriptIndex = assetInst.GetScriptIndex(assetInst.FileInstance.file);

        baseTypeEntry.TypeId = assetInst.TypeId;
        if (baseTypeEntry.TypeId < 0)
        {
            baseTypeEntry.TypeId = (int)AssetClassID.MonoBehaviour;
        }

        if (scriptIndex != ushort.MaxValue)
        {
            var typeList = _typeRefLookup[assetInst.FileInstance];

            // just in case, let's check the bounds here
            if (scriptIndex < typeList.Length)
                baseTypeEntry.ScriptRef = typeList[scriptIndex];
            else
                baseTypeEntry.ScriptRef = null;
        }
        else
        {
            baseTypeEntry.ScriptRef = null;
        }

        return _filterTypesFiltered.Contains(baseTypeEntry);
    }

    public async Task Load(List<AssetsFileInstance> fileInsts)
    {
        if (Workspace == null)
            return;

        _disposableLastList?.Dispose();

        var sourceList = new SourceList<RangeObservableCollection<AssetFileInfo>>();

        _loadCtSrc?.Cancel();
        _loadCtSrc = new CancellationTokenSource();
        var loadCt = _loadCtSrc.Token;
        IsBusy = true;
        try
        {
            await Task.Run(() =>
            {
                var contToolMan = new ContainerToolManager(Workspace);
                foreach (var fileInst in fileInsts)
                {
                    if (loadCt.IsCancellationRequested)
                        loadCt.ThrowIfCancellationRequested();

                    var infosObsCol = (RangeObservableCollection<AssetFileInfo>)fileInst.file.Metadata.AssetInfos;
                    sourceList.Add(infosObsCol);

                    if (LoadContainers)
                        LoadContainersIntoInfos(fileInst, infosObsCol, contToolMan);
                }
            }, loadCt);

            var observableList = sourceList
                .Connect()
                .MergeMany(e => e.ToObservableChangeSet())
                .Transform(a => (AssetInst)a);

            _disposableLastList = observableList.Bind(out var items).Subscribe();
            Items = items;
            FileInsts = fileInsts;

            _filterTypes = null;
            _filterTypesFiltered = [];
            _typeRefLookup = [];

            CollectionView = new DataGridCollectionView(Items);
            CollectionView.Filter = SetDataGridFilter(SearchText);
        }
        catch (OperationCanceledException)
        {
            sourceList.Clear();
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void LoadContainersIntoInfos(
        AssetsFileInstance fileInst, IList<AssetFileInfo> fileInfos, ContainerToolManager contToolMan)
    {
        if (!contToolMan.TryGetContainerTool(fileInst, out var contTool))
            return;

        foreach (var assetInf in fileInfos)
        {
            var assetPtr = new AssetPPtr(fileInst.path, assetInf.PathId);
            var path = contTool.GetContainerPath(assetPtr);
            if (path is not null && assetInf is AssetInst asset)
            {
                asset.DisplayContainer = path;
            }
        }
    }

    public async void ViewScene()
    {
        if (SelectedItems.Count >= 1)
        {
            var asset = SelectedItems.First();

            // select gameobject if this is a component
            if (asset.Type != AssetClassID.GameObject)
            {
                var assetBf = Workspace.GetBaseField(asset);
                if (assetBf is null)
                {
                    await _dialogSvc.ShowMessageBox("读取错误", "无法反序列化资源，组件字段检查失败。");
                    return;
                }

                var assetBfGoPtr = assetBf["m_GameObject"];
                if (assetBfGoPtr.IsDummy)
                {
                    await _dialogSvc.ShowMessageBox("请选择游戏对象或组件", "请选择游戏对象或其组件。");
                    return;
                }

                asset = Workspace.GetAssetInst(asset.FileInstance, assetBfGoPtr);
                if (asset is null)
                {
                    await _dialogSvc.ShowMessageBox("无效的游戏对象引用", "找不到组件所属的游戏对象，请检查依赖是否已加载。");
                    return;
                }
            }

            WeakReferenceMessenger.Default.Send(new RequestSceneViewMessage(asset));
        }
    }

    [RelayCommand]
    public async Task Import()
    {
        if (SelectedItems.Count > 1)
        {
            await ImportBatch(SelectedItems.ToList());
        }
        else if (SelectedItems.Count == 1)
        {
            await ImportSingle(SelectedItems.First());
        }
    }

    public async Task ImportBatch(List<AssetInst> assets)
    {
        var storageProvider = StorageService.GetStorageProvider();
        if (storageProvider is null)
            return;

        var result = await storageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "选择导入文件夹",
            AllowMultiple = false
        });

        var folders = FileDialogUtils.GetOpenFolderDialogFolders(result);
        if (folders == null || folders.Length != 1)
            return;

        var exts = new List<string> { "json", "txt", "dat" };

        var batchInfos = await _dialogSvc.ShowDialog(new BatchImportViewModel(Workspace, assets, folders[0], exts));
        if (batchInfos == null)
            return;

        var fileNamesToDirty = new HashSet<string>();

        try
        {
            IsBusy = true;

            await Task.Run(async () =>
            {
                foreach (var batchInfo in batchInfos)
                {
                    var selectedFilePath = batchInfo.ImportFile;
                    if (selectedFilePath == null) continue;

                    var selectedAsset = batchInfo.Asset;
                    var selectedInst = selectedAsset.FileInstance;

                    Workspace.CheckAndSetMonoTempGenerators(selectedInst, selectedAsset);

                    using FileStream fs = File.OpenRead(selectedFilePath);
                    var importer = new AssetImport(fs, Workspace.Manager.GetRefTypeManager(selectedInst));

                    byte[]? data;
                    string? exceptionMessage;

                    if (selectedFilePath.EndsWith(".json"))
                    {
                        var tempField = Workspace.GetTemplateField(selectedAsset);
                        data = importer.ImportJsonAsset(tempField, out exceptionMessage);
                    }
                    else if (selectedFilePath.EndsWith(".txt"))
                    {
                        data = importer.ImportTextAsset(out exceptionMessage);
                    }
                    else
                    {
                        exceptionMessage = string.Empty;
                        data = importer.ImportRawAsset();
                    }

                    if (data == null)
                    {
                        await Dispatcher.UIThread.InvokeAsync(async () =>
                        {
                            await _dialogSvc.ShowMessageBox("解析错误",
                                $"文件 {Path.GetFileName(selectedFilePath)} 出错。\n{exceptionMessage}");
                        });
                        continue;
                    }

                    selectedAsset.UpdateAssetDataAndRow(Workspace, data);

                    lock (fileNamesToDirty)
                    {
                        fileNamesToDirty.Add(selectedAsset.FileInstance.name);
                    }
                }
            });
        }
        catch (Exception ex)
        {
            await _dialogSvc.ShowMessageBox("导入失败", "发生错误：" + ex.Message);
        }
        finally
        {
            foreach (var fileName in fileNamesToDirty)
            {
                if (Workspace.TryGetItem(fileName, out var fileToDirty))
                {
                    Workspace.Dirty(fileToDirty);
                }
            }
            IsBusy = false;
        }
    }

    public async Task ImportSingle(AssetInst asset)
    {
        var storageProvider = StorageService.GetStorageProvider();
        if (storageProvider is null)
            return;

        var result = await storageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "选择导入文件",
            AllowMultiple = false,
            FileTypeFilter = new[]
            {
                new FilePickerFileType("UABEA JSON 转储 (*.json)") { Patterns = new[] { "*.json" } },
                new FilePickerFileType("UABE 文本转储 (*.txt)") { Patterns = new[] { "*.txt" } },
                new FilePickerFileType("原始二进制 (*.dat)") { Patterns = new[] { "*.dat" } },
                new FilePickerFileType("所有文件 (*.*)") { Patterns = new[] { "*" } },
            },
        });

        var files = FileDialogUtils.GetOpenFileDialogFiles(result);
        if (files == null || files.Length == 0)
            return;

        var file = files[0];

        try
        {
            IsBusy = true;

            await Task.Run(async () =>
            {
                Workspace.CheckAndSetMonoTempGenerators(asset.FileInstance, asset);

                using var fs = File.OpenRead(file);
                var importer = new AssetImport(fs, Workspace.Manager.GetRefTypeManager(asset.FileInstance));

                byte[]? data = null;
                string? exception = null;

                if (file.EndsWith(".json"))
                {
                    var baseField = Workspace.GetTemplateField(asset);
                    data = importer.ImportJsonAsset(baseField, out exception);
                }
                else if (file.EndsWith(".txt"))
                {
                    data = importer.ImportTextAsset(out exception);
                }
                else
                {
                    data = importer.ImportRawAsset();
                }

                if (data != null)
                {
                    asset.UpdateAssetDataAndRow(Workspace, data);

                    await Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        if (Workspace.TryGetItem(asset.FileInstance.name, out var fileToDirty))
                            Workspace.Dirty(fileToDirty);
                    });
                }
                else if (exception != null)
                {
                    await Dispatcher.UIThread.InvokeAsync(async () =>
                    {
                        await _dialogSvc.ShowMessageBox("导入失败", exception);
                    });
                }
            });
        }
        catch (Exception ex)
        {
            await _dialogSvc.ShowMessageBox("导入失败", ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public async Task Export()
    {
        var storageProvider = StorageService.GetStorageProvider();
        if (storageProvider is null)
        {
            return;
        }

        var maxNameLen = Workspace.ConfigSettings.ExportNameLength;
        var exportJustNames = Workspace.ConfigSettings.ExportImportJustNames;
        var filesToWrite = new List<(AssetInst Asset, string Path)>();

        if (SelectedItems.Count > 1)
        {
            var exportType = await _dialogSvc.ShowDialog(new SelectDumpViewModel(true));
            if (exportType == null)
            {
                return;
            }

            // needed to workaround bug on windows where two windows
            // opening back to back can cause the window to freeze.
            await Task.Yield();

            var exportExt = exportType switch
            {
                SelectedDumpType.JsonDump => ".json",
                SelectedDumpType.TxtDump => ".txt",
                SelectedDumpType.RawDump => ".dat",
                _ => ".dat"
            };

            var result = await storageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = "选择导出文件夹",
                AllowMultiple = false
            });

            var folders = FileDialogUtils.GetOpenFolderDialogFolders(result);
            if (folders.Length == 0)
            {
                return;
            }

            var folder = folders[0];
            foreach (var asset in SelectedItems)
            {
                var exportFileName = AssetNamer.GetAssetFileName(Workspace, asset, exportExt, maxNameLen, exportJustNames);
                var exportFilePath = Path.Combine(folder, exportFileName);
                filesToWrite.Add((asset, exportFilePath));
            }
        }
        else if (SelectedItems.Count == 1)
        {
            var asset = SelectedItems.First();
            var exportFileName = AssetNamer.GetAssetFileName(Workspace, asset, string.Empty, maxNameLen, exportJustNames);

            var result = await storageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "选择导出文件",
                FileTypeChoices = new[]
                {
                    new FilePickerFileType("UABEA JSON 转储 (*.json)") { Patterns = new[] { "*.json" } },
                    new FilePickerFileType("UABE 文本转储 (*.txt)") { Patterns = new[] { "*.txt" } },
                    new FilePickerFileType("原始二进制 (*.dat)") { Patterns = new[] { "*.dat" } }
                },
                DefaultExtension = "json",
                SuggestedFileName = exportFileName
            });

            var file = FileDialogUtils.GetSaveFileDialogFile(result);
            if (file == null)
            {
                return;
            }

            filesToWrite.Add((asset, file));
        }

        if (filesToWrite.Count == 0)
        {
            return;
        }

        try
        {
            IsBusy = true;
            await Task.Run(() =>
            {
                foreach (var (asset, file) in filesToWrite)
                {
                    using var fs = File.Open(file, FileMode.Create, FileAccess.Write, FileShare.None);
                    var exporter = new AssetExport(fs);

                    if (file.EndsWith(".json") || file.EndsWith(".txt"))
                    {
                        var baseField = Workspace.GetBaseField(asset);
                        if (baseField == null)
                        {
                            byte[] failMsg = Encoding.UTF8.GetBytes("资源反序列化失败。");
                            fs.Write(failMsg, 0, failMsg.Length);
                        }
                        else
                        {
                            try
                            {
                                if (file.EndsWith(".json"))
                                    exporter.DumpJsonAsset(baseField);
                                else
                                    exporter.DumpTextAsset(baseField);
                            }
                            catch (Exception ex)
                            {
                                throw new Exception($"Dump failed with \"{ex.Message}\" on {asset.FileName}/{asset.PathId}");
                            }
                        }
                    }
                    else if (file.EndsWith(".dat"))
                    {
                        if (asset.IsReplacerPreviewable)
                        {
                            var previewStream = asset.Replacer.GetPreviewStream();
                            var previewReader = new AssetsFileReader(previewStream);
                            lock (previewStream)
                            {
                                exporter.DumpRawAsset(previewReader, 0, (uint)previewStream.Length);
                            }
                        }
                        else
                        {
                            lock (asset.FileInstance.LockReader)
                            {
                                exporter.DumpRawAsset(asset.FileReader, asset.AbsoluteByteStart, asset.ByteSize);
                            }
                        }
                    }
                }
            });
        }
        catch (Exception ex)
        {
            await _dialogSvc.ShowMessageBox("导出失败", ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    public void ShowPlugins()
    {
        if (SelectedItems.Count == 0)
        {
            PluginsItems.Clear();
            PluginsItems.Add(new PluginItemInfo("未选择资源", null, this, _pluginFuncs));
            return;
        }

        var pluginTypes = UavPluginMode.Export | UavPluginMode.Import;
        var pluginsList = Workspace.Plugins.GetOptionsThatSupport(Workspace, SelectedItems, pluginTypes);
        if (pluginsList == null)
        {
            return;
        }

        if (pluginsList.Count == 0)
        {
            PluginsItems.Clear();
            PluginsItems.Add(new PluginItemInfo("没有可用插件", null, this, _pluginFuncs));
        }
        else
        {
            PluginsItems.Clear();
            foreach (var plugin in pluginsList)
            {
                PluginsItems.Add(new PluginItemInfo(plugin.Option.Name, plugin.Option, this, _pluginFuncs));
            }
        }

        ShowPluginsContextMenuAction?.Invoke();
    }

    public async void ShowReferencesDialog()
    {
        if (SelectedItems.Count < 1)
        {
            return;
        }

        await _dialogSvc.ShowMessageBox("暂未实现", "此功能暂未实现。");
        //_dialogSvc.Show(_vmFac.AssetReferences(Workspace, SelectedItems[0]));
    }

    public void EditDump()
    {
        if (SelectedItems.Count > 0)
        {
            WeakReferenceMessenger.Default.Send(new RequestEditAssetMessage(SelectedItems[^1]));
        }
    }

    public async void CopyPhysics()
    {
        try
        {
            Workspace.CopiedPhysics = null;
            if (SelectedItems.Count != 1) throw new InvalidDataException("请选择一个游戏对象或其组件作为根节点。");
            var tree = new PhysicsTree(Workspace, SelectedItems[0]);
            Workspace.CopiedPhysics = tree;
            await _dialogSvc.ShowMessageBox("已复制物理子树", tree.Summary + "\n请选择目标父物体，点击“挂接物理”。");
        }
        catch (Exception ex) { await _dialogSvc.ShowMessageBox("无法复制物理子树", ex.Message); }
    }

    public async void PastePhysics()
    {
        try
        {
            var tree = Workspace.CopiedPhysics ?? throw new InvalidDataException("请先复制物理子树。");
            if (SelectedItems.Count != 1) throw new InvalidDataException("请选择一个目标父物体或它的组件。");
            var target = SelectedItems[0];
            var result = await _dialogSvc.ShowMessageBox("挂接到 " + target.DisplayName,
                tree.Summary + "\n同名节点自动改名。关节缺少父刚体时会添加运动学刚体。不会修改蒙皮、脚本或 XML。是否继续？", MessageBoxType.YesNo);
            if (result != MessageBoxResult.Yes) return;
            int count = tree.Attach(Workspace, target);
            await _dialogSvc.ShowMessageBox("挂接完成", $"新增 {count} 个对象。请另存并重新打开以检查层级。");
        }
        catch (Exception ex) { await _dialogSvc.ShowMessageBox("无法挂接物理子树", ex.Message); }
    }

    public async void AddAsset()
    {
        var result = await _dialogSvc.ShowDialog(_vmFac.AddAsset(Workspace, FileInsts));
        if (result == null)
        {
            return;
        }

        var baseInfo = AssetFileInfo.Create(
            result.File.file, result.PathId, result.TypeId, result.ScriptIndex,
            Workspace.ReaderFor(result.File).ClassDatabase, false
        );
        var info = new AssetInst(result.File, baseInfo);
        var baseField = ValueBuilder.DefaultValueFieldFromTemplate(result.TempField);

        result.File.file.Metadata.AddAssetInfo(info);
        info.UpdateAssetDataAndRow(Workspace, baseField);
    }

    public async void RemoveAsset()
    {
        if (SelectedItems.Count == 0)
            return;

        var singPlurStr = SelectedItems.Count > 1
            ? "这些资源"
            : "该资源";

        var dialogRes = await _dialogSvc.ShowMessageBox(
            "移除资源",
            $"要移除{singPlurStr}吗？其他资源中指向它们的引用不会自动修复。",
            MessageBoxType.YesNo
        );
        if (dialogRes == MessageBoxResult.No)
            return;

        var modifiedFileInsts = new HashSet<AssetsFileInstance>();
        foreach (var selectedItem in SelectedItems)
        {
            var assetFileInst = selectedItem.FileInstance;
            assetFileInst.file.Metadata.RemoveAssetInfo(selectedItem);
            modifiedFileInsts.Add(assetFileInst);
        }

        foreach (var modifiedFileInst in modifiedFileInsts)
        {
            var wsItem = Workspace.FindWorkspaceItemByInstance(modifiedFileInst);
            if (wsItem is not null)
            {
                Workspace.Dirty(wsItem);
            }
        }
    }

    public async void SetTypeFilter()
    {

        // if not generated already, find all unique types to filter on
        _filterTypes ??= SelectTypeFilterViewModel.MakeTypeFilterTypes(Workspace, Items);

        var result = await _dialogSvc.ShowDialog(new SelectTypeFilterViewModel(_filterTypes));
        if (result == null)
            return;

        // set filtered list
        _filterTypesFiltered = result.ToHashSet();

        // also generate a list of file instance + script index -> actual script for quick lookup
        if (_typeRefLookup.Count == 0)
        {
            foreach (var fileInst in FileInsts)
            {
                var scriptTypes = fileInst.file.Metadata.ScriptTypes;
                var scriptRefArray = new AssetTypeReference?[scriptTypes.Count];

                for (int i = 0; i < scriptTypes.Count; i++)
                {
                    AssetTypeReference typeRef = AssetHelper.GetAssetsFileScriptInfo(Workspace.Manager, fileInst, i);
                    if (typeRef == null)
                    {
                        scriptRefArray[i] = null;
                        continue;
                    }

                    scriptRefArray[i] = typeRef;
                }

                _typeRefLookup[fileInst] = scriptRefArray;
            }
        }

        // reload filter
        CollectionView.Filter = SetDataGridFilter(SearchText);
    }

    public void SetSelectedItems(List<AssetInst> assets)
    {
        SetSelectedItemsAction?.Invoke(assets);
    }

    public void OnAssetOpened(List<AssetInst> assets)
    {
        if (assets.Count > 0)
        {
            WeakReferenceMessenger.Default.Send(new AssetsSelectedMessage([assets[0]]));
        }

        SelectedItems = assets;
    }

    public void ResendSelectedAssetsSelected()
    {
        if (SelectedItems.Count > 0)
        {
            WeakReferenceMessenger.Default.Send(new AssetsSelectedMessage([SelectedItems[0]]));
        }
    }

    public void CreateContextMenu()
    {
        ContextMenuItems.Clear();
        if (SelectedItems.Count == 0)
            return;

        var selected = SelectedItems;
        var first = selected[0];

        ContextMenuItems.Add(new MenuOptionViewModel("编辑数据",
            new RelayCommand(EditDump), null, ApplicationExtensions.GetIconPath("action-view-info.png")));

        ContextMenuItems.Add(new MenuOptionViewModel("对该资源的引用",
            new RelayCommand(ShowReferencesDialog, () => selected.Count == 1)));

        ContextMenuItems.Add(new MenuOptionViewModel("-"));

        var pluginsMenu = new MenuOptionViewModel("插件", null, null, ApplicationExtensions.GetIconPath("action-plugins.png"))
        {
            Items = new ObservableCollection<MenuOptionViewModel>()
        };

        var pluginTypes = UavPluginMode.Export | UavPluginMode.Import;
        var pluginsList = Workspace.Plugins.GetOptionsThatSupport(Workspace, SelectedItems, pluginTypes);

        if (pluginsList != null && pluginsList.Count > 0)
        {
            foreach (var plugin in pluginsList)
            {
                pluginsMenu.Items.Add(new MenuOptionViewModel(
                    plugin.Option.Name,
                    new RelayCommand(() => plugin.Option.Execute(Workspace, _pluginFuncs, pluginTypes, SelectedItems))
                ));
            }
        }
        else
        {
            var disabledItem = new MenuOptionViewModel("没有可用插件");
            pluginsMenu.Items.Add(disabledItem);
        }
        ContextMenuItems.Add(pluginsMenu);
        ContextMenuItems.Add(new MenuOptionViewModel("-"));

        var copyMenu = new MenuOptionViewModel("复制");
        copyMenu.Items = new ObservableCollection<MenuOptionViewModel>
        {
            new MenuOptionViewModel("名称", new AsyncRelayCommand(() => ApplicationExtensions.CopyToClipboard(first.DisplayName))),
            new MenuOptionViewModel("路径 ID", new AsyncRelayCommand(() => ApplicationExtensions.CopyToClipboard(first.PathId.ToString())))
        };
        ContextMenuItems.Add(copyMenu);

        ContextMenuItems.Add(new MenuOptionViewModel("移除",
            new RelayCommand(RemoveAsset), null, ApplicationExtensions.GetIconPath("action-remove-asset.png")));
    }

    private async Task OnWorkspaceClosing(object recipient, WorkspaceClosingMessage message)
    {
        await Load([]);
    }
}

public enum AssetTextSearchKind
{
    PlainSearch,
    RegexSearch
}