using AssetsTools.NET;
using AssetsTools.NET.Extra;
using AssetsTools.NET.Texture;
using UABEANext4.AssetWorkspace;
using UABEANext4.Logic.Configuration;
using TexturePlugin.Helpers;

static void Check(bool ok, string detail) { if (!ok) throw new Exception(detail); }
var dir = Directory.CreateTempSubdirectory("UABEA-test-");
using var ws = new Workspace(null!, new ConfigurationValues());
try
{
    string file = Path.Combine(dir.FullName, "helmet");
    File.Copy(args[0], file);
    string path = Path.Combine(dir.FullName, "透明测试.tga");
    using (var tga = new BinaryWriter(File.Create(path)))
    {
        tga.Write(new byte[] {0,0,2,0,0,0,0,0,0,0,0,0,32,0,32,0,32,40});
        for(int y=0; y<32; y++)
        for(int x=0; x<32; x++)
            tga.Write(new byte[]{20, (byte)(y<16?220:20), 200, (byte)(x/8*85)});
    }

    WorkspaceItem Open() => ws.LoadBundle(File.Open(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite));
    var root = Open();
    AssetsFileInstance GetFile() => root.Children.Select(c=>c.Object).OfType<AssetsFileInstance>().Single();
    var inst = GetFile();
    var originalVersion = inst.file.Metadata.UnityVersion;
    Console.WriteLine($"版本 {originalVersion} => {ws.ReaderFor(inst).ClassDatabase?.Header.Version}");
    Check(Workspace.DetectVersion(inst.file,null)==Workspace.Unity6,"Unity 6");
    inst.file.Metadata.UnityVersion = "2019.4.1f1";
    Check(Workspace.DetectVersion(inst.file,null)=="2019.4.1f1","original");
    inst.file.Metadata.UnityVersion = originalVersion;
    inst.file.Metadata.TypeTreeEnabled = false;
    Check(Workspace.DetectVersion(inst.file,null)==null,"manual");
    inst.file.Metadata.TypeTreeEnabled = true;
    ws.SelectVersion(inst,Workspace.Unity2022);
    Check(ws.ReaderFor(inst).ClassDatabase.Header.Version.ToString()==Workspace.Unity2022,"2022");
    var types = inst.file.Metadata.TypeTreeTypes;
    inst.file.Metadata.TypeTreeTypes = new[] {28,43,54,137}.Select(id =>
        ClassDatabaseToTypeTree.Convert(ws.ReaderFor(inst).ClassDatabase,id)).ToList();
    Check(Workspace.DetectVersion(inst.file,null)==Workspace.Unity2022,"2022 type tree");
    inst.file.Metadata.TypeTreeTypes = types;
    ws.SelectVersion(inst,Workspace.Unity6);
    AssetInst Find(string name) => (AssetInst)GetFile().file.GetAssetsOfType(1)
        .Single(a=>ws.GetBaseField(GetFile(),a.PathId)!["m_Name"].AsString==name);
    var whole = new PhysicsTree(ws, Find("helm_agl_44_tie1"));
    var tail=Find("helm_agl_44_tie5");
    var tree = new PhysicsTree(ws,tail);
    Console.WriteLine(tree.Summary);
    Check(tree.Attach(ws,tail)==4,"attach");
    var texId = inst.file.GetAssetsOfType(28).First().PathId;
    AssetInst Asset() => (AssetInst)GetFile().file.GetAssetInfo(texId);
    for(int i=0;i<5;i++)
    {
        var asset = Asset();
        var field = TextureHelper.GetByteArrayTexture(ws,asset)!;
        var tex = TextureFile.ReadTextureFile(field);
        tex.m_TextureFormat = (int)TextureFormat.ETC2_RGBA8;
        int mips = i%2==0 ? 6 : 1;
        if (i==1)
        {
            var tga=File.ReadAllBytes(path);
            using var rle = new BinaryWriter(File.Create(path));
            tga[2]=10;
            rle.Write(tga,0,18);
            for(int j=18;j<tga.Length;j+=32)
            {
                rle.Write((byte)0x87);
                rle.Write(tga,j,4);
            }
        }
        TextureImport.Load(tex,path,mips);
        tex.WriteTo(field);
        asset.UpdateAssetDataAndRow(ws,field);
        Check((await ws.Save(root,i%2==1)).saved,"save");
        Check(ws.Manager.Files.Count==1 && inst.parentBundle.loadedAssetsFiles.Count==1 && Asset().FileInstance==inst,"leak");
        var read = TextureFile.ReadTextureFile(TextureHelper.GetByteArrayTexture(ws,Asset()));
        var pixels = read.DecodeTextureRaw(read.FillPictureData(inst),false);
        Console.WriteLine($"保存 {i+1} 层数 {read.m_MipCount} 字节 {read.pictureData.Length} 左下 {string.Join(",", pixels.Take(4))} 左上 {string.Join(",",pixels.Skip(31*128).Take(4))}");
        Check(read.m_MipCount==mips && read.m_StreamData.size==0,"mip/stream");

        for(int k=0;k<1024;k++)
        {
            int n=k*4;
            Check(Math.Abs(pixels[n+3]-k%32/8*85)<12,"alpha");
            Check(Math.Abs(pixels[n]-200)<30 && pixels[n+2]<55 && Math.Abs(pixels[n+1]-(k/32>=16?220:20))<35,"RGB orientation");
        }
    }
    ws.CloseAll();
    root=Open();
    var extra=Find("helm_agl_44_tie5_copy1");
    var orig=Find("helm_agl_44_tie5");
    long Component(AssetInst a,int n)=>ws.GetBaseField(a)!["m_Component.Array"][n]["component.m_PathID"].AsLong;
    Check(ws.GetBaseField(GetFile(),Component(extra,2))!["m_ConnectedBody.m_PathID"].AsLong==Component(orig,1),"joint");
    Check(ws.GetBaseField(GetFile(),Component(extra,0))!["m_Father.m_PathID"].AsLong==Component(orig,0),"parent");
    Check(ws.GetBaseField(GetFile(),1)!["m_PreloadTable.Array"].Children.Any(p=>p["m_PathID"].AsLong==extra.PathId),"preload");
    Check(GetFile().file.Metadata.UnityVersion==originalVersion, "header");
    Check(TextureFile.ReadTextureFile(TextureHelper.GetByteArrayTexture(ws,Asset())).m_MipCount==6,"reopen");
    ws.CloseAll();
    if (args.Length > 1)
    {
        file = Path.Combine(dir.FullName, "armor");
        File.Copy(args[1],file);
        root = Open();
        Console.WriteLine(whole.Summary);
        var dest = Find("arm__agl_44_f");
        Check(whole.Attach(ws,dest)==21,"cross-bundle count");
        Check((await ws.Save(root,true)).saved,"cross-bundle save");
        ws.CloseAll();
        root = Open();
        var first=Find("helm_agl_44_tie1");
        var anchor=Find("arm__agl_44_f");
        var anchorId=Component(anchor,3);
        Check(ws.GetBaseField(GetFile(),anchorId)!["m_IsKinematic"].AsBool,"anchor");
        Check(ws.GetBaseField(GetFile(),Component(first,2))!["m_ConnectedBody.m_PathID"].AsLong==anchorId,"root joint");
        Check(ws.GetBaseField(GetFile(),Component(first,0))!["m_Father.m_PathID"].AsLong==Component(anchor,0),"root transform");
        for(int n=2;n<=5;n++)
        {
            var node=Find("helm_agl_44_tie"+n);
            Check(ws.GetBaseField(GetFile(),Component(node,2))!["m_ConnectedBody.m_PathID"].AsLong==Component(first,1),"child joint");
            first=node;
        }
        ws.CloseAll();
    }
    Console.WriteLine("PASS");
}
finally { ws.CloseAll(); dir.Delete(true); }
