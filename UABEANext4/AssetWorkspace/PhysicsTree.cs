using AssetsTools.NET;
using AssetsTools.NET.Extra;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Field = AssetsTools.NET.AssetTypeValueField;

namespace UABEANext4.AssetWorkspace;

// Snapshot only Unity's built-in hierarchy and 3D physics. Never keep a stream
// or a reference to the source workspace in the clipboard.
public sealed class PhysicsTree
{
    private sealed record Node(int Kind, TypeTreeType Schema, Field Data);
    private readonly Dictionary<long, Node> nodes = [];
    private readonly List<string> summary = [];
    private readonly HashSet<string> omitted = [];
    private readonly string version;
    private readonly long rootTransform;
    public string Summary => string.Join("\n", summary.Take(60)) +
        $"\n共 {summary.Count} 个节点，{nodes.Count} 个对象。" +
        (omitted.Count == 0 ? "" : "\n不复制以下组件及其资源：" + string.Join("、", omitted));

    private static long Id(Field ptr)
    {
        if (ptr.IsDummy || ptr["m_FileID"].AsInt != 0)
            throw new InvalidDataException("存在跨文件引用，无法自动重映射。");
        return ptr["m_PathID"].AsLong;
    }

    private static Field Read(Workspace ws, AssetsFileInstance file, long id) =>
        ws.GetBaseField(file, id) ?? throw new InvalidDataException($"无法读取对象 {id}。");

    private static long Component(Field entry) => Id(entry["component"]);

    private static long Owner(Workspace ws, AssetInst item)
    {
        if (item.TypeId == 1) return item.PathId;
        var go = Read(ws, item.FileInstance, item.PathId)["m_GameObject"];
        if (go.IsDummy) throw new InvalidDataException("请选择游戏对象或它的组件。");
        return Id(go);
    }

    private static string Version(Workspace ws, AssetsFileInstance file)
    {
        if (!file.file.Metadata.TypeTreeEnabled || file.file.Header.Version != 22 || file.file.Header.Endianness)
            throw new InvalidDataException("物理移植需要带类型树的小端格式 22 文件。");
        return ws.ReaderFor(file).ClassDatabase?.Header.Version.ToString()
            ?? throw new InvalidDataException("请先选择 Unity 版本。");
    }

    public PhysicsTree(Workspace ws, AssetInst source)
    {
        var file = source.FileInstance;
        version = Version(ws, file);
        long Capture(long goId, int depth)
        {
            if (depth > 128 || nodes.ContainsKey(goId))
                throw new InvalidDataException("子树过深或包含循环引用。");
            var go = Read(ws, file, goId);
            void Remember(long id, Field data)
            {
                var info = file.file.GetAssetInfo(id);
                nodes.Add(id, new(info.TypeId, file.file.Metadata.TypeTreeTypes[info.TypeIdOrIndex], data));
            }
            Remember(goId, go);
            var components = go["m_Component.Array"].Children;
            var kinds = new List<string>();
            long tr = 0;
            foreach (var entry in components.ToArray())
            {
                long id = Component(entry);
                int kind = file.file.GetAssetInfo(id)?.TypeId ?? 0;
                if (kind is not (4 or 54 or 59 or 65 or 135 or 136 or 138 or 144 or 145 or 153))
                {
                    omitted.Add(((AssetClassID)kind).ToString());
                    components.Remove(entry);
                    continue;
                }
                var data = Read(ws, file, id);
                if (Id(data["m_GameObject"]) != goId) throw new InvalidDataException("组件归属错误。");
                Remember(id, data);
                if (kind == 4) tr = id;
                else kinds.Add(((AssetClassID)kind).ToString());
            }
            if (tr == 0) throw new InvalidDataException("缺少 Transform。");
            summary.Add(new string(' ', depth*2) + go["m_Name"].AsString + "  " + string.Join(" · ", kinds));
            foreach (var child in nodes[tr].Data["m_Children.Array"].Children)
            {
                var childTr = Read(ws, file, Id(child));
                if (Id(childTr["m_Father"]) != tr || Capture(Id(childTr["m_GameObject"]), depth+1) != Id(child))
                    throw new InvalidDataException("父子层级不一致。");
            }
            return tr;
        }
        rootTransform = Capture(Owner(ws, source), 0);
    }

