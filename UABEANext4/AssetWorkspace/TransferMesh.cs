using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Field = AssetsTools.NET.AssetTypeValueField;

namespace UABEANext4.AssetWorkspace;

// Rebuild only vertex/index data using the destination's serialized layout.
// All IDs, bind matrices, bone order and the optional Unity 6 LOD block stay local.
internal static class TransferMesh
{
    internal record Part(Field Mesh, string[] Names, int Tile);
    private static int Align(int n) => checked(n + 15) & ~15;
    private static int Count(Field m) => m["m_VertexData.m_VertexCount"].AsInt;

    private sealed class Layout
    {
        public readonly byte[] Data;
        public readonly int N;
        private readonly int[] stride = new int[4], start = new int[4];
        private readonly List<Field> channels;
        public Layout(Field m)
        {
            N=Count(m);
            Data=m["m_VertexData.m_DataSize"].AsByteArray;
            channels=m["m_VertexData.m_Channels.Array"].Children;
            if (N<=0 || Data.Length==0 || m["m_MeshCompression"].AsInt!=0 ||
                m["m_SubMeshes.Array"].Children.Count!=1 || m["m_SubMeshes.Array"][0]["topology"].AsInt!=0 ||
                m["m_Shapes.shapes.Array"].Children.Count!=0 || m["m_StreamData.size"].AsUInt!=0 ||
                (!m["m_MeshLodInfo"].IsDummy && m["m_MeshLodInfo.m_NumLevels"].AsInt>1))
                throw new InvalidDataException("仅支持内嵌、未压缩、单子网格、单级、无混合形状的三角网格。");
            foreach (var c in channels)
            {
                int dim=c["dimension"].AsInt;
                if(dim==0) continue;
                int stream=c["stream"].AsInt;
                int bytes=c["format"].AsInt switch {0 or 10 or 11=>4,1 or 4 or 5 or 8 or 9=>2,2 or 3 or 6 or 7=>1,_=>throw new InvalidDataException("未知顶点格式。")};
                if (stream>=4 || dim>4) throw new InvalidDataException("顶点流布局不受支持。");
                stride[stream]=Math.Max(stride[stream],c["offset"].AsInt+bytes*dim);
            }
            for(int i=1;i<4;i++) start[i]=Align(checked(start[i-1]+stride[i-1]*N));
            var used=Array.FindLastIndex(stride,x=>x!=0);
            if(used<0 || checked(start[used]+N*stride[used])!=Data.Length ||
               Dim(0)!=3 || Format(0)!=0 || Dim(1)!=3 || Format(1)!=0 ||
               Dim(4)!=2 || Format(4)>1 || Format(13)!=10 ||
               !(Dim(13)==1 && Dim(12)==0 || Dim(13)==4 && Dim(12)==4 && Format(12)==0))
                throw new InvalidDataException("位置、法线、UV 或蒙皮通道布局不兼容。");
        }
        public int Dim(int i) => channels[i]["dimension"].AsInt;
        public int Format(int i) => channels[i]["format"].AsInt;
        public int Offset(int i,int vertex)
        {
            var c=channels[i]; int stream=c["stream"].AsInt;
            return start[stream]+stride[stream]*vertex+c["offset"].AsInt;
        }
        public float UV(int i,int axis) => Format(4)==1 ?
            (float)BitConverter.ToHalf(Data,Offset(4,i)+axis*2) : BitConverter.ToSingle(Data,Offset(4,i)+axis*4);
        public void PrepareTarget(Field m,int count)
        {
            if (Dim(13)!=4 || Enumerable.Range(0,channels.Count).Any(i=>Dim(i)>0 && i is not (0 or 1 or 4 or 12 or 13)))
                throw new InvalidDataException("目标需为普通 SF3 四权重护甲，包含位置、法线、UV0 和蒙皮。");
            for(int i=1;i<4;i++) start[i]=Align(checked(start[i-1]+stride[i-1]*count));
            var last=Array.FindLastIndex(stride,x=>x!=0);
            m["m_VertexData.m_VertexCount"].AsUInt=(uint)count;
            m["m_VertexData.m_DataSize"].AsByteArray=new byte[checked(start[last]+stride[last]*count)];
        }
    }

