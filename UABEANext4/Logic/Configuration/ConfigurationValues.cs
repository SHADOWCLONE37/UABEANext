using CommunityToolkit.Mvvm.ComponentModel;
using System;

namespace UABEANext4.Logic.Configuration;

public partial class ConfigurationValues : ObservableObject
{
    [ObservableProperty]
    [property: ConfigTitle("主题")]
    [property: ConfigDesc("设置界面主题。")]
    private ConfigurationThemeType _themeType = ConfigurationThemeType.Auto;

    [ObservableProperty]
    [property: ConfigTitle("优先使用 Managed")]
    [property: ConfigDesc("存在 Managed 文件夹时优先使用，跳过 CPP2IL。")]
    private bool _useManagedOverIl2cpp = false;

    [ObservableProperty]
    [property: ConfigTitle("列表名称长度限制")]
    [property: ConfigDesc("资源列表中显示的最大名称长度。")]
    [property: ConfigRange(0, int.MaxValue)]
    private int _listingNameLength = 300;

    [ObservableProperty]
    [property: ConfigTitle("压缩保存")]
    [property: ConfigDesc("覆盖保存时沿用原资源包的压缩格式。")]
    private bool _compressBundlesOnSave = false;

    [ObservableProperty]
    [property: ConfigTitle("导出文件名长度限制")]
    [property: ConfigDesc("导出时允许的最大资源名称长度。")]
    [property: ConfigRange(0, int.MaxValue)]
    private int _exportNameLength = 150;

    [ObservableProperty]
    [property: ConfigTitle("导入导出使用简短文件名")]
    [property: ConfigDesc("文件名只保留资源名称，省略源文件和路径 ID。\n同名资源可能产生冲突。")]
    private bool _exportImportJustNames = false;

    [ObservableProperty]
    [property: ConfigTitle("加载容器路径")]
    [property: ConfigDesc("打开大量资源时，读取容器路径可能耗时较长。")]
    private bool _loadContainerPaths = true;

    [ObservableProperty]
    [property: ConfigTitle("完全裁剪精灵")]
    [property: ConfigDesc("勾选后裁掉精灵边缘留白，取消勾选则保留原画布。")]
    private bool _fullCropSprites = true;
}

[AttributeUsage(AttributeTargets.Property)]
public class ConfigTitle(string title) : Attribute
{
    public string Title { get; } = title;
}

[AttributeUsage(AttributeTargets.Property)]
public class ConfigDesc(string description) : Attribute
{
    public string Description { get; } = description;
}

[AttributeUsage(AttributeTargets.Property)]
public class ConfigRange(int min, int max) : Attribute
{
    public int Minimum { get; } = min;
    public int Maximum { get; } = max;
}
