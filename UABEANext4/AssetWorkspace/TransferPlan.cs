using AssetsTools.NET;
using AssetsTools.NET.Extra;
using AssetsTools.NET.Texture;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Field = AssetsTools.NET.AssetTypeValueField;

namespace UABEANext4.AssetWorkspace;

public sealed class TransferPlan
{
    private readonly Workspace ws;
    private readonly AssetsFileInstance dest;
    private readonly Dictionary<AssetInst,byte[]> edits = [];
    private readonly List<AssetInst> additions = [];
    public string Report { get; private set; } = "";
    private bool applied;

    private TransferPlan(Workspace workspace, AssetInst target)
    {
        ws=workspace;
        dest=target.FileInstance;
        RequireVersion(dest);
    }

    private void RequireVersion(AssetsFileInstance file)
    {
        var v=ws.ReaderFor(file).ClassDatabase?.Header.Version.ToString();
        if (v==null || !(v.StartsWith("2022.") || v.StartsWith("6000.")) ||
            file.file.Header.Endianness || file.file.Header.Version!=22 || !file.file.Metadata.TypeTreeEnabled)
            throw new InvalidDataException("请选择带类型树的 Unity 2022 或 6000 小端资源，并先确认解析版本。");
    }

    private Field Read(AssetInst a) => ws.GetBaseField(a) ?? throw new InvalidDataException("无法读取 "+a.DisplayName);
    private static long Id(Field p) => p["m_PathID"].AsLong;
    private static AssetInst Local(AssetsFileInstance f,Field p)
    {
        if(p.IsDummy || p["m_FileID"].AsInt!=0 || f.file.GetAssetInfo(Id(p)) is not AssetInst asset)
            throw new InvalidDataException("未找到包内引用，请检查模型、材质和贴图依赖。");
        return asset;
    }
    private static AssetInst[] Of(AssetsFileInstance f,int id) => f.file.GetAssetsOfType(id).Cast<AssetInst>().ToArray();

    private record Model(AssetInst Go,AssetInst Renderer,Field Render,AssetInst Skin,Field Binding,AssetInst Mesh,Field Geometry,string[] Bones,bool Cloth);
    private Model Resolve(AssetInst entry)
    {
        var file=entry.FileInstance;
        RequireVersion(file);
        if (entry.TypeId==43)
        {
            var users=Of(file,137).Where(r=>Id(Read(r)["m_Mesh"])==entry.PathId).ToList();
            if(users.Count!=1) throw new InvalidDataException("请选择唯一对应的蒙皮对象。");
            entry=users.Single();
        }
        if(entry.TypeId!=1) entry=Local(file,Read(entry)["m_GameObject"]);
        var parts=Read(entry)["m_Component.Array"].Select(p=>Local(file,p["component"])).ToArray();
        var renderer=parts.FirstOrDefault(p=>p.TypeId==137) ?? throw new InvalidDataException(entry.DisplayName+" 没有蒙皮渲染器。");
        var render=Read(renderer);
        var mesh=Local(file,render["m_Mesh"]);
        var skin=parts.FirstOrDefault(p=>p.TypeId==114 && !Read(p)["_bindBonesName"].IsDummy)
            ?? throw new InvalidDataException(entry.DisplayName+" 缺少 SkinData 或 MeshViewConfig。");
        var binding=Read(skin);
        var bones=binding["_bindBonesName.Array"].Select(n=>n.AsString).ToArray();
        if (render["m_Bones.Array"].Any(p=>Id(p)!=0)) throw new InvalidDataException("仅支持按名称动态绑定的蒙皮。");
        return new(entry,renderer,render,skin,binding,mesh,Read(mesh),bones,parts.Any(p=>p.TypeId==183));
    }

    private record MaterialPair(AssetInst Normal,AssetInst? Shadow);
    private MaterialPair Materials(Model model)
    {
        var file=model.Go.FileInstance;
        var mats=model.Render["m_Materials.Array"];
        if(mats.Children.Count==1 && Id(mats[0])!=0)
        {
            var shadow=model.Binding["shadowFormMaterial"];
            return new(Local(file,mats[0]),!shadow.IsDummy && Id(shadow)!=0?Local(file,shadow):null);
        }
        // SFA stores the material mapping in a separate bundle. Match both
        // the external CAB and the MeshViewConfig PathID, never a filename alone.
        foreach(var inst in ws.Manager.Files.OrderByDescending(f=>f.parentBundle?.name.Contains("nonpbr")==true))
        {
            int ix=inst.file.Metadata.Externals.FindIndex(ext=>Path.GetFileName(ext.PathName).Equals(file.name,StringComparison.OrdinalIgnoreCase));
            if(ix<0) continue;
            foreach(var config in Of(inst,114))
            {
                var data=Read(config);
                if(data["m_Name"].AsString!="MeshConfig" || data["ViewParts"].IsDummy) continue;
                foreach(var part in data["ViewParts.Array"])
                {
                    var ptr=part["Mesh"];
                    if(ptr["m_FileID"].AsInt!=ix+1 || Id(ptr)!=model.Skin.PathId) continue;
                    var normal=part["BaseMaterials._character"];
                    if(Id(normal)==0) continue;
                    var shadow=part["ShadowMaterials._character"];
                    return new(Local(inst,normal),Id(shadow)==0?null:Local(inst,shadow));
                }
            }
        }
        throw new InvalidDataException($"没有找到 {model.Go.DisplayName} 的材质。请同时打开匹配的 common 和 nonpbr 包。");
    }