    public int Attach(Workspace ws, AssetInst target)
    {
        var file = target.FileInstance;
        var targetVersion = Version(ws,file);
        var convert=targetVersion!=version;
        static bool Supported(string v)=>v.StartsWith("2022.") || v.StartsWith("6000.");
        if(convert && (!Supported(targetVersion) || !Supported(version)))
            throw new InvalidDataException("跨版本物理树转换仅支持 Unity 2022 和 6000。");
        var meta = file.file.Metadata;
        var goId = Owner(ws, target);
        var go = Read(ws, file, goId);
        var comps = go["m_Component.Array"].Children;
        long Find(int kind) => comps.Select(Component).FirstOrDefault(id => file.file.GetAssetInfo(id)?.TypeId == kind);
        long parent = Find(4), body = Find(54);
        if (parent == 0) throw new InvalidDataException("目标缺少 Transform。");
        var transform = Read(ws, file, parent);
        var ids = meta.AssetInfos.Select(x=>x.PathId).ToHashSet();
        long Allocate()
        {
            long id;
            do id = Random.Shared.NextInt64(1, long.MaxValue); while (!ids.Add(id));
            return id;
        }
        var map = nodes.Keys.ToDictionary(id=>id, _=>Allocate());
        var types = meta.TypeTreeTypes.ToList();
        var pending = new List<AssetInst>();
        void Stage(long newId, Node source, Field data)
        {
            int index = types.FindIndex(t=>t.TypeId == source.Kind);
            if (index == -1)
            {
                index = types.Count;
                var schema=convert ? ClassDatabaseToTypeTree.Convert(ws.ReaderFor(file).ClassDatabase,source.Kind) : source.Schema;
                if(schema==null) throw new InvalidDataException($"目标缺少类型 {source.Kind}。");
                if(convert) schema.TypeBlobIsDefinition=true;
                types.Add(schema);
            }
            if (!types[index].TypeHash.Equals(source.Schema.TypeHash))
            {
                var template=new AssetTypeTemplateField();
                template.FromTypeTree(types[index]);
                data=ConvertNode(data,template);
            }
            var item = new AssetInst(file, new AssetFileInfo { TypeId = source.Kind, PathId = newId,
                TypeIdOrIndex = index, ScriptTypeIndex = ushort.MaxValue });
            item.SetNewData(data.WriteToByteArray());
            pending.Add(item);
        }

        var edits = new Dictionary<long,Field> { [parent] = transform };
        var names = file.file.GetAssetsOfType(1).Select(a=>Read(ws,file,a.PathId)["m_Name"].AsString).ToHashSet();
        var rootGo = Id(nodes[rootTransform].Data["m_GameObject"]);
        var rootBody = nodes.Values.FirstOrDefault(n=>n.Kind==54 && Id(n.Data["m_GameObject"])==rootGo);
        if (body == 0 && rootBody != null && nodes.Values.Any(n=>n.Kind is 59 or 138 or 144 or 145 or 153 && Id(n.Data["m_GameObject"])==rootGo))
        {
            // A joint referencing null would attach to the world instead of the target.
            body = Allocate();
            var anchor = rootBody.Data.Clone();
            anchor["m_GameObject.m_PathID"].AsLong = goId;
            anchor["m_IsKinematic"].AsBool = true;
            anchor["m_UseGravity"].AsBool = false;
            Stage(body, rootBody, anchor);
            var link = comps.First().Clone();
            link["component.m_PathID"].AsLong = body;
            comps.Add(link);
            edits.Add(goId,go);
        }

        void Remap(Field f, bool rootJoint)
        {
            if (f.TypeName.StartsWith("PPtr<",StringComparison.Ordinal))
            {
                long old = Id(f);
                if (rootJoint && f.FieldName=="m_ConnectedBody")
                {
                    if (body==0) throw new InvalidDataException("目标没有用于连接的刚体。");
                    f["m_PathID"].AsLong=body;
                }
                else if (old != 0)
                {
                    if (!map.TryGetValue(old,out long next))
                        throw new InvalidDataException($"字段 {f.FieldName} 指向子树外对象 {old}，已取消操作。");
                    f["m_PathID"].AsLong=next;
                }
                return;
            }
            foreach (var child in f.Children) Remap(child,rootJoint);
        }
        foreach (var (old,node) in nodes)
        {
            var data = node.Data.Clone();
            if (node.Kind == 1)
            {
                string name = data["m_Name"].AsString, candidate = name;
                int suffix=1;
                while (!names.Add(candidate)) candidate = name + "_copy" + suffix++;
                data["m_Name"].AsString=candidate;
            }
            if (old==rootTransform) data["m_Father.m_PathID"].AsLong=0;
            bool joint = node.Kind is 59 or 138 or 144 or 145 or 153 && Id(data["m_GameObject"])==rootGo;
            Remap(data,joint);
            if (old==rootTransform) data["m_Father.m_PathID"].AsLong=parent;
            Stage(map[old],node,data);
        }
        var childPtr = nodes[rootTransform].Data["m_Father"].Clone();
        childPtr["m_PathID"].AsLong=map[rootTransform];
        transform["m_Children.Array"].Children.Add(childPtr);
        foreach (var ab in file.file.GetAssetsOfType(142))
        {
            var bundle = Read(ws,file,ab.PathId);
            ExtendPreloads(bundle,goId,pending);
            edits.Add(ab.PathId,bundle);
        }

        // Serialize and validate everything before touching the workspace.
        var changes = edits.Select(kv=>((AssetInst)file.file.GetAssetInfo(kv.Key),kv.Value.WriteToByteArray())).ToList();
        meta.TypeTreeTypes = types;
        foreach (var added in pending)
        {
            meta.AddAssetInfo(added);
            added.AssetName = ws.Namer.GetAssetName(added,true,ws.ConfigSettings.ListingNameLength);
        }
        foreach (var (item,bytes) in changes) item.UpdateAssetDataAndRow(ws,bytes);
        return pending.Count;
    }

