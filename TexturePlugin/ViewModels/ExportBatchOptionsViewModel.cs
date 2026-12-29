using AssetsTools.NET.Texture;
using CommunityToolkit.Mvvm.ComponentModel;
using UABEANext4.Interfaces;
using UABEANext4.ViewModels;

namespace TexturePlugin.ViewModels;
public partial class ExportBatchOptionsViewModel : ViewModelBase, IDialogAware<ExportBatchOptionsResult?>
{
    [ObservableProperty]
    public ImageExportType _selectedExportType = ImageExportType.Png;
    [ObservableProperty]
    public int _quality = 100;

    public List<string> DropdownItems { get; } =
    [
        "BMP（含透明通道，无压缩，无损）",
        "PNG（含透明通道，无损压缩）",
        "JPG（无透明通道，有损压缩）",
        "TGA（含透明通道，无损压缩）"
    ];

    public string Title => "批量导出贴图";
    public int Width => 400;
    public int Height => 180;
    public bool IsModal => false;

    public event Action<ExportBatchOptionsResult?>? RequestClose;

    public void BtnOk_Click()
    {
        RequestClose?.Invoke(new ExportBatchOptionsResult(SelectedExportType, Quality));
    }

    public void BtnCancel_Click()
    {
        RequestClose?.Invoke(null);
    }
}

public readonly struct ExportBatchOptionsResult
{
    public ImageExportType ImageType { get; }
    public int Quality { get; }

    public readonly string Extension => ImageType switch
    {
        ImageExportType.Bmp => ".bmp",
        ImageExportType.Png => ".png",
        ImageExportType.Jpg => ".jpg",
        ImageExportType.Tga => ".tga",
        _ => throw new ArgumentOutOfRangeException(nameof(ImageType))
    };

    public ExportBatchOptionsResult(ImageExportType imageType, int quality)
    {
        ImageType = imageType;
        Quality = quality;
    }
}