    private Dictionary<string,Field> Slots(Field mat) => mat["m_SavedProperties.m_TexEnvs.Array"]
        .ToDictionary(x=>x["first"].AsString,x=>x["second.m_Texture"]);
    private AssetInst Texture(MaterialPair pair,string slot)
    {
        var mat=pair.Normal;
        if(slot=="_ShadowForm" && pair.Shadow!=null)
        {
            mat=pair.Shadow;
            var shadow=Slots(Read(mat));
            if(!shadow.ContainsKey(slot) || Id(shadow[slot])==0) slot="_MainTex";
        }
        var slots=Slots(Read(mat));
        if(!slots.TryGetValue(slot,out var ptr) || Id(ptr)==0)
            throw new InvalidDataException($"材质 {mat.DisplayName} 缺少 {slot}，请选择非 PBR 材质或关闭贴图联动。");
        return Local(mat.FileInstance,ptr);
    }

    private Field Atlas(AssetInst target,AssetInst[] sources)
    {
        var field=Read(target);
        var dst=TextureFile.ReadTextureFile(field);
        var images=sources.Select(a=>
        {
            var tx=TextureFile.ReadTextureFile(Read(a));
            if(tx.m_StreamData.size>0)
            {
                var bundle=a.FileInstance.parentBundle;
                if(bundle==null || !tx.FillPictureDataFromBundle(bundle))
                    throw new InvalidDataException("缺少源贴图的 resS。");
            }
            if(tx.pictureData.Length==0 || tx.m_PlatformBlob.Length>0 || tx.m_Width<=0 || tx.m_Height<=0)
                throw new InvalidDataException("空贴图或不支持的纹理平台。");
            return tx;
        }).ToArray();
        var first=images[0];
        int w=first.m_Width,h=first.m_Height,fmt=first.m_TextureFormat;
        if(dst.m_PlatformBlob.Length>0 || images.Any(i=>i.m_Width!=w || i.m_Height!=h || i.m_TextureFormat!=fmt || i.m_ColorSpace!=first.m_ColorSpace))
            throw new InvalidDataException("图集需要相同尺寸、色彩空间和格式的贴图。");
        byte[] pixels=first.pictureData;
        int levels=first.m_MipCount;
        if(sources.Length>1)
        {
            // Concatenate whole ETC blocks. Do not blend mask channels at atlas boundaries.
            int bytes=fmt switch {34 or 45 => 8, 47=>16, _=>throw new InvalidDataException("多材质合并仅支持 ETC_RGB4、ETC2_RGB 和 ETC2_RGBA8。")};
            if(w%4!=0 || h%4!=0 || checked(w*sources.Length)>8192) throw new InvalidDataException("图集宽度超限或未对齐。");
            int row=w/4*bytes;
            pixels=new byte[checked(row*sources.Length*(h/4))];
            for(int y=0;y<h/4;y++)
                for(int j=0;j<images.Length;j++)
                    Buffer.BlockCopy(images[j].pictureData,y*row,pixels,(y*images.Length+j)*row,row);
            levels=1;
        }
        dst.SetPictureData(pixels,w*sources.Length,h,(TextureFormat)fmt,levels);
        dst.m_ColorSpace=first.m_ColorSpace;
        dst.WriteTo(field);
        return field;
    }

    private long Add(AssetInst template,Field data)
    {
        long id;
        do id=Random.Shared.NextInt64(1,long.MaxValue);
        while(dest.file.GetAssetInfo(id)!=null || additions.Any(a=>a.PathId==id));
        data["m_Name"].AsString+="_port_"+id.ToString("x");
        var info=new AssetInst(dest,new AssetFileInfo {TypeId=template.TypeId,TypeIdOrIndex=template.TypeIdOrIndex,
            PathId=id,ScriptTypeIndex=ushort.MaxValue}) {AssetName=data["m_Name"].AsString};
        info.SetNewData(data);
        additions.Add(info);
        return id;
    }