    // Rebuild fields in destination order; fail closed on unknown layouts.
    private static Field ConvertNode(Field src,AssetTypeTemplateField dst)
    {
        var value=ValueBuilder.DefaultValueFieldFromTemplate(dst);
        if(src.TemplateField.ValueType!=dst.ValueType || src.TemplateField.IsArray!=dst.IsArray)
            throw new InvalidDataException($"字段 {dst.Name} 无法无损转换。");
        if(dst.IsArray)
        {
            foreach(var child in src.Children) value.Children.Add(ConvertNode(child,dst.Children[1]));
            value.Value=src.Value.Clone();
        }
        else if(src.Children.Count==0 && value.Children.Count==0) value.Value=src.Value?.Clone();
        else
        {
            if(src.Children.Count!=value.Children.Count)
                throw new InvalidDataException($"字段 {dst.Name} 子结构不同。");
            for(int n=0;n<dst.Children.Count;n++)
            {
                var field=dst.Children[n];
                var from=src[field.Name];
                if(from.IsDummy) from=src[field.Name switch {
                    "m_Drag"=>"m_LinearDamping", "m_LinearDamping"=>"m_Drag",
                    "m_AngularDrag"=>"m_AngularDamping", "m_AngularDamping"=>"m_AngularDrag",
                    _=>throw new InvalidDataException($"缺少字段 {field.Name}。")
                }];
                value.Children[n]=ConvertNode(from,field);
            }
        }
        return value;
    }

    internal static void ExtendPreloads(Field bundle,long target,List<AssetInst> added)
    {
        var table = bundle["m_PreloadTable.Array"].Children;
        var entries = bundle["m_Container.Array"].Children.Select(pair=>pair["second"])
            .Append(bundle["m_MainAsset"]).Where(e=>!e.IsDummy && e["preloadSize"].AsInt>0).ToList();
        var groups = entries.GroupBy(e=>(start:e["preloadIndex"].AsInt, count:e["preloadSize"].AsInt))
            .OrderByDescending(g=>g.Key.start).ToList();
        int last=table.Count;
        bool found=false;
        foreach (var g in groups)
        {
            var (start,count) = g.Key;
            if (start<0 || start>last-count) throw new InvalidDataException("预加载区间重叠或越界。");
            last=start;
            var ptr=table.GetRange(start,count).FirstOrDefault(p=>p["m_FileID"].AsInt==0 && Id(p)==target);
            if (ptr==null) continue;
            found=true;
            table.InsertRange(start+count,added.Select(a=>{
                var copy=ptr.Clone();
                copy["m_PathID"].AsLong=a.PathId;
                return copy;
            }));
            foreach (var entry in g) entry["preloadSize"].AsInt+=added.Count;
            foreach (var entry in entries.Where(e=>e["preloadIndex"].AsInt>=start+count))
                entry["preloadIndex"].AsInt+=added.Count;
        }
        if (!found) throw new InvalidDataException("目标不在预制体的预加载表中。");
    }
}
