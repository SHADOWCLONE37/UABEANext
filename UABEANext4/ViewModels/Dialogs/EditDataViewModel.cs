using AssetsTools.NET;
using AvaloniaEdit.Document;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using UABEANext4.Interfaces;
using UABEANext4.Logic.Dialogs;
using UABEANext4.Logic.ImportExport;

namespace UABEANext4.ViewModels.Dialogs;

public partial class EditDataViewModel : ViewModelBase, IDialogAware<byte[]?>
{
    [ObservableProperty]
    private TextDocument? _document;
    [ObservableProperty]
    private bool _isBusy;

    private readonly AssetTypeValueField _baseField;
    private readonly RefTypeManager _refMan;

    public string Title => "编辑数据";
    public int Width => 700;
    public int Height => 550;
    public bool IsModal => false;

    public event Action<byte[]?>? RequestClose;

    private readonly IDialogService _dialogSvc;

    [Obsolete("This constructor is for the designer only and should not be used directly.", true)]
    public EditDataViewModel()
    {
        _dialogSvc = null!;

        _document = new TextDocument();
        _baseField = new AssetTypeValueField();
        _refMan = new RefTypeManager();
    }

    public EditDataViewModel(AssetTypeValueField baseField, RefTypeManager refMan,
        IDialogService dialogSvc)
    {
        _dialogSvc = dialogSvc;

        _document = new TextDocument();
        _baseField = baseField;
        _refMan = refMan;
        _ = LoadDocumentAsync();
    }

    private async Task LoadDocumentAsync()
    {
        IsBusy = true;
        try
        {
            var jsonText = await Task.Run(() =>
            {
                using var ms = new MemoryStream();
                var exporter = new AssetExport(ms);
                exporter.DumpJsonAsset(_baseField);
                return Encoding.UTF8.GetString(ms.ToArray());
            });

            Document = new TextDocument(jsonText);
        }
        catch (Exception ex)
        {
            await _dialogSvc.ShowMessageBox("错误", "导出资源失败：" + ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public async Task BtnOk_Click()
    {
        if (Document == null || IsBusy)
            return;

        IsBusy = true;
        try
        {
            var text = Document.Text;

            var (data, error) = await Task.Run(() =>
            {
                using var ms = new MemoryStream(Encoding.UTF8.GetBytes(text));
                var importer = new AssetImport(ms, _refMan);
                var result = importer.ImportJsonAsset(_baseField.TemplateField, out string? exceptionMessage);
                return (result, exceptionMessage);
            });

            if (data == null)
            {
                await _dialogSvc.ShowMessageBox("编译错误", "导入时出现问题。\n" + error);
                return;
            }

            RequestClose?.Invoke(data);
        }
        catch (Exception ex)
        {
            await _dialogSvc.ShowMessageBox("错误", "发生意外错误：" + ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public void BtnCancel_Click()
    {
        RequestClose?.Invoke(null);
    }
}
