using AssetsTools.NET.Extra;
using CommunityToolkit.Mvvm.ComponentModel;
using System;
using System.Collections.Generic;
using System.Linq;
using UABEANext4.AssetWorkspace;
using UABEANext4.Interfaces;
using UABEANext4.Logic.AssetInfo;
using UABEANext4.Logic.Configuration;
using UABEANext4.Logic.Dialogs;

namespace UABEANext4.ViewModels.Dialogs;

public partial class AssetInfoViewModel : ViewModelBase, IDialogAware
{
    public List<WorkspaceItem> Items { get; }

    private WorkspaceItem? _selectedItem;
    public WorkspaceItem? SelectedItem
    {
        get => _selectedItem;
        set
        {
            _selectedItem = value;

            if (_selectedItem is not { Object: AssetsFileInstance inst })
            {
                GeneralInfo = null;
                TypeTreeInfo = null;
                ExternalsInfo = null;
                ScriptsInfo = null;
                return;
            }

            var info = new GeneralInfo(inst);
            if (info.EngineVersion.StartsWith("0.0.0"))
                info.EngineVersion += $"（解析版本 {_workspace.ReaderFor(inst).ClassDatabase?.Header.Version.ToString() ?? "未选择"}）";
            GeneralInfo = info;
            TypeTreeInfo = new TypeTreeInfo(_workspace, inst);
            ExternalsInfo = new ExternalInfo(_workspace, inst, _vmFac, _dialogSvc);
            ScriptsInfo = new ScriptInfo(_workspace, inst);
        }
    }

    [ObservableProperty]
    private GeneralInfo? _generalInfo;
    [ObservableProperty]
    private TypeTreeInfo? _typeTreeInfo;
    [ObservableProperty]
    private ExternalInfo? _externalsInfo;
    [ObservableProperty]
    private ScriptInfo? _scriptsInfo;

    private readonly Workspace _workspace;

    private readonly ViewModelFactory _vmFac;
    private readonly IDialogService _dialogSvc;

    public async void ChooseVersion()
    {
        var item = SelectedItem;
        if (item?.Object is not AssetsFileInstance file) return;
        if (!file.file.Metadata.UnityVersion.StartsWith("0.0.0"))
        {
            await _dialogSvc.ShowMessageBox("引擎版本", "此文件保留了原始版本号，当前使用文件自带版本。");
            return;
        }
        var input = await _dialogSvc.ShowDialog(new VersionSelectViewModel { FileLabel = file.name });
        if (input == null) return;
        _workspace.SelectVersion(file,input);
        SelectedItem = item;
    }

    public string Title => "资源信息";
    public int Width => 650;
    public int Height => 500;

    public bool IsModal => false;

    [Obsolete("This constructor is for the designer only and should not be used directly.", true)]
    public AssetInfoViewModel()
    {
        _vmFac = null!;
        _dialogSvc = null!;

        Items = [];

        _workspace = new Workspace(new DummyDialogService(), new ConfigurationValues());
    }

    public AssetInfoViewModel(Workspace workspace, IEnumerable<WorkspaceItem> items,
        ViewModelFactory vmFac, IDialogService dialogSvc)
    {
        _vmFac = vmFac;
        _dialogSvc = dialogSvc;

        Items = items.ToList();
        _workspace = workspace;
    }
}
