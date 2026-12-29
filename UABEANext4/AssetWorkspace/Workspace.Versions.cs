using AssetsTools.NET;
using AssetsTools.NET.Extra;
using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;

namespace UABEANext4.AssetWorkspace;

public partial class Workspace
{
    public const string Unity2022 = "2022.3.1f1";
    public const string Unity6 = "6000.2.10f1";

    // AssetsTools caches templates by class ID. Never share this cache between
    // serialized files: even two builds of the same engine can have different layouts.
    private readonly ConditionalWeakTable<AssetsFile, AssetsManager> _readers = new();

    public static string? DetectVersion(AssetsFile file, string? bundleVersion)
    {
        static bool Known(string? v) => !string.IsNullOrWhiteSpace(v) && !v.StartsWith("0.0.0", StringComparison.Ordinal);
        var meta = file.Metadata;
        if (Known(meta.UnityVersion)) return meta.UnityVersion;
        if (Known(bundleVersion)) return bundleVersion;
        if (!meta.TypeTreeEnabled) return null;

        bool old = false, modern = false;
        foreach (var type in meta.TypeTreeTypes)
        {
            if (type.TypeBlob == null || type.TypeId is not (28 or 43 or 54 or 137)) continue;
            var names = type.Nodes.Where(n => n.Level == 1)
                .Select(n => n.GetNameString(type.StringBufferBytes)).ToHashSet();
            if (type.TypeId == 54)
            {
                modern |= names.Contains("m_LinearDamping");
                old |= names.Contains("m_Drag");
            }
            if (type.TypeId == 43 && names.Contains("m_VertexData"))
            {
                modern |= names.Contains("m_MeshLodInfo");
                old |= !names.Contains("m_MeshLodInfo");
            }
            if (type.TypeId == 137) modern |= names.Contains("m_ForceMeshLod");
            if (type.TypeId == 28 && names.Contains("m_TextureFormat"))
            {
                old |= names.Contains("m_ForcedFallbackFormat");
                modern |= !names.Contains("m_ForcedFallbackFormat");
            }
        }
        return old == modern ? null : modern ? Unity6 : Unity2022;
    }

    public AssetsManager ReaderFor(AssetsFileInstance inst)
    {
        var reader = _readers.GetValue(inst.file, file =>
        {
            // External type-tree blobs are registered on the loading manager.
            if (file.Metadata.TypeTreeEnabled && file.Metadata.TypeTreeTypes.Any(t => !t.TypeBlobIsDefinition))
                return Manager;
            var version = DetectVersion(file, inst.parentBundle?.file.Header.EngineVersion);
            return version == null ? new AssetsManager() : VersionReader(version);
        });
        reader.MonoTempGenerator = Manager.MonoTempGenerator;
        return reader;
    }

    private readonly Dictionary<string, AssetsManager> _versionReaders = [];

    private AssetsManager VersionReader(string version)
    {
        lock (Manager)
        {
            if (_versionReaders.TryGetValue(version, out var existing)) return existing;
            var reader = new AssetsManager { UseTemplateFieldCache = false };
            var path = Path.Combine(AppContext.BaseDirectory, DefaultClassdataName);
            if (!File.Exists(path)) return reader;
            using var stream = File.OpenRead(path);
            reader.LoadClassPackage(stream);
            reader.LoadClassDatabaseFromPackage(version);
            reader.UnloadClassPackage();
            if (Manager.ClassDatabase == null) Manager.LoadClassDatabaseFromPackage(version);
            return _versionReaders[version] = reader;
        }
    }

    public void SelectVersion(AssetsFileInstance inst, string version)
    {
        _readers.AddOrUpdate(inst.file, VersionReader(version));
        foreach (var asset in inst.file.AssetInfos.OfType<AssetInst>())
            asset.AssetName = Namer.GetAssetName(asset, true, ConfigSettings.ListingNameLength);
    }
}
