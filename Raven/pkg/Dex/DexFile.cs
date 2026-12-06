namespace Xoeris.Raven.Pkg.Dex;

public sealed record DexMethodRef(string ClassName, string Name, string Shorty, string ReturnType);
public sealed record DexFieldRef(string ClassName, string Name, string TypeName);

public sealed record DexClassDef(
    string ClassName,
    string? SuperClassName,
    uint AccessFlags,
    string? SourceFile);

public sealed class DexFile
{
    public required string EntryName { get; init; }
    public required string Version { get; init; }
    public uint FileSize { get; init; }
    public uint Checksum { get; init; }
    public bool ChecksumValid { get; init; }
    public required string Sha1Hex { get; init; }
    public bool Sha1Valid { get; init; }

    public int StringCount { get; init; }
    public int TypeCount { get; init; }
    public int ProtoCount { get; init; }
    public int FieldCount { get; init; }
    public int MethodCount { get; init; }
    public int ClassDefCount { get; init; }

    public IReadOnlyList<DexClassDef> DefinedClasses { get; init; } = Array.Empty<DexClassDef>();
    public IReadOnlyList<DexMethodRef> MethodRefs { get; init; } = Array.Empty<DexMethodRef>();
    public IReadOnlyList<DexFieldRef> FieldRefs { get; init; } = Array.Empty<DexFieldRef>();
}
