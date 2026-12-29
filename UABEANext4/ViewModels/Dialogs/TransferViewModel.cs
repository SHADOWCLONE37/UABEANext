using AssetsTools.NET.Extra;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using UABEANext4.AssetWorkspace;
using UABEANext4.Interfaces;
using UABEANext4.Logic.Dialogs;
using UABEANext4.Util;

namespace UABEANext4.ViewModels.Dialogs;

public sealed record TransferFile(AssetsFileInstance Instance, string Caption)
{
    public override string ToString() => Caption;
}

public partial class TransferRow(AssetInst asset) : ObservableObject
{
    public AssetInst Asset { get; }=asset;
    public string Label => Asset.DisplayName;
    public string Kind => Asset.Type.ToString();
    public long Id => Asset.PathId;
    [ObservableProperty] private bool _marked;
}

public partial class TransferPane : ObservableObject
{
    private List<TransferRow> rows=[];
    public List<TransferFile> Files {get;}
    public event Action? Changed;
    [ObservableProperty] private TransferFile? _file;
    [ObservableProperty] private TransferRow? _selection;
    [ObservableProperty] private string _search="";
    [ObservableProperty] private List<TransferRow> _visible=[];
    [ObservableProperty] private string _countLabel="";
    public TransferPane(List<TransferFile> files,int index)
    {
        Files=files;
        File=files[index];
    }
    public List<AssetInst> Selected()
    {
        var list=rows.Where(r=>r.Marked).Select(r=>r.Asset).ToList();
        if(list.Count==0 && Selection!=null) list.Add(Selection.Asset);
        return list;
    }
    public void ClearMarks()
    {
        foreach(var r in rows.Where(r=>r.Marked)) r.Marked=false;
    }
    partial void OnSelectionChanged(TransferRow? value) => Changed?.Invoke();
    partial void OnSearchChanged(string value) => Filter();
    partial void OnFileChanged(TransferFile? value)
    {
        Selection=null;
        rows=value?.Instance.file.AssetInfos.OfType<AssetInst>()
            .Where(a=>a.TypeId is 1 or 43 or 137 or 28 or 54 or 144)
            .OrderBy(a=>a.TypeId==1 ? 0 : a.TypeId).ThenBy(a=>a.DisplayName)
            .Select(a=>new TransferRow(a)).ToList() ?? [];
        foreach(var row in rows) row.PropertyChanged+=(_,_)=>{ Count(); Changed?.Invoke(); };
        Filter();
        Changed?.Invoke();
    }
    private void Count()
    {
        int marked=rows.Count(r=>r.Marked);
        CountLabel=$"显示 {Visible.Count} / {rows.Count}"+(marked>0?$"    已勾选 {marked}":"");
    }
    private void Filter()
    {
        Visible=rows.Where(r=>string.IsNullOrWhiteSpace(Search) ||
            $"{r.Label} {r.Kind} {r.Id}".Contains(Search.Trim(),StringComparison.OrdinalIgnoreCase)).ToList();
        if(Selection!=null && !Visible.Contains(Selection)) Selection=null;
        Count();
    }
}