    private void CloneMaterials(Model target,MaterialPair[] tiles)
    {
        var original=Materials(target);
        var replacements=new Dictionary<string,long>();
        long Clone(AssetInst mat)
        {
            var data=Read(mat);
            var slots=Slots(data);
            foreach(var key in new[]{"_MainTex","_Mask","_ShadowForm"})
            {
                if(!slots.TryGetValue(key,out var ptr) || Id(ptr)==0) continue;
                if(!replacements.TryGetValue(key,out long id))
                {
                    var texture=Local(dest,ptr);
                    var inputs=tiles.Select(pair=>Texture(pair,key)).ToArray();
                    id=Add(texture,Atlas(texture,inputs));
                    replacements.Add(key,id);
                    Report+=$"\n{key} ← "+string.Join(" + ",inputs.Select(a=>a.DisplayName));
                }
                ptr["m_FileID"].AsInt=0;
                ptr["m_PathID"].AsLong=id;
            }
            return Add(mat,data);
        }
        target.Render["m_Materials.Array"][0]["m_PathID"].AsLong=Clone(original.Normal);
        if(original.Shadow!=null)
        {
            target.Binding["shadowFormMaterial.m_PathID"].AsLong=Clone(original.Shadow);
            edits[target.Skin]=target.Binding.WriteToByteArray();
        }
        if(!replacements.ContainsKey("_MainTex")) throw new InvalidDataException("目标材质缺少主贴图槽。");
        if(tiles.Length>1) Report+="\n使用单级 ETC 横向图集。";
        foreach(var ab in Of(dest,142))
        {
            var table=Read(ab);
            PhysicsTree.ExtendPreloads(table,target.Go.PathId,additions);
            edits[ab]=table.WriteToByteArray();
        }
    }

    public static TransferPlan Build(Workspace ws,IReadOnlyList<AssetInst> sources,AssetInst target,bool textures,bool approximate)
    {
        if(sources.Count==0 || sources.Any(s=>s.FileInstance==target.FileInstance))
            throw new InvalidDataException("请选择不同来源和目标文件。");
        var plan=new TransferPlan(ws,target);
        foreach(var source in sources) plan.RequireVersion(source.FileInstance);
        if(sources.Count==1 && sources[0].TypeId==28 && target.TypeId==28)
        {
            plan.edits[target]=plan.Atlas(target,[sources[0]]).WriteToByteArray();
            plan.Report="直接替换贴图。引用该贴图的所有材质均会改变。";
            return plan;
        }
        var output=plan.Resolve(target);
        if(Of(plan.dest,137).Count(r=>Id(plan.Read(r)["m_Mesh"])==output.Mesh.PathId)>1)
            throw new InvalidDataException("多个渲染器共用目标网格，为避免影响其他对象，已取消。");
        if(output.Cloth) throw new InvalidDataException("目标有 Cloth 顶点约束，请选择不带布料组件的主体槽。");
        var inputs=sources.Select(plan.Resolve).ToList();
        if(inputs.Select(m=>m.Go).Distinct().Count()!=inputs.Count) throw new InvalidDataException("同一部件被选择了多次。");
        var tiles=new List<MaterialPair>();
        var parts=new List<TransferMesh.Part>();
        foreach(var model in inputs)
        {
            int tile=0;
            if(textures)
            {
                var pair=plan.Materials(model);
                tile=tiles.IndexOf(pair);
                if(tile<0){tile=tiles.Count;tiles.Add(pair);}
            }
            parts.Add(new(model.Geometry,model.Bones,tile));
        }
        plan.Report=TransferMesh.Merge(parts,output.Geometry,output.Bones,output.Render,Math.Max(1,tiles.Count),approximate);
        if(textures) plan.CloneMaterials(output,tiles.ToArray());
        else plan.Report+="\n保留目标贴图，UV 可能不匹配。";
        plan.Report+="\n沿用目标骨架、着色器与脚本。未移植源特效、布料模拟及额外材质通道。";
        plan.edits[output.Mesh]=output.Geometry.WriteToByteArray();
        plan.edits[output.Renderer]=output.Render.WriteToByteArray();
        return plan;
    }

    public void Apply()
    {
        if(applied || edits.Keys.Any(a=>dest.file.GetAssetInfo(a.PathId)!=a) ||
            additions.Any(a=>dest.file.GetAssetInfo(a.PathId)!=null))
            throw new InvalidOperationException("资源已改变，请重新分析。");
        applied=true;
        foreach(var info in additions) dest.file.Metadata.AddAssetInfo(info);
        foreach(var (item,data) in edits) item.UpdateAssetDataAndRow(ws,data);
    }
}