    private static Matrix4x4 Matrix(Field m)
    {
        float E(string rc)=>m["e"+rc].AsFloat;
        return new(E("00"),E("10"),E("20"),E("30"),E("01"),E("11"),E("21"),E("31"),
                   E("02"),E("12"),E("22"),E("32"),E("03"),E("13"),E("23"),E("33"));
    }

    private static Vector3 Origin(Matrix4x4 m) => Matrix4x4.Invert(m,out var inv) ? inv.Translation :
        throw new InvalidDataException("绑定矩阵不可逆。");
    private static void Set(Field v,Vector3 p)
    {
        v["x"].AsFloat=p.X; v["y"].AsFloat=p.Y; v["z"].AsFloat=p.Z;
    }

    internal static string Merge(List<Part> parts,Field target,string[] names,Field renderer,int tiles,bool approximate)
    {
        var output=new Layout(target);
        var matrices=target["m_BindPose.Array"].Select(Matrix).ToArray();
        var bounds=target["m_BonesAABB.Array"].Children;
        if(names.Length==0 || matrices.Length!=names.Length || bounds.Count!=names.Length ||
           renderer["m_Bones.Array"].Children.Count!=names.Length)
            throw new InvalidDataException("目标蒙皮与绑定矩阵不匹配。");
        var origins=matrices.Select(Origin).ToArray();
        var missing=new SortedDictionary<string,string>();
        var min=Enumerable.Repeat(new Vector3(float.PositiveInfinity),names.Length).ToArray();
        var max=Enumerable.Repeat(new Vector3(float.NegativeInfinity),names.Length).ToArray();
        var lo=new Vector3(float.PositiveInfinity);
        var hi=new Vector3(float.NegativeInfinity);
        int count=parts.Sum(p=>Count(p.Mesh)), offset=0;
        if(count>65535) throw new InvalidDataException("合并后超过 65535 顶点，请分批移植。");
        output.PrepareTarget(target,count);
        var data=target["m_VertexData.m_DataSize"].AsByteArray;
        using var ib=new MemoryStream();
        using var writer=new BinaryWriter(ib);
        foreach(var part in parts)
        {
            var input=new Layout(part.Mesh);
            var src=part.Mesh;
            var bind=src["m_BindPose.Array"].Select(Matrix).ToArray();
            if(bind.Length!=part.Names.Length) throw new InvalidDataException("源骨骼名和绑定矩阵数量不同。");
            int[] remap=part.Names.Select(n=>Array.IndexOf(names,n)).ToArray();
            var sub=src["m_SubMeshes.Array"][0];
            var indices=src["m_IndexBuffer.Array"].AsByteArray;
            var width=src["m_IndexFormat"].AsInt==0?2:4;
            int end=checked(sub["firstByte"].AsInt+sub["indexCount"].AsInt*width);
            if(end>indices.Length || sub["indexCount"].AsInt%3!=0) throw new InvalidDataException("三角面索引异常。");
            for(int j=sub["firstByte"].AsInt;j<end;j+=width)
            {
                int idx=checked((width==2?BitConverter.ToUInt16(indices,j):BitConverter.ToInt32(indices,j))+sub["baseVertex"].AsInt);
                if((uint)idx>=input.N) throw new InvalidDataException("索引越界。");
                writer.Write(checked((ushort)(offset+idx)));
            }
            var weights=new Dictionary<int,float>(4);
            for(int i=0;i<input.N;i++)
            {
                int v=offset+i;
                int pos=input.Offset(0,i);
                var xyz=new Vector3(BitConverter.ToSingle(input.Data,pos),BitConverter.ToSingle(input.Data,pos+4),BitConverter.ToSingle(input.Data,pos+8));
                lo=Vector3.Min(lo,xyz); hi=Vector3.Max(hi,xyz);
                Buffer.BlockCopy(input.Data,pos,data,output.Offset(0,v),12);
                Buffer.BlockCopy(input.Data,input.Offset(1,i),data,output.Offset(1,v),12);
                for(int axis=0;axis<2;axis++)
                {
                    float uv=input.UV(i,axis);
                    if(!float.IsFinite(uv) || (tiles>1 && axis==0 && (uv<-.001f || uv>1.001f)))
                        throw new InvalidDataException("横向 UV 超出图集，无法合并重复平铺的材质。");
                    if(axis==0) uv=(uv+part.Tile)/tiles;
                    int uvPos=output.Offset(4,v);
                    if(output.Format(4)==1) BitConverter.TryWriteBytes(data.AsSpan(uvPos+axis*2),(Half)uv);
                    else BitConverter.TryWriteBytes(data.AsSpan(uvPos+axis*4),uv);
                }
                weights.Clear();
                float sum=0;
                for(int k=0;k<input.Dim(13);k++)
                {
                    float w=input.Dim(12)==0?1:BitConverter.ToSingle(input.Data,input.Offset(12,i)+k*4);
                    if(w==0) continue;
                    int b=BitConverter.ToInt32(input.Data,input.Offset(13,i)+k*4);
                    if(!float.IsFinite(w)||w<0||(uint)b>=bind.Length) throw new InvalidDataException("蒙皮权重或骨骼编号无效。");
                    if(remap[b]<0)
                    {
                        var pivot=Origin(bind[b]);
                        remap[b]=Enumerable.Range(0,names.Length).MinBy(n=>Vector3.DistanceSquared(origins[n],pivot));
                        missing[part.Names[b]]=names[remap[b]];
                    }
                    int bone=remap[b];
                    weights[bone]=weights.GetValueOrDefault(bone)+w;
                    sum+=w;
                }
                if(!(sum>0)) throw new InvalidDataException("存在无权重顶点。");
                int slot=0;
                foreach(var (bone,w) in weights.OrderByDescending(p=>p.Value))
                {
                    var local=Vector3.Transform(xyz,matrices[bone]);
                    min[bone]=Vector3.Min(min[bone],local); max[bone]=Vector3.Max(max[bone],local);
                    BitConverter.TryWriteBytes(data.AsSpan(output.Offset(12,v)+slot*4),w/sum);
                    BitConverter.TryWriteBytes(data.AsSpan(output.Offset(13,v)+slot*4),bone);
                    slot++;
                }
            }
            offset+=input.N;
        }
        string report=$"{parts.Count} 个网格 → {count} 顶点，{ib.Length/6} 个三角形，目标骨骼 {names.Length} 个。"+
            (target["m_MeshLodInfo"].IsDummy?"按 2022 布局写入。":"保留目标单级 MeshLodInfo。");
        if(missing.Count>0)
        {
            report+=$"\n近似绑定 {missing.Count} 个骨骼，装饰会跟随替代骨骼，不能保留原独立摆动。\n"+
                string.Join("，",missing.Select(p=>p.Key+" → "+p.Value));
            if(!approximate) throw new InvalidDataException("存在缺失骨骼。确认可接受后勾选「允许近似绑定」。\n"+report);
        }
        var main=target["m_SubMeshes.Array"][0];
        main["firstByte"].AsUInt=main["firstVertex"].AsUInt=main["baseVertex"].AsUInt=0;
        main["indexCount"].AsUInt=(uint)ib.Length/2;
        main["vertexCount"].AsUInt=(uint)count;
        target["m_IndexFormat"].AsInt=0;
        target["m_IndexBuffer.Array"].AsByteArray=ib.ToArray();
        foreach(var box in new[]{main["localAABB"],target["m_LocalAABB"]})
        {
            Set(box["m_Center"],(lo+hi)/2);
            Set(box["m_Extent"],(hi-lo)/2);
        }
        for(int i=0;i<names.Length;i++) if(float.IsFinite(min[i].X))
        {
            Set(bounds[i]["m_Min"],min[i]); Set(bounds[i]["m_Max"],max[i]);
        }
        var rootHash=target["m_RootBoneNameHash"].AsUInt;
        int root=target["m_BoneNameHashes.Array"].Children.FindIndex(h=>h.AsUInt==rootHash);
        if(root>=0)
        {
            var rmin=new Vector3(float.PositiveInfinity);
            var rmax=new Vector3(float.NegativeInfinity);
            for(int j=0;j<8;j++)
            {
                var corner=Vector3.Transform(new Vector3((j&1)==0?lo.X:hi.X,(j&2)==0?lo.Y:hi.Y,(j&4)==0?lo.Z:hi.Z),matrices[root]);
                rmin=Vector3.Min(rmin,corner); rmax=Vector3.Max(rmax,corner);
            }
            Set(renderer["m_AABB.m_Center"],(rmin+rmax)/2);
            Set(renderer["m_AABB.m_Extent"],(rmax-rmin)/2);
        }
        return report;
    }
}