public partial class TransferViewModel : ViewModelBase, IDialogAware<bool?>
{
    public string Title => "双栏移植";
    public int Width => 1080;
    public int Height => 680;
    public bool IsModal => false;
    public event Action<bool?>? RequestClose;
    public TransferPane Left {get;}
    public TransferPane Right {get;}
    private readonly Workspace ws;
    private Action? commit;
    private bool changed;
    [ObservableProperty] private bool _ready;
    [ObservableProperty] private bool _busy;
    [ObservableProperty] private bool _textures=true;
    [ObservableProperty] private bool _approximate;
    [ObservableProperty] private bool _physics;
    [ObservableProperty] private string _report="左侧选择源部件，右侧选择目标主体。移植 SFA 贴图时请同时打开匹配的 nonpbr 包。";
    public TransferViewModel(Workspace workspace)
    {
        ws=workspace;
        var files=WorkspaceItem.GetAssetsFileWorkspaceItems(ws.RootItemsSnapshot)
            .Select(i=>i.Object).OfType<AssetsFileInstance>()
            .Select(f=>new TransferFile(f,$"{ws.ReaderFor(f).ClassDatabase?.Header.Version.ToString() ?? "版本未知"}  ·  {f.parentBundle?.name ?? f.name}  /  {f.name}")).ToList();
        int source=files.FindIndex(f=>f.Instance.parentBundle?.name.EndsWith("-common")==true);
        if(source<0) source=0;
        int target=files.FindIndex(f=>f!=files[source] && f.Instance.parentBundle?.name.Contains("items-models")==true);
        Left=new(files,source);
        Right=new(files,target<0 ? (source==0?1:0) : target);
        Left.Changed+=Invalidate;
        Right.Changed+=Invalidate;
    }
    private void Invalidate()
    {
        commit=null;
        Ready=false;
        Report="选择已更新。点击「分析」查看依赖、版本与骨骼映射。";
    }
    partial void OnTexturesChanged(bool value)=>Invalidate();
    partial void OnApproximateChanged(bool value)=>Invalidate();
    partial void OnPhysicsChanged(bool value)=>Invalidate();
    public void Swap()
    {
        (Left.File,Right.File)=(Right.File,Left.File);
        (Left.Search,Right.Search)=(Right.Search,Left.Search);
    }
    public async void Analyze()
    {
        Invalidate();
        var source=Left.Selected();
        if(source.Count==0 || Right.Selection==null || Left.File==Right.File)
        {
            Report="请在不同文件中选择源和目标。左栏可勾选多个部件，未勾选时使用高亮行。";
            return;
        }
        var target=Right.Selection.Asset;
        Busy=true;
        Report="正在解析类型树、网格和资源引用…";
        try
        {
            if(Physics)
            {
                if(source.Count!=1) throw new InvalidDataException("请选择一个物理根节点。");
                var tree=await Task.Run(()=>new PhysicsTree(ws,source[0]));
                Report=tree.Summary+"\n将作为子物体挂接，缺少父刚体时自动创建运动学刚体。";
                commit=()=>tree.Attach(ws,target);
            }
            else
            {
                var plan=await Task.Run(()=>TransferPlan.Build(ws,source,target,Textures,Approximate));
                Report=plan.Report;
                commit=plan.Apply;
            }
            Report=$"{Left.File?.Caption} → {Right.File?.Caption}\n{string.Join(" + ",source.Select(s=>s.DisplayName))} → {target.DisplayName}\n"+Report;
            Ready=true;
        }
        catch(Exception ex) { Report="无法移植。"+ex.Message; }
        finally { Busy=false; }
    }
    public void Apply()
    {
        if(commit==null || Busy) return;
        try
        {
            commit();
            changed=true;
            Report="已应用到右侧工作区。请另存副本并重新打开检查。\n"+Report;
        }
        catch(Exception ex){ Report="移植失败。"+ex.Message; }
        finally { Ready=false; commit=null; }
    }
    public async void Export()
    {
        var provider=StorageService.GetStorageProvider();
        if(provider==null || Right.File==null) return;
        var root=ws.RootItemsSnapshot.FirstOrDefault(r=>r.Object==Right.File.Instance || r.Object==Right.File.Instance.parentBundle);
        if(root==null || !ws.UnsavedItems.Contains(root)) { Report="右侧文件没有待导出的修改。"; return; }
        try
        {
            var file=await provider.SaveFilePickerAsync(new FilePickerSaveOptions {Title="另存目标副本",SuggestedFileName=root.Name+".ported"});
            if(file?.TryGetLocalPath() is not string path) return;
            Busy=true;
            await Task.Run(()=>ws.ExportTransferCopy(root,path));
            Report="已另存副本。工作区修改仍保留。\n"+path;
        }
        catch(Exception ex) { Report="导出失败。"+ex.Message; }
        finally {Busy=false;}
    }
    public void Close() => RequestClose?.Invoke(changed);
}
