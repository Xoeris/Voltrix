using System.Buffers.Binary;
using System.IO.Compression;
using Xoeris.Raven.Engine.Dex;

namespace Xoeris.Raven.Engine.Jvm;

/// <summary>
/// Translates DEX bytecode (classes*.dex) into executable JVM .class files packaged as a .jar.
/// </summary>
public static class DexToJvmTranslator
{
    private enum RegKind : byte { Int, Float, Long, Double, Ref }

    // Per-method translation context used by EmitLoad/EmitStore to map Dalvik registers onto typed JVM locals.
    [ThreadStatic] private static int s_regBase;
    [ThreadStatic] private static JvmClassWriter? s_cw;
    // Registers tested with if-eqz/if-nez: Dalvik uses them as int or reference interchangeably (null/false merge),
    // so a store to one clears its sibling typed local and the test reads both.
    [ThreadStatic] private static HashSet<int>? s_ambiguous;

    private readonly record struct BranchFixup(int PatchOffset, int BranchStartPc, int TargetDexPc);

    public static int TranslateApkToJar(string apkPath, string outputJarPath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputJarPath))!);

        using var apkStream = File.OpenRead(apkPath);
        using var apkZip = new ZipArchive(apkStream, ZipArchiveMode.Read);

        var dexEntries = apkZip.Entries
            .Where(e => !e.FullName.Contains('/') &&
                        e.FullName.StartsWith("classes", StringComparison.Ordinal) &&
                        e.FullName.EndsWith(".dex", StringComparison.Ordinal))
            .OrderBy(e => e.FullName, StringComparer.Ordinal)
            .ToList();

        int classCount = 0;
        string tempJar = outputJarPath + ".tmp";
        using (var outFs = File.Create(tempJar))
        using (var outZip = new ZipArchive(outFs, ZipArchiveMode.Create))
        {
            var written = new HashSet<string>(StringComparer.Ordinal);
            var images = dexEntries.Select(dexEntry =>
            {
                using var ms = new MemoryStream();
                using (var s = dexEntry.Open()) s.CopyTo(ms);
                return DexCodeReader.Read(ms.ToArray());
            }).ToList();

            // Calls into an interface need a different constant, and the interface may be in another dex file.
            foreach (var cls in images.SelectMany(image => image.Classes))
                if ((cls.AccessFlags & 0x0200) != 0) Interfaces.TryAdd(cls.InternalName, true);

            foreach (var image in images)
            {

                foreach (var cls in image.Classes)
                {
                    string entryName = cls.InternalName + ".class";
                    if (!written.Add(entryName))
                        continue;

                    byte[] classBytes = TranslateClass(image, cls);
                    var ze = outZip.CreateEntry(entryName, CompressionLevel.Fastest);
                    using var zs = ze.Open();
                    zs.Write(classBytes);
                    classCount++;
                }
            }
        }

        File.Move(tempJar, outputJarPath, overwrite: true);
        return classCount;
    }

    /// <summary>Interfaces known to the translator: the platform ones apps commonly call statics on, plus the APK's own.</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> Interfaces = new(
        new[]
        {
            "java/util/List", "java/util/Set", "java/util/Map", "java/util/Map$Entry", "java/util/Comparator",
            "java/util/stream/Stream", "java/util/function/Function", "java/util/function/Predicate"
        }.Select(name => KeyValuePair.Create(name, true)));

    private static ushort StaticOrSpecialRef(JvmClassWriter cw, DexMethodInfo m) => Interfaces.ContainsKey(m.OwnerInternal)
        ? cw.AddInterfaceMethodref(m.OwnerInternal, m.Name, m.Proto.JvmDescriptor)
        : cw.AddMethodref(m.OwnerInternal, m.Name, m.Proto.JvmDescriptor);

    public static byte[] TranslateClass(DexImage dex, DexClassFull cls)
    {
        var cw = new JvmClassWriter();
        cw.SetHeader((ushort)cls.AccessFlags, cls.InternalName, cls.SuperInternalName, cls.InterfaceInternalNames, cls.SourceFile);

        foreach (var f in cls.StaticFields.Concat(cls.InstanceFields))
        {
            var info = dex.Fields[f.FieldIdx];
            cw.AddField((ushort)f.AccessFlags, info.Name, info.Descriptor, f.StaticValue);
        }

        foreach (var m in cls.DirectMethods.Concat(cls.VirtualMethods))
        {
            var info = dex.Methods[m.MethodIdx];
            if (m.Code == null)
            {
                cw.AddMethod((ushort)m.AccessFlags, info.Name, info.Proto.JvmDescriptor, null, 0, 0);
            }
            else
            {
                TranslateMethod(dex, cw, info, m.AccessFlags, m.Code);
            }
        }

        return cw.ToByteArray();
    }

    private static void TranslateMethod(
        DexImage dex,
        JvmClassWriter cw,
        DexMethodInfo methodInfo,
        uint accessFlags,
        DexCodeItem code)
    {
        bool isStatic = (accessFlags & 0x0008u) != 0;
        int regCount = code.RegistersSize;
        int insSize = code.InsSize;
        // JVM locals: [0 .. insSize-1] hold incoming JVM params; [insSize .. insSize+regCount-1] hold Dalvik v0..v(regCount-1).
        int regBase = insSize;
        // Every Dalvik register owns four JVM locals, each of ONE verifier type for the whole method (the JIT trusts that when
        // verification is off): +0 reference, +1 int (floats live there as raw bits), +2..+3 long (doubles as raw bits).
        int maxLocals = insSize + regCount * 4 + 4;
        s_regBase = regBase;
        s_cw = cw;
        s_ambiguous = new HashSet<int>();
        for (int scan = 0; scan < code.Insns.Length; scan += GetInstructionWidth(code.Insns, scan))
        {
            ushort sw = code.Insns[scan];
            int sop = sw & 0xFF;
            if (sop is 0x38 or 0x39) s_ambiguous.Add((sw >> 8) & 0xFF);
            else if (sop is 0x32 or 0x33) { s_ambiguous.Add((sw >> 8) & 0x0F); s_ambiguous.Add((sw >> 12) & 0x0F); }
        }
        var regKinds = new RegKind[Math.Max(regCount, 1)];

        var jvmCode = new List<byte>(code.Insns.Length * 4);
        var dexToJvmPc = new Dictionary<int, int>();
        var fixups = new List<BranchFixup>();
        var wideFixups = new List<BranchFixup>(); // 32-bit offsets (tableswitch / lookupswitch)

        // 0. Give every typed local a defined value so no path ever reads an unset local.
        for (int r = 0; r < regCount; r++)
        {
            jvmCode.Add(0x01); EmitStore(jvmCode, RegKind.Ref, regBase + r);       // aconst_null
            jvmCode.Add(0x03); EmitStore(jvmCode, RegKind.Int, regBase + r);       // iconst_0
            jvmCode.Add(0x09); EmitStore(jvmCode, RegKind.Long, regBase + r);      // lconst_0
        }

        // 1. Method prologue: copy incoming JVM params (0..insSize-1) into Dalvik top registers (regCount - insSize .. regCount - 1)
        int paramJvmSlot = 0;
        int paramDexReg = regCount - insSize;
        if (!isStatic)
        {
            EmitLoad(jvmCode, RegKind.Ref, paramJvmSlot);
            EmitStore(jvmCode, RegKind.Ref, regBase + paramDexReg);
            regKinds[paramDexReg] = RegKind.Ref;
            paramJvmSlot++;
            paramDexReg++;
        }
        foreach (string pDesc in methodInfo.Proto.ParamDescriptors)
        {
            RegKind kind = DescriptorToKind(pDesc);
            EmitLoad(jvmCode, kind, paramJvmSlot);
            EmitStore(jvmCode, kind, regBase + paramDexReg);
            regKinds[paramDexReg] = kind;
            int width = kind is RegKind.Long or RegKind.Double ? 2 : 1;
            paramJvmSlot += width;
            paramDexReg += width;
        }

        // 2. Translate each Dalvik instruction
        ushort[] insns = code.Insns;
        int pc = 0;
        while (pc < insns.Length)
        {
            dexToJvmPc[pc] = jvmCode.Count;
            ushort w0 = insns[pc];
            byte op = (byte)(w0 & 0xFF);
            int width = GetInstructionWidth(insns, pc);

            switch (op)
            {
                case 0x00: // nop (or payload data pseudo-opcode 0x0100/0x0200/0x0300)
                    break;

                // move / move/from16 / move/16
                case 0x01: // move vA, vB
                {
                    int vA = (w0 >> 8) & 0x0F;
                    int vB = (w0 >> 12) & 0x0F;
                    var k = regKinds[vB] == RegKind.Float ? RegKind.Float : RegKind.Int;
                    EmitLoad(jvmCode, k, regBase + vB);
                    EmitStore(jvmCode, k, regBase + vA);
                    regKinds[vA] = k;
                    break;
                }
                case 0x02: // move/from16 vAA, vBBBB
                {
                    int vA = (w0 >> 8) & 0xFF;
                    int vB = insns[pc + 1];
                    var k = regKinds[vB] == RegKind.Float ? RegKind.Float : RegKind.Int;
                    EmitLoad(jvmCode, k, regBase + vB);
                    EmitStore(jvmCode, k, regBase + vA);
                    regKinds[vA] = k;
                    break;
                }
                case 0x03: // move/16 vAAAA, vBBBB
                {
                    int vA = insns[pc + 1];
                    int vB = insns[pc + 2];
                    var k = regKinds[vB] == RegKind.Float ? RegKind.Float : RegKind.Int;
                    EmitLoad(jvmCode, k, regBase + vB);
                    EmitStore(jvmCode, k, regBase + vA);
                    regKinds[vA] = k;
                    break;
                }
                case 0x04: // move-wide vA, vB
                {
                    int vA = (w0 >> 8) & 0x0F;
                    int vB = (w0 >> 12) & 0x0F;
                    var k = regKinds[vB] == RegKind.Double ? RegKind.Double : RegKind.Long;
                    EmitLoad(jvmCode, k, regBase + vB);
                    EmitStore(jvmCode, k, regBase + vA);
                    regKinds[vA] = k;
                    break;
                }
                case 0x05: // move-wide/from16
                {
                    int vA = (w0 >> 8) & 0xFF;
                    int vB = insns[pc + 1];
                    var k = regKinds[vB] == RegKind.Double ? RegKind.Double : RegKind.Long;
                    EmitLoad(jvmCode, k, regBase + vB);
                    EmitStore(jvmCode, k, regBase + vA);
                    regKinds[vA] = k;
                    break;
                }
                case 0x06: // move-wide/16
                {
                    int vA = insns[pc + 1];
                    int vB = insns[pc + 2];
                    var k = regKinds[vB] == RegKind.Double ? RegKind.Double : RegKind.Long;
                    EmitLoad(jvmCode, k, regBase + vB);
                    EmitStore(jvmCode, k, regBase + vA);
                    regKinds[vA] = k;
                    break;
                }
                case 0x07: // move-object vA, vB
                {
                    int vA = (w0 >> 8) & 0x0F;
                    int vB = (w0 >> 12) & 0x0F;
                    EmitLoad(jvmCode, RegKind.Ref, regBase + vB);
                    EmitStore(jvmCode, RegKind.Ref, regBase + vA);
                    regKinds[vA] = RegKind.Ref;
                    break;
                }
                case 0x08: // move-object/from16
                {
                    int vA = (w0 >> 8) & 0xFF;
                    int vB = insns[pc + 1];
                    EmitLoad(jvmCode, RegKind.Ref, regBase + vB);
                    EmitStore(jvmCode, RegKind.Ref, regBase + vA);
                    regKinds[vA] = RegKind.Ref;
                    break;
                }
                case 0x09: // move-object/16
                {
                    int vA = insns[pc + 1];
                    int vB = insns[pc + 2];
                    EmitLoad(jvmCode, RegKind.Ref, regBase + vB);
                    EmitStore(jvmCode, RegKind.Ref, regBase + vA);
                    regKinds[vA] = RegKind.Ref;
                    break;
                }

                // move-result* (value is already on top of JVM stack from preceding invoke-* or filled-new-array)
                case 0x0A: // move-result vAA
                {
                    int vA = (w0 >> 8) & 0xFF;
                    var k = InferLastInvokeReturnKind(dex, insns, pc) ?? RegKind.Int;
                    EmitStore(jvmCode, k, regBase + vA);
                    regKinds[vA] = k;
                    break;
                }
                case 0x0B: // move-result-wide vAA
                {
                    int vA = (w0 >> 8) & 0xFF;
                    var k = InferLastInvokeReturnKind(dex, insns, pc) ?? RegKind.Long;
                    EmitStore(jvmCode, k, regBase + vA);
                    regKinds[vA] = k;
                    break;
                }
                case 0x0C: // move-result-object vAA
                {
                    int vA = (w0 >> 8) & 0xFF;
                    EmitStore(jvmCode, RegKind.Ref, regBase + vA);
                    regKinds[vA] = RegKind.Ref;
                    break;
                }
                case 0x0D: // move-exception vAA
                {
                    int vA = (w0 >> 8) & 0xFF;
                    EmitStore(jvmCode, RegKind.Ref, regBase + vA);
                    regKinds[vA] = RegKind.Ref;
                    break;
                }

                // return*
                case 0x0E: // return-void
                    jvmCode.Add(0xB1); // return
                    break;
                case 0x0F: // return vAA
                {
                    int vA = (w0 >> 8) & 0xFF;
                    var retKind = DescriptorToKind(methodInfo.Proto.ReturnDescriptor);
                    EmitLoad(jvmCode, retKind, regBase + vA);
                    jvmCode.Add(retKind == RegKind.Float ? (byte)0xAE : (byte)0xAC); // freturn / ireturn
                    break;
                }
                case 0x10: // return-wide vAA
                {
                    int vA = (w0 >> 8) & 0xFF;
                    var retKind = DescriptorToKind(methodInfo.Proto.ReturnDescriptor);
                    EmitLoad(jvmCode, retKind, regBase + vA);
                    jvmCode.Add(retKind == RegKind.Double ? (byte)0xAF : (byte)0xAD); // dreturn / lreturn
                    break;
                }
                case 0x11: // return-object vAA
                {
                    int vA = (w0 >> 8) & 0xFF;
                    EmitLoad(jvmCode, RegKind.Ref, regBase + vA);
                    jvmCode.Add(0xB0); // areturn
                    break;
                }

                // const*
                case 0x12: // const/4 vA, #+B
                {
                    int vA = (w0 >> 8) & 0x0F;
                    int lit = SignExtend4((w0 >> 12) & 0x0F);
                    EmitConst32(dex, cw, jvmCode, insns, pc + width, vA, lit, regBase, regKinds);
                    break;
                }
                case 0x13: // const/16 vAA, #+BBBB
                {
                    int vA = (w0 >> 8) & 0xFF;
                    int lit = unchecked((short)insns[pc + 1]);
                    EmitConst32(dex, cw, jvmCode, insns, pc + width, vA, lit, regBase, regKinds);
                    break;
                }
                case 0x14: // const vAA, #+BBBBBBBB
                {
                    int vA = (w0 >> 8) & 0xFF;
                    int lit = insns[pc + 1] | (insns[pc + 2] << 16);
                    EmitConst32(dex, cw, jvmCode, insns, pc + width, vA, lit, regBase, regKinds);
                    break;
                }
                case 0x15: // const/high16 vAA, #+BBBB0000
                {
                    int vA = (w0 >> 8) & 0xFF;
                    int lit = insns[pc + 1] << 16;
                    EmitConst32(dex, cw, jvmCode, insns, pc + width, vA, lit, regBase, regKinds);
                    break;
                }
                case 0x16: // const-wide/16
                {
                    int vA = (w0 >> 8) & 0xFF;
                    long lit = unchecked((short)insns[pc + 1]);
                    EmitLdc2(jvmCode, cw.AddLong(lit));
                    EmitStore(jvmCode, RegKind.Long, regBase + vA);
                    regKinds[vA] = RegKind.Long;
                    break;
                }
                case 0x17: // const-wide/32
                {
                    int vA = (w0 >> 8) & 0xFF;
                    long lit = unchecked((int)(insns[pc + 1] | (insns[pc + 2] << 16)));
                    EmitLdc2(jvmCode, cw.AddLong(lit));
                    EmitStore(jvmCode, RegKind.Long, regBase + vA);
                    regKinds[vA] = RegKind.Long;
                    break;
                }
                case 0x18: // const-wide
                {
                    int vA = (w0 >> 8) & 0xFF;
                    long lit = (long)insns[pc + 1] | ((long)insns[pc + 2] << 16) | ((long)insns[pc + 3] << 32) | ((long)insns[pc + 4] << 48);
                    EmitLdc2(jvmCode, cw.AddLong(lit));
                    EmitStore(jvmCode, RegKind.Long, regBase + vA);
                    regKinds[vA] = RegKind.Long;
                    break;
                }
                case 0x19: // const-wide/high16
                {
                    int vA = (w0 >> 8) & 0xFF;
                    long lit = (long)insns[pc + 1] << 48;
                    EmitLdc2(jvmCode, cw.AddLong(lit));
                    EmitStore(jvmCode, RegKind.Long, regBase + vA);
                    regKinds[vA] = RegKind.Long;
                    break;
                }
                case 0x1A: // const-string vAA, string@BBBB
                {
                    int vA = (w0 >> 8) & 0xFF;
                    string s = dex.Strings[insns[pc + 1]];
                    EmitLdc(jvmCode, cw.AddString(s));
                    EmitStore(jvmCode, RegKind.Ref, regBase + vA);
                    regKinds[vA] = RegKind.Ref;
                    break;
                }
                case 0x1B: // const-string/jumbo
                {
                    int vA = (w0 >> 8) & 0xFF;
                    uint sIdx = (uint)insns[pc + 1] | ((uint)insns[pc + 2] << 16);
                    EmitLdc(jvmCode, cw.AddString(dex.Strings[sIdx]));
                    EmitStore(jvmCode, RegKind.Ref, regBase + vA);
                    regKinds[vA] = RegKind.Ref;
                    break;
                }
                case 0x1C: // const-class vAA, type@BBBB
                {
                    int vA = (w0 >> 8) & 0xFF;
                    string internalName = DexImage.DescriptorToInternalName(dex.TypeDescriptors[insns[pc + 1]]);
                    EmitLdc(jvmCode, cw.AddClass(internalName));
                    EmitStore(jvmCode, RegKind.Ref, regBase + vA);
                    regKinds[vA] = RegKind.Ref;
                    break;
                }

                case 0x1D: // monitor-enter
                    EmitLoad(jvmCode, RegKind.Ref, regBase + ((w0 >> 8) & 0xFF));
                    jvmCode.Add(0xC2);
                    break;
                case 0x1E: // monitor-exit
                    EmitLoad(jvmCode, RegKind.Ref, regBase + ((w0 >> 8) & 0xFF));
                    jvmCode.Add(0xC3);
                    break;

                case 0x1F: // check-cast vAA, type@BBBB
                {
                    int vA = (w0 >> 8) & 0xFF;
                    string internalName = DexImage.DescriptorToInternalName(dex.TypeDescriptors[insns[pc + 1]]);
                    EmitLoad(jvmCode, RegKind.Ref, regBase + vA);
                    jvmCode.Add(0xC0); // checkcast
                    EmitU2(jvmCode, cw.AddClass(internalName));
                    EmitStore(jvmCode, RegKind.Ref, regBase + vA);
                    regKinds[vA] = RegKind.Ref;
                    break;
                }
                case 0x20: // instance-of vA, vB, type@CCCC
                {
                    int vA = (w0 >> 8) & 0x0F;
                    int vB = (w0 >> 12) & 0x0F;
                    string internalName = DexImage.DescriptorToInternalName(dex.TypeDescriptors[insns[pc + 1]]);
                    EmitLoad(jvmCode, RegKind.Ref, regBase + vB);
                    jvmCode.Add(0xC1); // instanceof
                    EmitU2(jvmCode, cw.AddClass(internalName));
                    EmitStore(jvmCode, RegKind.Int, regBase + vA);
                    regKinds[vA] = RegKind.Int;
                    break;
                }
                case 0x21: // array-length vA, vB
                {
                    int vA = (w0 >> 8) & 0x0F;
                    int vB = (w0 >> 12) & 0x0F;
                    EmitLoad(jvmCode, RegKind.Ref, regBase + vB);
                    jvmCode.Add(0xBE); // arraylength
                    EmitStore(jvmCode, RegKind.Int, regBase + vA);
                    regKinds[vA] = RegKind.Int;
                    break;
                }
                case 0x22: // new-instance vAA, type@BBBB
                {
                    int vA = (w0 >> 8) & 0xFF;
                    string internalName = DexImage.DescriptorToInternalName(dex.TypeDescriptors[insns[pc + 1]]);
                    jvmCode.Add(0xBB); // new
                    EmitU2(jvmCode, cw.AddClass(internalName));
                    EmitStore(jvmCode, RegKind.Ref, regBase + vA);
                    regKinds[vA] = RegKind.Ref;
                    break;
                }
                case 0x23: // new-array vA, vB, type@CCCC
                {
                    int vA = (w0 >> 8) & 0x0F;
                    int vB = (w0 >> 12) & 0x0F;
                    string arrDesc = dex.TypeDescriptors[insns[pc + 1]];
                    EmitLoad(jvmCode, RegKind.Int, regBase + vB);
                    EmitNewArray(cw, jvmCode, arrDesc);
                    EmitStore(jvmCode, RegKind.Ref, regBase + vA);
                    regKinds[vA] = RegKind.Ref;
                    break;
                }

                case 0x27: // throw vAA
                    EmitLoad(jvmCode, RegKind.Ref, regBase + ((w0 >> 8) & 0xFF));
                    jvmCode.Add(0xBF); // athrow
                    break;

                // goto*
                case 0x28: // goto +AA
                {
                    sbyte off = unchecked((sbyte)(w0 >> 8));
                    EmitBranch(jvmCode, 0xA7, pc + off, fixups);
                    break;
                }
                case 0x29: // goto/16 +AAAA
                {
                    short off = unchecked((short)insns[pc + 1]);
                    EmitBranch(jvmCode, 0xA7, pc + off, fixups);
                    break;
                }
                case 0x2A: // goto/32 +AAAAAAAA
                {
                    int off = insns[pc + 1] | (insns[pc + 2] << 16);
                    EmitBranch(jvmCode, 0xA7, pc + off, fixups);
                    break;
                }

                // cmp*
                case 0x2D: case 0x2E: case 0x2F: case 0x30: case 0x31:
                {
                    int vA = (w0 >> 8) & 0xFF;
                    int vB = insns[pc + 1] & 0xFF;
                    int vC = (insns[pc + 1] >> 8) & 0xFF;
                    RegKind k = op is 0x2D or 0x2E ? RegKind.Float : op is 0x2F or 0x30 ? RegKind.Double : RegKind.Long;
                    EmitLoad(jvmCode, k, regBase + vB);
                    EmitLoad(jvmCode, k, regBase + vC);
                    jvmCode.Add(op switch
                    {
                        0x2D => 0x95, // fcmpl
                        0x2E => 0x96, // fcmpg
                        0x2F => 0x97, // dcmpl
                        0x30 => 0x98, // dcmpg
                        _ => 0x94,    // lcmp
                    });
                    EmitStore(jvmCode, RegKind.Int, regBase + vA);
                    regKinds[vA] = RegKind.Int;
                    break;
                }

                // if-eq..if-le vA, vB, +CCCC
                case >= 0x32 and <= 0x37:
                {
                    int vA = (w0 >> 8) & 0x0F;
                    int vB = (w0 >> 12) & 0x0F;
                    short off = unchecked((short)insns[pc + 1]);
                    if (op is 0x32 or 0x33)
                    {
                        // Equality on references or ints: the registers are int/reference-ambiguous (see s_ambiguous), so
                        // compare both typed locals; the sibling of each is always cleared, so this is exact.
                        EmitLoad(jvmCode, RegKind.Ref, regBase + vA);
                        EmitLoad(jvmCode, RegKind.Ref, regBase + vB);
                        if (op == 0x33)
                        {
                            EmitBranch(jvmCode, 0xA6, pc + off, fixups);                   // if_acmpne target
                            EmitLoad(jvmCode, RegKind.Int, regBase + vA);
                            EmitLoad(jvmCode, RegKind.Int, regBase + vB);
                            EmitBranch(jvmCode, 0xA0, pc + off, fixups);                   // if_icmpne target
                        }
                        else
                        {
                            int skipAt = jvmCode.Count;
                            jvmCode.Add(0xA6); jvmCode.Add(0); jvmCode.Add(0);             // if_acmpne skip
                            EmitLoad(jvmCode, RegKind.Int, regBase + vA);
                            EmitLoad(jvmCode, RegKind.Int, regBase + vB);
                            EmitBranch(jvmCode, 0x9F, pc + off, fixups);                   // if_icmpeq target
                            int skip = jvmCode.Count - skipAt;
                            jvmCode[skipAt + 1] = (byte)(skip >> 8);
                            jvmCode[skipAt + 2] = (byte)skip;
                        }
                    }
                    else
                    {
                        EmitLoad(jvmCode, RegKind.Int, regBase + vA);
                        EmitLoad(jvmCode, RegKind.Int, regBase + vB);
                        byte jmp = (byte)(0x9F + (op - 0x32)); // if_icmpeq..if_icmple
                        EmitBranch(jvmCode, jmp, pc + off, fixups);
                    }
                    break;
                }

                // if-eqz..if-lez vAA, +BBBB
                case >= 0x38 and <= 0x3D:
                {
                    int vA = (w0 >> 8) & 0xFF;
                    short off = unchecked((short)insns[pc + 1]);
                    if (op is 0x38 or 0x39)
                    {
                        // Null-or-zero test over both typed locals (see s_ambiguous).
                        EmitLoad(jvmCode, RegKind.Ref, regBase + vA);
                        if (op == 0x39)
                        {
                            EmitBranch(jvmCode, 0xC7, pc + off, fixups);                   // ifnonnull target
                            EmitLoad(jvmCode, RegKind.Int, regBase + vA);
                            EmitBranch(jvmCode, 0x9A, pc + off, fixups);                   // ifne target
                        }
                        else
                        {
                            int skipAt = jvmCode.Count;
                            jvmCode.Add(0xC7); jvmCode.Add(0); jvmCode.Add(0);             // ifnonnull skip
                            EmitLoad(jvmCode, RegKind.Int, regBase + vA);
                            EmitBranch(jvmCode, 0x99, pc + off, fixups);                   // ifeq target
                            int skip = jvmCode.Count - skipAt;
                            jvmCode[skipAt + 1] = (byte)(skip >> 8);
                            jvmCode[skipAt + 2] = (byte)skip;
                        }
                    }
                    else
                    {
                        EmitLoad(jvmCode, RegKind.Int, regBase + vA);
                        byte jmp = (byte)(0x99 + (op - 0x38)); // ifeq..ifle
                        EmitBranch(jvmCode, jmp, pc + off, fixups);
                    }
                    break;
                }

                // aget*
                case >= 0x44 and <= 0x4A:
                {
                    int vA = (w0 >> 8) & 0xFF;
                    int vB = insns[pc + 1] & 0xFF;
                    int vC = (insns[pc + 1] >> 8) & 0xFF;
                    EmitLoad(jvmCode, RegKind.Ref, regBase + vB);
                    EmitLoad(jvmCode, RegKind.Int, regBase + vC);
                    byte jvmOp = op switch
                    {
                        0x44 => 0x2E, // iaload
                        0x45 => 0x2F, // laload
                        0x46 => 0x32, // aaload
                        0x47 or 0x48 => 0x33, // baload
                        0x49 => 0x34, // caload
                        _ => 0x35,    // saload
                    };
                    var k = op == 0x45 ? RegKind.Long : op == 0x46 ? RegKind.Ref : RegKind.Int;
                    jvmCode.Add(jvmOp);
                    EmitStore(jvmCode, k, regBase + vA);
                    regKinds[vA] = k;
                    break;
                }

                // aput*
                case >= 0x4B and <= 0x51:
                {
                    int vA = (w0 >> 8) & 0xFF;
                    int vB = insns[pc + 1] & 0xFF;
                    int vC = (insns[pc + 1] >> 8) & 0xFF;
                    var k = op == 0x4C ? RegKind.Long : op == 0x4D ? RegKind.Ref : RegKind.Int;
                    EmitLoad(jvmCode, RegKind.Ref, regBase + vB);
                    EmitLoad(jvmCode, RegKind.Int, regBase + vC);
                    EmitLoad(jvmCode, k, regBase + vA);
                    byte jvmOp = op switch
                    {
                        0x4B => 0x4F, // iastore
                        0x4C => 0x50, // lastore
                        0x4D => 0x53, // aastore
                        0x4E or 0x4F => 0x54, // bastore
                        0x50 => 0x55, // castore
                        _ => 0x56,    // sastore
                    };
                    jvmCode.Add(jvmOp);
                    break;
                }

                // iget*
                case >= 0x52 and <= 0x58:
                {
                    int vA = (w0 >> 8) & 0x0F;
                    int vB = (w0 >> 12) & 0x0F;
                    var f = dex.Fields[insns[pc + 1]];
                    var k = DescriptorToKind(f.Descriptor);
                    EmitLoad(jvmCode, RegKind.Ref, regBase + vB);
                    jvmCode.Add(0xB4); // getfield
                    EmitU2(jvmCode, cw.AddFieldref(f.OwnerInternal, f.Name, f.Descriptor));
                    EmitStore(jvmCode, k, regBase + vA);
                    regKinds[vA] = k;
                    break;
                }

                // iput*
                case >= 0x59 and <= 0x5F:
                {
                    int vA = (w0 >> 8) & 0x0F;
                    int vB = (w0 >> 12) & 0x0F;
                    var f = dex.Fields[insns[pc + 1]];
                    var k = DescriptorToKind(f.Descriptor);
                    EmitLoad(jvmCode, RegKind.Ref, regBase + vB);
                    EmitLoad(jvmCode, k, regBase + vA);
                    jvmCode.Add(0xB5); // putfield
                    EmitU2(jvmCode, cw.AddFieldref(f.OwnerInternal, f.Name, f.Descriptor));
                    break;
                }

                // sget*
                case >= 0x60 and <= 0x66:
                {
                    int vA = (w0 >> 8) & 0xFF;
                    var f = dex.Fields[insns[pc + 1]];
                    var k = DescriptorToKind(f.Descriptor);
                    jvmCode.Add(0xB2); // getstatic
                    EmitU2(jvmCode, cw.AddFieldref(f.OwnerInternal, f.Name, f.Descriptor));
                    EmitStore(jvmCode, k, regBase + vA);
                    regKinds[vA] = k;
                    break;
                }

                // sput*
                case >= 0x67 and <= 0x6D:
                {
                    int vA = (w0 >> 8) & 0xFF;
                    var f = dex.Fields[insns[pc + 1]];
                    var k = DescriptorToKind(f.Descriptor);
                    EmitLoad(jvmCode, k, regBase + vA);
                    jvmCode.Add(0xB3); // putstatic
                    EmitU2(jvmCode, cw.AddFieldref(f.OwnerInternal, f.Name, f.Descriptor));
                    break;
                }

                // invoke-* (35c) and invoke-*/range (3rc)
                case >= 0x6E and <= 0x72:
                case >= 0x74 and <= 0x78:
                {
                    bool isRange = op >= 0x74;
                    var m = dex.Methods[insns[pc + 1]];
                    int[] argRegs = ExtractInvokeArgRegs(insns, pc, isRange);
                    bool invokeStatic = op is 0x71 or 0x77;
                    bool invokeInterface = op is 0x72 or 0x78;
                    bool invokeSpecial = op is 0x6F or 0x70 or 0x75 or 0x76; // super or direct

                    int argIdx = 0;
                    int ifaceArgSlots = 0;
                    if (!invokeStatic)
                    {
                        EmitLoad(jvmCode, RegKind.Ref, regBase + argRegs[argIdx++]);
                        ifaceArgSlots++;
                    }
                    foreach (string pDesc in m.Proto.ParamDescriptors)
                    {
                        var pk = DescriptorToKind(pDesc);
                        EmitLoad(jvmCode, pk, regBase + argRegs[argIdx]);
                        int w = pk is RegKind.Long or RegKind.Double ? 2 : 1;
                        argIdx += w;
                        ifaceArgSlots += w;
                    }

                    if (invokeStatic)
                    {
                        jvmCode.Add(0xB8); // invokestatic
                        EmitU2(jvmCode, StaticOrSpecialRef(cw, m));
                    }
                    else if (invokeInterface)
                    {
                        jvmCode.Add(0xB9); // invokeinterface
                        EmitU2(jvmCode, cw.AddInterfaceMethodref(m.OwnerInternal, m.Name, m.Proto.JvmDescriptor));
                        jvmCode.Add((byte)ifaceArgSlots);
                        jvmCode.Add(0);
                    }
                    else if (invokeSpecial)
                    {
                        jvmCode.Add(0xB7); // invokespecial
                        EmitU2(jvmCode, StaticOrSpecialRef(cw, m));
                    }
                    else
                    {
                        jvmCode.Add(0xB6); // invokevirtual
                        EmitU2(jvmCode, cw.AddMethodref(m.OwnerInternal, m.Name, m.Proto.JvmDescriptor));
                    }

                    // If non-void return and next instruction is NOT move-result*, pop the unused return value
                    if (m.Proto.ReturnDescriptor != "V")
                    {
                        int nextPc = pc + width;
                        byte nextOp = nextPc < insns.Length ? (byte)(insns[nextPc] & 0xFF) : (byte)0;
                        if (nextOp is not (0x0A or 0x0B or 0x0C))
                        {
                            var rk = DescriptorToKind(m.Proto.ReturnDescriptor);
                            jvmCode.Add(rk is RegKind.Long or RegKind.Double ? (byte)0x58 : (byte)0x57); // pop2 / pop
                        }
                    }
                    break;
                }

                // Unary ops (12x): neg-int, int-to-long, etc.
                case >= 0x7B and <= 0x8F:
                    EmitUnaryOp(jvmCode, op, (w0 >> 8) & 0x0F, (w0 >> 12) & 0x0F, regBase, regKinds);
                    break;

                // Binary ops (23x): add-int..rem-double
                case >= 0x90 and <= 0xAF:
                    EmitBinaryOp(jvmCode, op - 0x90, (w0 >> 8) & 0xFF, insns[pc + 1] & 0xFF, (insns[pc + 1] >> 8) & 0xFF, regBase, regKinds);
                    break;

                // Binary /2addr (12x): add-int/2addr..rem-double/2addr
                case >= 0xB0 and <= 0xCF:
                {
                    int vA = (w0 >> 8) & 0x0F;
                    int vB = (w0 >> 12) & 0x0F;
                    EmitBinaryOp(jvmCode, op - 0xB0, vA, vA, vB, regBase, regKinds);
                    break;
                }

                // Binary /lit16 (22s)
                case >= 0xD0 and <= 0xD7:
                {
                    int vA = (w0 >> 8) & 0x0F;
                    int vB = (w0 >> 12) & 0x0F;
                    int lit = unchecked((short)insns[pc + 1]);
                    EmitIntLitOp(cw, jvmCode, op - 0xD0, vA, vB, lit, regBase, regKinds);
                    break;
                }

                // Binary /lit8 (22b)
                case >= 0xD8 and <= 0xE2:
                {
                    int vA = (w0 >> 8) & 0xFF;
                    int vB = insns[pc + 1] & 0xFF;
                    int lit = unchecked((sbyte)(insns[pc + 1] >> 8));
                    EmitIntLitOp(cw, jvmCode, op - 0xD8, vA, vB, lit, regBase, regKinds);
                    break;
                }

                // filled-new-array {vC..}, type@BBBB (0x24) and /range (0x25): the new array is left on the JVM stack for move-result-object
                case 0x24:
                case 0x25:
                {
                    string arrDesc = dex.TypeDescriptors[insns[pc + 1]];
                    int[] elems = ExtractInvokeArgRegs(insns, pc, op == 0x25);
                    EmitIntConst(cw, jvmCode, elems.Length);
                    EmitNewArray(cw, jvmCode, arrDesc);
                    char ec = arrDesc.Length > 1 ? arrDesc[1] : 'L';
                    for (int i = 0; i < elems.Length; i++)
                    {
                        jvmCode.Add(0x59); // dup
                        EmitIntConst(cw, jvmCode, i);
                        EmitLoad(jvmCode, ec switch { 'L' or '[' => RegKind.Ref, 'F' => RegKind.Float, _ => RegKind.Int }, regBase + elems[i]);
                        jvmCode.Add(ec switch
                        {
                            'L' or '[' => (byte)0x53, // aastore
                            'F' => (byte)0x51,        // fastore
                            'B' or 'Z' => (byte)0x54, // bastore
                            'C' => (byte)0x55,        // castore
                            'S' => (byte)0x56,        // sastore
                            _ => (byte)0x4F,          // iastore
                        });
                    }
                    break;
                }

                // fill-array-data vAA, +BBBBBBBB -> ArrayFill.fill(array, elementWidth, latin1Data)
                case 0x26:
                {
                    int vA = (w0 >> 8) & 0xFF;
                    int payloadPc = pc + (insns[pc + 1] | (insns[pc + 2] << 16));
                    if (insns[payloadPc] != 0x0300) throw new InvalidDataException($"Bad fill-array-data payload at pc={payloadPc}");
                    int elemWidth = insns[payloadPc + 1];
                    int count = insns[payloadPc + 2] | (insns[payloadPc + 3] << 16);
                    int byteLen = elemWidth * count;
                    if (byteLen > 20000) throw new NotSupportedException($"fill-array-data payload of {byteLen} bytes is too large for a class constant");
                    var chars = new char[byteLen];
                    for (int i = 0; i < byteLen; i++)
                        chars[i] = (char)((insns[payloadPc + 4 + i / 2] >> ((i & 1) * 8)) & 0xFF);
                    EmitLoad(jvmCode, RegKind.Ref, regBase + vA);
                    EmitIntConst(cw, jvmCode, elemWidth);
                    EmitLdc(jvmCode, cw.AddString(new string(chars)));
                    jvmCode.Add(0xB8); // invokestatic
                    EmitU2(jvmCode, cw.AddMethodref("com/xoeris/raven/runtime/ArrayFill", "fill", "(Ljava/lang/Object;ILjava/lang/String;)V"));
                    break;
                }

                // packed-switch / sparse-switch vAA, +BBBBBBBB -> JVM tableswitch / lookupswitch
                case 0x2B:
                case 0x2C:
                {
                    int vA = (w0 >> 8) & 0xFF;
                    int payloadPc = pc + (insns[pc + 1] | (insns[pc + 2] << 16));
                    bool packed = op == 0x2B;
                    ushort ident = insns[payloadPc];
                    if (ident != (packed ? 0x0100 : 0x0200))
                        throw new InvalidDataException($"Bad switch payload ident 0x{ident:X4} at pc={payloadPc}");
                    int size = insns[payloadPc + 1];
                    int Int32At(int at) => unchecked((int)(insns[at] | ((uint)insns[at + 1] << 16)));

                    EmitLoad(jvmCode, RegKind.Int, regBase + vA);
                    int switchStart = jvmCode.Count;
                    bool useTable = packed && size > 0;
                    jvmCode.Add(useTable ? (byte)0xAA : (byte)0xAB);
                    while (jvmCode.Count % 4 != 0) jvmCode.Add(0);
                    void WideTarget(int targetDexPc)
                    {
                        wideFixups.Add(new BranchFixup(jvmCode.Count, switchStart, targetDexPc));
                        jvmCode.AddRange(new byte[4]);
                    }
                    void EmitI4(int v)
                    {
                        jvmCode.Add((byte)(v >> 24)); jvmCode.Add((byte)(v >> 16)); jvmCode.Add((byte)(v >> 8)); jvmCode.Add((byte)v);
                    }
                    WideTarget(pc + width); // default: fall through to the next instruction
                    if (useTable)
                    {
                        int first = Int32At(payloadPc + 2);
                        EmitI4(first);
                        EmitI4(first + size - 1);
                        for (int i = 0; i < size; i++)
                            WideTarget(pc + Int32At(payloadPc + 4 + i * 2));
                    }
                    else
                    {
                        EmitI4(size);
                        for (int i = 0; i < size; i++)
                        {
                            int key = packed ? 0 : Int32At(payloadPc + 2 + i * 2);
                            EmitI4(key);
                            WideTarget(pc + Int32At(payloadPc + 2 + size * 2 + i * 2));
                        }
                    }
                    break;
                }

                default:
                    throw new NotSupportedException($"Unsupported Dalvik opcode 0x{op:X2} at pc={pc} in {methodInfo.OwnerInternal}.{methodInfo.Name}{methodInfo.Proto.JvmDescriptor}");
            }

            pc += width;
        }
        dexToJvmPc[insns.Length] = jvmCode.Count;

        // 3. Patch branch offsets
        foreach (var fx in fixups)
        {
            if (!dexToJvmPc.TryGetValue(fx.TargetDexPc, out int targetJvmPc))
                throw new InvalidDataException($"Branch target dexPc={fx.TargetDexPc} not found.");
            short rel = checked((short)(targetJvmPc - fx.BranchStartPc));
            jvmCode[fx.PatchOffset] = (byte)(rel >> 8);
            jvmCode[fx.PatchOffset + 1] = (byte)(rel & 0xFF);
        }

        foreach (var fx in wideFixups)
        {
            if (!dexToJvmPc.TryGetValue(fx.TargetDexPc, out int targetJvmPc))
                throw new InvalidDataException($"Switch target dexPc={fx.TargetDexPc} not found.");
            int rel = targetJvmPc - fx.BranchStartPc;
            jvmCode[fx.PatchOffset] = (byte)(rel >> 24);
            jvmCode[fx.PatchOffset + 1] = (byte)(rel >> 16);
            jvmCode[fx.PatchOffset + 2] = (byte)(rel >> 8);
            jvmCode[fx.PatchOffset + 3] = (byte)rel;
        }

        // 4. Build JVM exception table from DEX try blocks
        var exceptions = new List<JvmExceptionEntry>();
        var discardTrampolines = new Dictionary<int, int>();   // handler dexPc -> JVM pc of "pop; goto_w handler"
        foreach (var tb in code.TryBlocks)
        {
            if (!dexToJvmPc.TryGetValue(tb.StartPc, out int startJvm)) continue;
            if (!dexToJvmPc.TryGetValue(tb.EndPc, out int endJvm)) endJvm = jvmCode.Count;
            foreach (var h in tb.Handlers)
            {
                if (!dexToJvmPc.TryGetValue(h.HandlerPc, out int handlerJvm)) continue;
                // A DEX handler may ignore the exception (no move-exception), but the JVM always enters with it on the stack:
                // enter through a trampoline that pops it, so the stack height matches the normal path into that code.
                if (h.HandlerPc < insns.Length && (insns[h.HandlerPc] & 0xFF) != 0x0D)
                {
                    if (!discardTrampolines.TryGetValue(h.HandlerPc, out int trampoline))
                    {
                        trampoline = jvmCode.Count;
                        jvmCode.Add(0x57);                      // pop
                        int rel = handlerJvm - jvmCode.Count;
                        jvmCode.Add(0xC8);                      // goto_w
                        jvmCode.Add((byte)(rel >> 24)); jvmCode.Add((byte)(rel >> 16)); jvmCode.Add((byte)(rel >> 8)); jvmCode.Add((byte)rel);
                        discardTrampolines[h.HandlerPc] = trampoline;
                    }
                    handlerJvm = trampoline;
                }
                ushort catchType = h.ExceptionInternalName != null ? cw.AddClass(h.ExceptionInternalName) : (ushort)0;
                exceptions.Add(new JvmExceptionEntry((ushort)startJvm, (ushort)endJvm, (ushort)handlerJvm, catchType));
            }
        }

        cw.AddMethod((ushort)accessFlags, methodInfo.Name, methodInfo.Proto.JvmDescriptor, jvmCode.ToArray(), maxStack: 32, (ushort)maxLocals, exceptions);
    }

    private static void EmitConst32(
        DexImage dex, JvmClassWriter cw, List<byte> code, ushort[] insns, int nextPc,
        int vA, int lit, int regBase, RegKind[] regKinds)
    {
        if (lit == 0)
        {
            // Dalvik's 0 is both the int zero and null: write both typed locals; the use decides which one is read.
            code.Add(0x01); // aconst_null
            EmitStore(code, RegKind.Ref, regBase + vA);
            code.Add(0x03); // iconst_0
            EmitStore(code, RegKind.Int, regBase + vA);
            regKinds[vA] = IsLikelyRefUse(dex, insns, nextPc, vA) ? RegKind.Ref : RegKind.Int;
            return;
        }
        EmitIntConst(cw, code, lit);
        EmitStore(code, RegKind.Int, regBase + vA);
        regKinds[vA] = RegKind.Int;
    }

    private static bool IsLikelyRefUse(DexImage dex, ushort[] insns, int startPc, int reg)
    {
        int pc = startPc;
        for (int steps = 0; steps < 16 && pc < insns.Length; steps++)
        {
            ushort w0 = insns[pc];
            byte op = (byte)(w0 & 0xFF);
            int w = GetInstructionWidth(insns, pc);

            if (op == 0x11 && ((w0 >> 8) & 0xFF) == reg) return true; // return-object
            if (op == 0x5B && ((w0 >> 8) & 0x0F) == reg) return true; // iput-object
            if (op == 0x69 && ((w0 >> 8) & 0xFF) == reg) return true; // sput-object
            if (op == 0x4D && ((w0 >> 8) & 0xFF) == reg) return true; // aput-object
            if (op == 0x07 && ((w0 >> 12) & 0x0F) == reg) return true; // move-object
            if (op is >= 0x6E and <= 0x72 or >= 0x74 and <= 0x78)
            {
                bool isRange = op >= 0x74;
                bool isStatic = op is 0x71 or 0x77;
                var m = dex.Methods[insns[pc + 1]];
                int[] args = ExtractInvokeArgRegs(insns, pc, isRange);
                int idx = 0;
                if (!isStatic)
                {
                    if (args.Length > 0 && args[0] == reg) return true;
                    idx++;
                }
                foreach (string p in m.Proto.ParamDescriptors)
                {
                    if (idx < args.Length && args[idx] == reg)
                        return DescriptorToKind(p) == RegKind.Ref;
                    idx += DescriptorToKind(p) is RegKind.Long or RegKind.Double ? 2 : 1;
                }
            }
            pc += w;
        }
        return false;
    }

    private static RegKind? InferLastInvokeReturnKind(DexImage dex, ushort[] insns, int moveResultPc)
    {
        // Walk from 0 to find the instruction immediately preceding moveResultPc
        int pc = 0;
        int prevPc = -1;
        while (pc < moveResultPc && pc < insns.Length)
        {
            prevPc = pc;
            pc += GetInstructionWidth(insns, pc);
        }
        if (prevPc < 0) return null;
        byte prevOp = (byte)(insns[prevPc] & 0xFF);
        if (prevOp is >= 0x6E and <= 0x72 or >= 0x74 and <= 0x78)
        {
            var m = dex.Methods[insns[prevPc + 1]];
            return DescriptorToKind(m.Proto.ReturnDescriptor);
        }
        return null;
    }

    private static int[] ExtractInvokeArgRegs(ushort[] insns, int pc, bool isRange)
    {
        ushort w0 = insns[pc];
        if (isRange)
        {
            int count = (w0 >> 8) & 0xFF;
            int first = insns[pc + 2];
            var res = new int[count];
            for (int i = 0; i < count; i++) res[i] = first + i;
            return res;
        }
        else
        {
            int count = (w0 >> 12) & 0x0F;
            ushort w2 = insns[pc + 2];
            var res = new int[count];
            if (count >= 1) res[0] = w2 & 0x0F;
            if (count >= 2) res[1] = (w2 >> 4) & 0x0F;
            if (count >= 3) res[2] = (w2 >> 8) & 0x0F;
            if (count >= 4) res[3] = (w2 >> 12) & 0x0F;
            if (count >= 5) res[4] = (w0 >> 8) & 0x0F;
            return res;
        }
    }

    private static void EmitUnaryOp(List<byte> code, byte op, int vA, int vB, int regBase, RegKind[] regKinds)
    {
        switch (op)
        {
            case 0x7B: EmitLoad(code, RegKind.Int, regBase + vB); code.Add(0x74); EmitStore(code, RegKind.Int, regBase + vA); regKinds[vA] = RegKind.Int; break; // ineg
            case 0x7C: EmitLoad(code, RegKind.Int, regBase + vB); code.Add(0x02); code.Add(0x82); EmitStore(code, RegKind.Int, regBase + vA); regKinds[vA] = RegKind.Int; break; // not-int: x ^ -1
            case 0x7E: EmitLoad(code, RegKind.Long, regBase + vB); code.Add(0x02); code.Add(0x85); code.Add(0x83); EmitStore(code, RegKind.Long, regBase + vA); regKinds[vA] = RegKind.Long; break; // not-long: x ^ -1L
            case 0x7D: EmitLoad(code, RegKind.Long, regBase + vB); code.Add(0x75); EmitStore(code, RegKind.Long, regBase + vA); regKinds[vA] = RegKind.Long; break; // lneg
            case 0x7F: EmitLoad(code, RegKind.Float, regBase + vB); code.Add(0x76); EmitStore(code, RegKind.Float, regBase + vA); regKinds[vA] = RegKind.Float; break; // fneg
            case 0x80: EmitLoad(code, RegKind.Double, regBase + vB); code.Add(0x77); EmitStore(code, RegKind.Double, regBase + vA); regKinds[vA] = RegKind.Double; break; // dneg
            case 0x81: EmitLoad(code, RegKind.Int, regBase + vB); code.Add(0x85); EmitStore(code, RegKind.Long, regBase + vA); regKinds[vA] = RegKind.Long; break; // i2l
            case 0x82: EmitLoad(code, RegKind.Int, regBase + vB); code.Add(0x86); EmitStore(code, RegKind.Float, regBase + vA); regKinds[vA] = RegKind.Float; break; // i2f
            case 0x83: EmitLoad(code, RegKind.Int, regBase + vB); code.Add(0x87); EmitStore(code, RegKind.Double, regBase + vA); regKinds[vA] = RegKind.Double; break; // i2d
            case 0x84: EmitLoad(code, RegKind.Long, regBase + vB); code.Add(0x88); EmitStore(code, RegKind.Int, regBase + vA); regKinds[vA] = RegKind.Int; break; // l2i
            case 0x85: EmitLoad(code, RegKind.Long, regBase + vB); code.Add(0x89); EmitStore(code, RegKind.Float, regBase + vA); regKinds[vA] = RegKind.Float; break; // l2f
            case 0x86: EmitLoad(code, RegKind.Long, regBase + vB); code.Add(0x8A); EmitStore(code, RegKind.Double, regBase + vA); regKinds[vA] = RegKind.Double; break; // l2d
            case 0x87: EmitLoad(code, RegKind.Float, regBase + vB); code.Add(0x8B); EmitStore(code, RegKind.Int, regBase + vA); regKinds[vA] = RegKind.Int; break; // f2i
            case 0x88: EmitLoad(code, RegKind.Float, regBase + vB); code.Add(0x8C); EmitStore(code, RegKind.Long, regBase + vA); regKinds[vA] = RegKind.Long; break; // f2l
            case 0x89: EmitLoad(code, RegKind.Float, regBase + vB); code.Add(0x8D); EmitStore(code, RegKind.Double, regBase + vA); regKinds[vA] = RegKind.Double; break; // f2d
            case 0x8A: EmitLoad(code, RegKind.Double, regBase + vB); code.Add(0x8E); EmitStore(code, RegKind.Int, regBase + vA); regKinds[vA] = RegKind.Int; break; // d2i
            case 0x8B: EmitLoad(code, RegKind.Double, regBase + vB); code.Add(0x8F); EmitStore(code, RegKind.Long, regBase + vA); regKinds[vA] = RegKind.Long; break; // d2l
            case 0x8C: EmitLoad(code, RegKind.Double, regBase + vB); code.Add(0x90); EmitStore(code, RegKind.Float, regBase + vA); regKinds[vA] = RegKind.Float; break; // d2f
            case 0x8D: EmitLoad(code, RegKind.Int, regBase + vB); code.Add(0x91); EmitStore(code, RegKind.Int, regBase + vA); regKinds[vA] = RegKind.Int; break; // i2b
            case 0x8E: EmitLoad(code, RegKind.Int, regBase + vB); code.Add(0x92); EmitStore(code, RegKind.Int, regBase + vA); regKinds[vA] = RegKind.Int; break; // i2c
            case 0x8F: EmitLoad(code, RegKind.Int, regBase + vB); code.Add(0x93); EmitStore(code, RegKind.Int, regBase + vA); regKinds[vA] = RegKind.Int; break; // i2s
            default: throw new NotSupportedException($"Unsupported unary opcode 0x{op:X2}");
        }
    }

    private static void EmitBinaryOp(List<byte> code, int relOp, int vA, int vB, int vC, int regBase, RegKind[] regKinds)
    {
        // relOp 0..10: int (add,sub,mul,div,rem,and,or,xor,shl,shr,ushr)
        // relOp 11..21: long
        // relOp 22..26: float (add,sub,mul,div,rem)
        // relOp 27..31: double (add,sub,mul,div,rem)
        if (relOp <= 10)
        {
            byte[] ops = [0x60, 0x64, 0x68, 0x6C, 0x70, 0x7E, 0x80, 0x82, 0x78, 0x7A, 0x7C];
            EmitLoad(code, RegKind.Int, regBase + vB);
            EmitLoad(code, RegKind.Int, regBase + vC);
            code.Add(ops[relOp]);
            EmitStore(code, RegKind.Int, regBase + vA);
            regKinds[vA] = RegKind.Int;
        }
        else if (relOp <= 21)
        {
            byte[] ops = [0x61, 0x65, 0x69, 0x6D, 0x71, 0x7F, 0x81, 0x83, 0x79, 0x7B, 0x7D];
            int idx = relOp - 11;
            EmitLoad(code, RegKind.Long, regBase + vB);
            EmitLoad(code, idx >= 8 ? RegKind.Int : RegKind.Long, regBase + vC);
            code.Add(ops[idx]);
            EmitStore(code, RegKind.Long, regBase + vA);
            regKinds[vA] = RegKind.Long;
        }
        else if (relOp <= 26)
        {
            byte[] ops = [0x62, 0x66, 0x6A, 0x6E, 0x72];
            EmitLoad(code, RegKind.Float, regBase + vB);
            EmitLoad(code, RegKind.Float, regBase + vC);
            code.Add(ops[relOp - 22]);
            EmitStore(code, RegKind.Float, regBase + vA);
            regKinds[vA] = RegKind.Float;
        }
        else
        {
            byte[] ops = [0x63, 0x67, 0x6B, 0x6F, 0x73];
            EmitLoad(code, RegKind.Double, regBase + vB);
            EmitLoad(code, RegKind.Double, regBase + vC);
            code.Add(ops[relOp - 27]);
            EmitStore(code, RegKind.Double, regBase + vA);
            regKinds[vA] = RegKind.Double;
        }
    }

    private static void EmitIntLitOp(JvmClassWriter cw, List<byte> code, int relOp, int vA, int vB, int lit, int regBase, RegKind[] regKinds)
    {
        // relOp: 0=add, 1=rsub, 2=mul, 3=div, 4=rem, 5=and, 6=or, 7=xor, 8=shl, 9=shr, 10=ushr
        if (relOp == 1) // rsub: lit - vB
        {
            EmitIntConst(cw, code, lit);
            EmitLoad(code, RegKind.Int, regBase + vB);
            code.Add(0x64); // isub
        }
        else
        {
            byte[] ops = [0x60, 0x64, 0x68, 0x6C, 0x70, 0x7E, 0x80, 0x82, 0x78, 0x7A, 0x7C];
            EmitLoad(code, RegKind.Int, regBase + vB);
            EmitIntConst(cw, code, lit);
            code.Add(ops[relOp]);
        }
        EmitStore(code, RegKind.Int, regBase + vA);
        regKinds[vA] = RegKind.Int;
    }

    private static void EmitNewArray(JvmClassWriter cw, List<byte> code, string arrDesc)
    {
        if (arrDesc.Length == 2)
        {
            byte atype = arrDesc[1] switch
            {
                'Z' => 4, 'C' => 5, 'F' => 6, 'D' => 7,
                'B' => 8, 'S' => 9, 'I' => 10, 'J' => 11,
                _ => 0,
            };
            if (atype != 0)
            {
                code.Add(0xBC); // newarray
                code.Add(atype);
                return;
            }
        }
        string elemDesc = arrDesc.StartsWith('[') ? arrDesc[1..] : arrDesc;
        string internalName = DexImage.DescriptorToInternalName(elemDesc);
        code.Add(0xBD); // anewarray
        EmitU2(code, cw.AddClass(internalName));
    }

    private static void EmitBranch(List<byte> code, byte jvmOp, int targetDexPc, List<BranchFixup> fixups)
    {
        int startPc = code.Count;
        code.Add(jvmOp);
        int patchOff = code.Count;
        code.Add(0);
        code.Add(0);
        fixups.Add(new BranchFixup(patchOff, startPc, targetDexPc));
    }

    private static void EmitIntConst(JvmClassWriter cw, List<byte> code, int v)
    {
        if (v is >= -1 and <= 5) { code.Add((byte)(0x03 + v)); return; }
        if (v is >= sbyte.MinValue and <= sbyte.MaxValue) { code.Add(0x10); code.Add(unchecked((byte)v)); return; }
        if (v is >= short.MinValue and <= short.MaxValue) { code.Add(0x11); EmitU2(code, unchecked((ushort)(short)v)); return; }
        EmitLdc(code, cw.AddInteger(v));
    }

    private static void EmitLdc(List<byte> code, ushort cpIdx)
    {
        if (cpIdx <= 0xFF) { code.Add(0x12); code.Add((byte)cpIdx); }
        else { code.Add(0x13); EmitU2(code, cpIdx); }
    }

    private static void EmitLdc2(List<byte> code, ushort cpIdx)
    {
        code.Add(0x14); // ldc2_w
        EmitU2(code, cpIdx);
    }

    /// <summary>JVM local for a Dalvik register in a given kind; incoming-parameter slots (below regBase) are left alone.</summary>
    private static int TypedSlot(int localIdx, RegKind kind)
    {
        if (localIdx < s_regBase) return localIdx;
        int baseSlot = s_regBase + (localIdx - s_regBase) * 4;
        return kind switch
        {
            RegKind.Ref => baseSlot,
            RegKind.Int or RegKind.Float => baseSlot + 1,
            _ => baseSlot + 2,
        };
    }

    private static void EmitLocalOp(List<byte> code, byte op, int slot)
    {
        if (slot <= 0xFF) { code.Add(op); code.Add((byte)slot); }
        else { code.Add(0xC4); code.Add(op); EmitU2(code, (ushort)slot); }
    }

    private static void EmitLoad(List<byte> code, RegKind kind, int localIdx)
    {
        bool isParam = localIdx < s_regBase;
        // Registers keep floats and doubles as raw bits in the int and long locals.
        byte op = kind switch
        {
            RegKind.Int => 0x15,
            RegKind.Long => 0x16,
            RegKind.Float => isParam ? (byte)0x17 : (byte)0x15,
            RegKind.Double => isParam ? (byte)0x18 : (byte)0x16,
            _ => 0x19,
        };
        EmitLocalOp(code, op, TypedSlot(localIdx, kind));
        if (!isParam && kind == RegKind.Float) { code.Add(0xB8); EmitU2(code, s_cw!.AddMethodref("java/lang/Float", "intBitsToFloat", "(I)F")); }
        else if (!isParam && kind == RegKind.Double) { code.Add(0xB8); EmitU2(code, s_cw!.AddMethodref("java/lang/Double", "longBitsToDouble", "(J)D")); }
    }

    private static void EmitStore(List<byte> code, RegKind kind, int localIdx)
    {
        bool isParam = localIdx < s_regBase;
        if (!isParam && kind == RegKind.Float) { code.Add(0xB8); EmitU2(code, s_cw!.AddMethodref("java/lang/Float", "floatToRawIntBits", "(F)I")); }
        else if (!isParam && kind == RegKind.Double) { code.Add(0xB8); EmitU2(code, s_cw!.AddMethodref("java/lang/Double", "doubleToRawLongBits", "(D)J")); }
        byte op = kind switch
        {
            RegKind.Int => 0x36,
            RegKind.Long => 0x37,
            RegKind.Float => isParam ? (byte)0x38 : (byte)0x36,
            RegKind.Double => isParam ? (byte)0x39 : (byte)0x37,
            _ => 0x3A,
        };
        EmitLocalOp(code, op, TypedSlot(localIdx, kind));
        if (!isParam && s_ambiguous != null && s_ambiguous.Contains(localIdx - s_regBase))
        {
            if (kind == RegKind.Ref) { code.Add(0x03); EmitLocalOp(code, 0x36, TypedSlot(localIdx, RegKind.Int)); }        // iconst_0, istore
            else if (kind is RegKind.Int or RegKind.Float) { code.Add(0x01); EmitLocalOp(code, 0x3A, TypedSlot(localIdx, RegKind.Ref)); } // aconst_null, astore
        }
    }

    private static void EmitU2(List<byte> code, ushort v)
    {
        code.Add((byte)(v >> 8));
        code.Add((byte)(v & 0xFF));
    }

    private static RegKind DescriptorToKind(string desc) =>
        desc.Length == 0 ? RegKind.Int : desc[0] switch
        {
            'J' => RegKind.Long,
            'F' => RegKind.Float,
            'D' => RegKind.Double,
            'L' or '[' => RegKind.Ref,
            _ => RegKind.Int,
        };

    private static int SignExtend4(int nibble) => (nibble & 0x08) != 0 ? (nibble | ~0x0F) : nibble;

    private static int GetInstructionWidth(ushort[] insns, int pc)
    {
        ushort w0 = insns[pc];
        byte op = (byte)(w0 & 0xFF);
        if (op == 0x00)
        {
            // Payload pseudo-opcodes
            if (w0 == 0x0100) return 4 + insns[pc + 1] * 2; // packed-switch-payload
            if (w0 == 0x0200) return 2 + insns[pc + 1] * 4; // sparse-switch-payload
            if (w0 == 0x0300)
            {
                int elemWidth = insns[pc + 1];
                int count = insns[pc + 2] | (insns[pc + 3] << 16);
                return 4 + (elemWidth * count + 1) / 2;
            }
            return 1;
        }
        return op switch
        {
            0x01 or 0x04 or 0x07 or >= 0x0A and <= 0x12 or 0x1D or 0x1E or 0x21 or 0x27 or 0x28 => 1,
            0x02 or 0x05 or 0x08 or 0x13 or 0x15 or 0x16 or 0x19 or 0x1A or 0x1C or 0x1F or 0x20 or 0x22 or 0x23 or 0x29 => 2,
            0x03 or 0x06 or 0x09 or 0x14 or 0x17 or 0x1B or 0x24 or 0x25 or 0x26 or 0x2A or 0x2B or 0x2C => 3,
            0x18 => 5,
            >= 0x2D and <= 0x3D => 2,
            >= 0x44 and <= 0x6D => 2,
            >= 0x6E and <= 0x78 => 3,
            >= 0x7B and <= 0x8F => 1,
            >= 0x90 and <= 0xAF => 2,
            >= 0xB0 and <= 0xCF => 1,
            >= 0xD0 and <= 0xE2 => 2,
            _ => 1,
        };
    }
}
