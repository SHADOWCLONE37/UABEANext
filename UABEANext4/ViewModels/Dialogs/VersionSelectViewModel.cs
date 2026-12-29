using CommunityToolkit.Mvvm.ComponentModel;
using System;
using UABEANext4.Interfaces;

namespace UABEANext4.ViewModels.Dialogs;

public partial class VersionSelectViewModel : ViewModelBase, IDialogAware<string?>
{
    [ObservableProperty]
    public string _version = AssetWorkspace.Workspace.Unity6;
    [ObservableProperty]
    public string _validation = "";
    public string FileLabel { get; init; } = "";
    public void UseLegacy() => RequestClose?.Invoke(AssetWorkspace.Workspace.Unity2022);
    public void UseModern() => RequestClose?.Invoke(AssetWorkspace.Workspace.Unity6);

    public string Title => "选择 Unity 版本";
    public int Width => 480;
    public int Height => 300;
    public bool IsModal => true;

    public event Action<string?>? RequestClose;

    public void BtnOk_Click()
    {
        if (System.Text.RegularExpressions.Regex.IsMatch(Version?.Trim() ?? "", @"^[1-9]\d{0,3}\.\d{1,3}\.\d{1,3}[abfpc]\d{1,3}$"))
            RequestClose?.Invoke(Version!.Trim());
        else
            Validation = "请使用完整版本号，例如 2022.3.1f1。";
    }

    public void BtnCancel_Click()
    {
        RequestClose?.Invoke(null);
    }
}
